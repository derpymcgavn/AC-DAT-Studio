using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;
using PF = DatReaderWriter.Enums.PixelFormat;

namespace ACAssetTool;

/// <summary>Resolves game palettes into a separate display buffer for the painter.</summary>
internal sealed class ArmorPaintPalettePreview
{
    private const uint AmuliTable = 0x100001A1;
    private const uint PlayerPalette = 0x0400007E;

    private readonly Engine engine;
    private readonly ArmorBuilderDocument document;
    private readonly uint donorTable;
    private readonly bool itemMode;
    private readonly IReadOnlyDictionary<int, ArmorPaletteInput> paletteInputs;
    private readonly Dictionary<uint, ClothingTable?> clothing = [];
    private readonly Dictionary<uint, Palette?> palettes = [];
    private readonly Dictionary<uint, PalSet?> paletteSets = [];
    private readonly Dictionary<uint, RenderSurface?> images = [];
    private readonly Dictionary<uint, PaletteAdapterPreset?> presets = [];
    private readonly Dictionary<int, MaskedBasis> maskedBases = [];
    private readonly Dictionary<int, (PixelImage Basis, bool IsNative)> sourceMatches = [];
    private readonly Dictionary<(uint Table, uint Basis), Palette> displayPalettes = [];
    private readonly Dictionary<(uint Table, uint Basis), Palette> combinedPalettes = [];
    private readonly Dictionary<uint, Palette> maskPreviewPalettes = [];
    private readonly Dictionary<uint, Palette> playerPalettes = [];
    private readonly Dictionary<uint, Model3DGroup> playerModels = [];

    private readonly CheckBox enabled = new() { Content = "Show game colors", Margin = new(0, 0, 0, 8) };
    private readonly ComboBox armorTemplate = new();
    private readonly TextBox armorTableId = new() { ToolTip = "A clothing table ID beginning with 10. Clear to use each material's own table." };
    private readonly Slider armorShade = new() { Minimum = 0, Maximum = 1, Value = .5, SmallChange = .01, LargeChange = .1 };
    private readonly TextBlock shadeText = new() { MinWidth = 36, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox skin = new();
    private readonly ComboBox hair = new();
    private readonly ComboBox eyes = new();
    private readonly TextBox playerPaletteId = new() { ToolTip = "A native Palette record ID beginning with 04. Clear to use the body's original palette." };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };
    private readonly DispatcherTimer shadePause = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly SexCG? appearance;
    private uint explicitTable;
    private uint explicitPlayerPalette;
    private bool configuring;
    private (uint Palette, uint Skin, uint Hair, uint Eyes) bodyAppearance;

    public event EventHandler? Changed;
    public FrameworkElement Controls { get; }
    public bool Enabled => enabled.IsChecked == true;

    private uint? ArmorTemplate => (armorTemplate.SelectedItem as Choice)?.Id;
    private bool HasPlayerSelection => explicitPlayerPalette != 0 || Selection(skin) != 0 || Selection(hair) != 0 || Selection(eyes) != 0;

    private sealed record Choice(uint? Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record MaskedBasis(PixelImage Source, string MaskPath, uint Table, PaletteAdapterResult? Converted, byte[]? Regions);

    public ArmorPaintPalettePreview(Engine engine, ArmorBuilderDocument document, uint donorClothingTableId,
        IReadOnlyDictionary<int, ArmorPaletteInput>? paletteInputs, bool itemMode = false, bool collapseControls = true)
    {
        this.engine = engine;
        this.document = document;
        donorTable = donorClothingTableId;
        this.itemMode = itemMode;
        this.paletteInputs = paletteInputs ?? new Dictionary<int, ArmorPaletteInput>();
        appearance = itemMode ? null : FindAppearance();

        var panel = new StackPanel { Margin = new(0, 6, 0, 0) };
        panel.Children.Add(enabled);
        string target = itemMode ? "Item" : "Armor";
        panel.Children.Add(Row($"{target} table", Entry(armorTableId, LoadArmorTable)));
        panel.Children.Add(Row($"{target} pal", armorTemplate));
        var shade = new DockPanel();
        DockPanel.SetDock(shadeText, Dock.Right);
        shade.Children.Add(shadeText);
        shade.Margin = new(0, 3, 0, 3);
        shade.Children.Add(armorShade);
        panel.Children.Add(Row($"{target} shade", shade));
        if (!itemMode)
        {
            panel.Children.Add(Row("Skin", skin));
            panel.Children.Add(Row("Hair", hair));
            panel.Children.Add(Row("Eyes", eyes));
            panel.Children.Add(Row("Body palette", Entry(playerPaletteId, LoadPlayerPalette)));
        }
        panel.Children.Add(status);
        Controls = collapseControls
            ? new Expander { Header = itemMode ? "Item palettes" : "Player and armor palettes", Content = panel, Margin = new(0, 6, 0, 8) }
            : panel;
        status.Foreground = StudioTheme.Brush("Muted");

        PopulateTemplates(paletteInputs?.Values.FirstOrDefault()?.Template);
        armorShade.Value = Math.Clamp(paletteInputs?.Values.FirstOrDefault()?.Shade ?? .5, 0, 1);
        shadeText.Text = $"{armorShade.Value:0.00}";
        if (!itemMode)
        {
            PopulateAppearance(skin, appearance == null ? [] : ColorsInSet(appearance.SkinPalSet.DataId), "Tone");
            PopulateAppearance(hair, appearance?.HairColors.SelectMany(ColorsInSet) ?? [], "Color");
            PopulateAppearance(eyes, appearance?.EyeColors ?? [], "Color");
        }
        SetDefaultStatus();

        enabled.Checked += (_, _) => Refresh();
        enabled.Unchecked += (_, _) => { Stop(); Refresh(); };
        armorTemplate.SelectionChanged += (_, _) => ChoosePalette();
        skin.SelectionChanged += (_, _) => ChoosePalette();
        hair.SelectionChanged += (_, _) => ChoosePalette();
        eyes.SelectionChanged += (_, _) => ChoosePalette();
        armorShade.ValueChanged += (_, _) =>
        {
            shadeText.Text = $"{armorShade.Value:0.00}";
            shadePause.Stop();
            shadePause.Start();
        };
        shadePause.Tick += (_, _) => { shadePause.Stop(); ChoosePalette(); };
    }

    internal void SelectPreviewForVerification(uint template, double shade)
    {
        if (Controls is Expander expander) expander.IsExpanded = true;
        var selected = armorTemplate.Items.OfType<Choice>().Single(choice => choice.Id == template);
        configuring = true;
        armorTemplate.SelectedItem = selected;
        armorShade.Value = shade;
        shadePause.Stop();
        configuring = false;
        ChoosePalette();
    }

    internal void Stop() => shadePause.Stop();

    public PixelImage Render(ArmorBuilderMaterial material, PixelImage basis)
    {
        if (!Enabled || ResolveTexture(material, basis) is not { } preview) return basis;
        var output = (byte[])basis.Bgra.Clone();
        for (int pixel = 0, at = 0; at < output.Length; pixel++, at += 4)
        {
            int index = preview.Index(pixel);
            if ((uint)index >= preview.Palette.Colors.Count || preview.PixelIsStatic(pixel)) continue;
            var color = preview.Palette.Colors[index];
            output[at] = color.Blue;
            output[at + 1] = color.Green;
            output[at + 2] = color.Red;
            output[at + 3] = color.Alpha;
        }
        return new PixelImage(basis.Width, basis.Height, output);
    }

    public Model3DGroup PreviewBody(uint nativeMeshId)
    {
        if (playerModels.TryGetValue(nativeMeshId, out var cached)) return cached;
        var mesh = (GfxObj)engine.Read(nativeMeshId);
        var staged = new Dictionary<uint, DBObj>();
        if (Enabled && HasPlayerSelection)
        {
            foreach (uint surfaceId in mesh.Surfaces)
            {
                var surface = engine.Dats.Get<Surface>(surfaceId);
                if (surface == null || Image(surface.OrigTextureId) is not { } image || !IsIndexed(image)) continue;
                uint id = surface.OrigPaletteId != 0 ? surface.OrigPaletteId : image.DefaultPaletteId;
                if (staged.ContainsKey(id)) continue;
                if (GetPalette(id) is not { } basis) continue;
                staged[id] = ResolvePlayerPalette(basis);
            }
        }
        var model = StudioPreview.Load(engine, mesh, staged: staged).Model;
        model.Freeze();
        playerModels[nativeMeshId] = model;
        return model;
    }

    private sealed record IndexedPreview(Palette Palette, byte[] Data, int BytesPerIndex, byte[]? Regions = null)
    {
        public int Index(int pixel) => BytesPerIndex == 1 ? Data[pixel] : BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(pixel * 2, 2));
        public bool PixelIsStatic(int pixel) => Regions != null && Regions[pixel] == 0;
    }

    private IndexedPreview? ResolveTexture(ArmorBuilderMaterial material, PixelImage basis)
    {
        uint? template = ArmorTemplate;
        if (template.HasValue && paletteInputs.TryGetValue(material.Index, out var input))
        {
            uint table = explicitTable != 0 ? explicitTable : donorTable != 0 ? donorTable : AmuliTable;
            var preset = Preset(table);
            if (preset != null && preset.Templates.Any(choice => choice.Id == template))
            {
                var masked = ResolveMaskedBasis(material, basis, input, preset);
                if (masked.Converted is { } converted && masked.Regions != null)
                {
                    if (!maskPreviewPalettes.TryGetValue(preset.TableId, out var colors))
                        maskPreviewPalettes[preset.TableId] = colors = PaletteAdapter.ResolvePalette(engine, preset, template.Value, armorShade.Value);
                    return new IndexedPreview(colors, converted.Indices, 2, masked.Regions);
                }
            }
        }

        if (Image(material.NativeTextureId) is not { } image || !IsIndexed(image) || image.Width != basis.Width || image.Height != basis.Height)
            return null;
        uint paletteId = material.NativePaletteId != 0 ? material.NativePaletteId : image.DefaultPaletteId;
        if (GetPalette(paletteId) is not { } native) return null;
        int indexSize = image.Format == PF.PFID_P8 ? 1 : 2;
        if (image.SourceData.Length < basis.Width * basis.Height * indexSize) return null;
        if (!material.UseNativeTexture && !string.IsNullOrWhiteSpace(material.TexturePath))
        {
            if (string.IsNullOrWhiteSpace(material.PaintLayerPath)) return null;
            // Reopened layer archives may retain the native basis while their sibling flattened PNG is authored.
            if (!sourceMatches.TryGetValue(material.Index, out var match) || !ReferenceEquals(match.Basis, basis))
            {
                match = (basis, MatchesIndexedBasis(new IndexedPreview(native, image.SourceData, indexSize), basis));
                sourceMatches[material.Index] = match;
            }
            if (!match.IsNative) return null;
        }

        uint original = MaterialTable(material);
        uint selected = explicitTable != 0 ? explicitTable : original;
        bool manualItemTable = itemMode && original == 0 && explicitTable != 0;
        bool canDye = template.HasValue && selected != 0 &&
            (manualItemTable || selected == original || MatchingBands(original, selected, template.Value));
        bool canShowPlayer = HasPlayerSelection && IsPlayerPalette(paletteId);
        if (!canDye && !canShowPlayer) return null;

        var preview = canDye ? ResolveArmorPalette(selected, native, template!.Value) : native;
        if (canShowPlayer)
        {
            var key = (canDye ? selected : 0u, paletteId);
            if (!combinedPalettes.TryGetValue(key, out var combined))
            {
                combined = ClonePalette(preview);
                CopyRange(ResolvePlayerPalette(native), combined, 0, 0x28 * 8);
                combinedPalettes[key] = combined;
            }
            preview = combined;
        }
        return new IndexedPreview(preview, image.SourceData, indexSize);
    }

    private (PaletteAdapterResult? Converted, byte[]? Regions) ResolveMaskedBasis(ArmorBuilderMaterial material,
        PixelImage basis, ArmorPaletteInput input, PaletteAdapterPreset preset)
    {
        if (maskedBases.TryGetValue(material.Index, out var cached) && ReferenceEquals(basis, cached.Source) &&
            cached.MaskPath == input.MaskPath && cached.Table == preset.TableId)
            return (cached.Converted, cached.Regions);

        PaletteAdapterResult? converted = null;
        byte[]? regions = null;
        try
        {
            regions = PaletteAdapterWindow.ReadRegionMap(input.MaskPath, basis.Width, basis.Height);
            converted = PaletteAdapter.Convert(engine, preset, basis, regions, input.BasisTemplate, input.BasisShade);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            status.Text = $"{material.Name}: {ex.Message}";
        }
        maskedBases[material.Index] = new MaskedBasis(basis, input.MaskPath, preset.TableId, converted, regions);
        return (converted, regions);
    }

    private Palette ResolveArmorPalette(uint tableId, Palette basis, uint template)
    {
        var key = (tableId, basis.Id);
        if (displayPalettes.TryGetValue(key, out var cached)) return cached;
        var output = ClonePalette(basis);
        if (GetClothing(tableId) is { } table && table.ClothingSubPalEffects.TryGetValue(template, out var effects))
        {
            foreach (var effect in effects.CloSubPalettes)
            {
                if (GetPaletteSet(effect.PaletteSet.DataId) is not { Palettes.Count: > 0 } set) continue;
                int index = (int)((set.Palettes.Count - .000001) * armorShade.Value);
                if (GetPalette(set.Palettes[index].DataId) is not { } chosen) continue;
                foreach (var range in effect.Ranges)
                    CopyRange(chosen, output, (int)range.Offset, (int)range.NumColors);
            }
        }
        displayPalettes[key] = output;
        return output;
    }

    private Palette ResolvePlayerPalette(Palette basis)
    {
        if (playerPalettes.TryGetValue(basis.Id, out var cached)) return cached;
        var output = ClonePalette(basis);
        if (explicitPlayerPalette != 0 && GetPalette(explicitPlayerPalette) is { } custom)
            CopyRange(custom, output, 0, custom.Colors.Count);
        if (GetPalette(Selection(skin)) is { } skinPalette) CopyRange(skinPalette, output, 0, 0x18 * 8);
        if (GetPalette(Selection(hair)) is { } hairPalette) CopyRange(hairPalette, output, 0x18 * 8, 0x08 * 8);
        if (GetPalette(Selection(eyes)) is { } eyePalette) CopyRange(eyePalette, output, 0x20 * 8, 0x08 * 8);
        playerPalettes[basis.Id] = output;
        return output;
    }

    private bool MatchingBands(uint original, uint selected, uint template)
    {
        var source = GetClothing(original);
        var other = GetClothing(selected);
        if (source == null || other == null || !other.ClothingSubPalEffects.TryGetValue(template, out var target)) return false;
        var originalEffects = source.ClothingSubPalEffects.GetValueOrDefault(template) ?? source.ClothingSubPalEffects.Values.FirstOrDefault();
        if (originalEffects == null) return false;
        var sourceBands = originalEffects.CloSubPalettes.SelectMany(group => group.Ranges).Select(range => (range.Offset, range.NumColors)).Order();
        var targetBands = target.CloSubPalettes.SelectMany(group => group.Ranges).Select(range => (range.Offset, range.NumColors)).Order();
        return sourceBands.SequenceEqual(targetBands);
    }

    private uint MaterialTable(ArmorBuilderMaterial material) => material.NativeClothingTableId != 0
        ? material.NativeClothingTableId : document.NativeClothingTableId != 0 ? document.NativeClothingTableId : donorTable;

    private bool IsPlayerPalette(uint id) => id == PlayerPalette || appearance?.BasePalette.DataId == id;

    private static bool IsIndexed(RenderSurface image) => image.Format is PF.PFID_P8 or PF.PFID_INDEX16;

    private static bool MatchesIndexedBasis(IndexedPreview indexed, PixelImage basis)
    {
        for (int at = 0; at < basis.Bgra.Length; at += 4)
        {
            int index = indexed.Index(at / 4);
            if (index >= indexed.Palette.Colors.Count) return false;
            var color = indexed.Palette.Colors[index];
            if (basis.Bgra[at + 3] != color.Alpha || (color.Alpha != 0 &&
                (basis.Bgra[at] != color.Blue || basis.Bgra[at + 1] != color.Green || basis.Bgra[at + 2] != color.Red))) return false;
        }
        return true;
    }

    private RenderSurface? Image(uint textureId)
    {
        if (textureId == 0) return null;
        if (!images.TryGetValue(textureId, out var image))
        {
            image = engine.Dats.Get<SurfaceTexture>(textureId)?.Textures.Select(id => engine.Dats.Get<RenderSurface>(id))
                .OfType<RenderSurface>().OrderByDescending(surface => (long)surface.Width * surface.Height).FirstOrDefault();
            images[textureId] = image;
        }
        return image;
    }

    private ClothingTable? GetClothing(uint id)
    {
        if (id >> 24 != 0x10) return null;
        if (!clothing.TryGetValue(id, out var table)) clothing[id] = table = engine.Dats.Get<ClothingTable>(id);
        return table;
    }

    private Palette? GetPalette(uint id)
    {
        if (id >> 24 != 0x04) return null;
        if (!palettes.TryGetValue(id, out var palette)) palettes[id] = palette = engine.Dats.Get<Palette>(id);
        return palette;
    }

    private PalSet? GetPaletteSet(uint id)
    {
        if (id >> 24 != 0x0F) return null;
        if (!paletteSets.TryGetValue(id, out var set)) paletteSets[id] = set = engine.Dats.Get<PalSet>(id);
        return set;
    }

    private PaletteAdapterPreset? Preset(uint id)
    {
        if (!presets.TryGetValue(id, out var preset))
        {
            try { preset = PaletteAdapter.LoadPreset(engine, id); }
            catch (InvalidDataException) { preset = null; }
            presets[id] = preset;
        }
        return preset;
    }

    private IEnumerable<uint> ColorsInSet(uint id) => GetPaletteSet(id)?.Palettes.Select(palette => palette.DataId) ?? [];

    private SexCG? FindAppearance()
    {
        if (!engine.Dats.Portal.TryGetFileBytes(0x0E000002, out var bytes)) return null;
        var charGen = new CharGen();
        charGen.Unpack(new DatBinReader(bytes));
        // Barber variants share the CharGen colors of their canonical bodies.
        uint setup = document.SetupId switch
        {
            0x02001A5F => 0x0200196F, 0x02001A5E => 0x02001970,
            0x02001A5D => 0x0200196E, 0x02001A5C => 0x0200196D,
            0x02001A9E => 0x02001A9C, 0x02001A96 => 0x02001A9D,
            0x02001A9F => 0x02001AA0, 0x02001AA2 => 0x02001AA1,
            _ => document.SetupId,
        };
        return charGen.HeritageGroups.Values.SelectMany(heritage => heritage.Genders.Values)
            .FirstOrDefault(gender => gender.SetupId.DataId == setup || gender.HairStyles.Any(style => style.AlternateSetup == setup));
    }

    private void PopulateTemplates(uint? selected, bool preferTemplate = false)
    {
        configuring = true;
        var tables = explicitTable != 0
            ? [explicitTable]
            : document.Materials.Select(MaterialTable).Append(donorTable).Append(paletteInputs.Count > 0 ? AmuliTable : 0u).Distinct().ToArray();
        var choices = new[] { new Choice(null, "Embedded colors") }.Concat(tables.Select(GetClothing).OfType<ClothingTable>()
            .SelectMany(table => table.ClothingSubPalEffects.Keys).Distinct().Order()
            .Select(id => new Choice(id, TemplateLabel(id)))).ToArray();
        armorTemplate.ItemsSource = choices;
        var match = choices.FirstOrDefault(choice => choice.Id == selected);
        if (preferTemplate && (match == null || match.Id == null) && choices.Length > 1) match = choices[1];
        armorTemplate.SelectedItem = match ?? choices[0];
        configuring = false;
    }

    private void PopulateAppearance(ComboBox control, IEnumerable<uint> ids, string label)
    {
        var choices = ids.Where(id => id >> 24 == 0x04).Distinct()
            .Select((id, index) => new Choice(id, $"{label} {index + 1} · {id:X8}")).ToArray();
        control.ItemsSource = new[] { new Choice(null, choices.Length == 0 ? "No CharGen options" : "Embedded colors") }.Concat(choices).ToArray();
        control.SelectedIndex = 0;
        control.IsEnabled = choices.Length > 0;
    }

    private void LoadArmorTable()
    {
        uint? parsed = ParseId(armorTableId.Text, 0x10);
        if (!parsed.HasValue || (parsed != 0 && GetClothing(parsed.Value) == null))
        {
            status.Text = "Enter a clothing table ID from these DATs, such as 100001A1, or clear the field.";
            return;
        }
        explicitTable = parsed.Value;
        PopulateTemplates(ArmorTemplate, preferTemplate: explicitTable != 0);
        ChoosePalette();
    }

    private void LoadPlayerPalette()
    {
        uint? parsed = ParseId(playerPaletteId.Text, 0x04);
        if (!parsed.HasValue || (parsed != 0 && GetPalette(parsed.Value) == null))
        {
            status.Text = "Enter a palette ID from these DATs, such as 0400007E, or clear the field.";
            return;
        }
        explicitPlayerPalette = parsed.Value;
        ChoosePalette();
    }

    private void ChoosePalette()
    {
        if (configuring) return;
        if (!Enabled) enabled.IsChecked = true;
        else Refresh();
    }

    private void Refresh()
    {
        displayPalettes.Clear();
        combinedPalettes.Clear();
        maskPreviewPalettes.Clear();
        var next = Enabled ? (explicitPlayerPalette, Selection(skin), Selection(hair), Selection(eyes)) : default;
        if (bodyAppearance != next)
        {
            bodyAppearance = next;
            playerPalettes.Clear();
            playerModels.Clear();
        }
        SetDefaultStatus();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetDefaultStatus() => status.Text = Enabled
        ? $"Preview only. {(itemMode ? "Item" : "Armor")} colors use compatible indexed textures or assigned color masks."
        : "Load a DAT palette or choose a color to preview it while painting.";

    private static uint? ParseId(string value, uint type)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        try { uint id = JsonFiles.Id(value.Trim()); return id >> 24 == type ? id : null; }
        catch (Exception ex) when (ex is FormatException or OverflowException) { return null; }
    }

    private static uint Selection(ComboBox combo) => (combo.SelectedItem as Choice)?.Id ?? 0;

    private static string TemplateLabel(uint id)
    {
        string? name = id switch
        {
            0 => "Default", 2 => "Blue", 4 => "Brown", 8 => "Green", 13 => "Purple", 14 => "Red", 17 => "Yellow",
            19 => "Copper", 20 => "Silver", 21 => "Gold", 22 => "Aqua", 39 => "Black", 40 => "Bronze", 61 => "White",
            84 => "Dark green dye", 85 => "Dark red dye", 86 => "Dark yellow dye", 87 => "Botched dye",
            88 => "Winter blue dye", 89 => "Winter green dye", 90 => "Winter silver dye", 91 => "Spring blue dye",
            92 => "Spring purple dye", 93 => "Spring black dye", _ => null,
        };
        return name == null ? $"Pal {id}" : $"{id} · {name}";
    }

    private static DockPanel Row(string name, FrameworkElement field)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 4) };
        var label = new TextBlock { Text = name, MinWidth = 84, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(field);
        return row;
    }

    private static DockPanel Entry(TextBox input, Action apply)
    {
        var row = new DockPanel();
        var load = new Button { Content = "Load", Margin = new(4, 0, 0, 0), Padding = new(6, 3, 6, 3) };
        load.Click += (_, _) => apply();
        input.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; apply(); } };
        DockPanel.SetDock(load, Dock.Right);
        row.Children.Add(load);
        row.Children.Add(input);
        return row;
    }


    private static Palette ClonePalette(Palette palette) => new() { Id = palette.Id, Colors = palette.Colors.ToList() };

    private static void CopyRange(Palette source, Palette target, int offset, int count)
    {
        int end = Math.Min(Math.Min(source.Colors.Count, target.Colors.Count), offset + count);
        for (int index = offset; index < end; index++) target.Colors[index] = source.Colors[index];
    }
}
