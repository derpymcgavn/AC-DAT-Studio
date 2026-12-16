using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using Microsoft.Win32;
using Vector = System.Windows.Vector;

namespace ACAssetTool;

public sealed class ArmorPlacementWindow : Window
{
    private const uint TuskerSleeves = 0x1000F640;
    private const uint TuskerHead = 0x08001664;
    private static readonly uint[] TuskerOutfit = [0x1000F308, 0x1000F30A, 0x1000F30B, 0x1000F30C, 0x1000F30D, 0x1000F30E];
    private static readonly string[] Labels = ["X", "Y", "Z", "Pitch", "Yaw", "Roll", "X", "Y", "Z"];
    private static readonly double[] Steps = [.005, .005, .005, 1, 1, 1, .02, .02, .02];

    private readonly Engine engine;
    private readonly TextBox tableId = new();
    private readonly TextBox outfitIds = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
    private readonly Expander outfitSource = new() { Header = "Outfit source", IsExpanded = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly ComboBox bodies = new() { DisplayMemberPath = nameof(BodyChoice.Label), MinWidth = 210 };
    private readonly ComboBox parts = new() { DisplayMemberPath = nameof(PartChoice.Label) };
    private readonly ComboBox surfaces = new() { DisplayMemberPath = nameof(SurfaceChoice.Label) };
    private readonly TextBox[] values = Labels.Select(_ => new TextBox { MinWidth = 58 }).ToArray();
    private readonly StackPanel transformFields = new();
    private readonly CheckBox original = new() { Content = "Show original position", Margin = new Thickness(0, 9, 0, 5) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    private readonly TextBlock project = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Viewport3D viewport = new() { ClipToBounds = true };
    private readonly OrthographicCamera camera = new() { UpDirection = new Vector3D(0, 0, 1), NearPlaneDistance = .01, FarPlaneDistance = 300 };
    private readonly ModelVisual3D visual = new();
    private readonly List<EditableSurface> geometry = [];
    private readonly Material ghostMaterial = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(84, 86, 217, 196)));

    private ArmorPlacementConfig? config;
    private ClothingTable? clothing;
    private StudioPreview? scene;
    private Model3DGroup? activePart;
    private Model3DGroup? ghosts;
    private string? projectPath;
    private bool updating, dirty;
    private Point pointer;
    private Point3D orbitCenter;
    private double yaw = 132, elevation = 7, viewWidth = 2.3;
    private Gesture gesture;

    public ArmorPlacementWindow(string sourceDirectory, string? configFile = null, uint? clothingTableId = null)
    {
        engine = new Engine(sourceDirectory);
        Title = "AC DAT Studio · Armor placement";
        Width = 1130;
        Height = 790;
        MinWidth = 790;
        MinHeight = 570;
        StudioTheme.Apply(this);
        viewport.Camera = camera;
        viewport.Children.Add(visual);
        Content = Layout();
        WireInput();
        Closing += (_, e) => e.Cancel = !AllowDiscard();
        Closed += (_, _) => engine.Dispose();

        Run(() =>
        {
            if (!string.IsNullOrWhiteSpace(configFile))
                Install(ArmorPlacementConfig.Load(configFile), Path.GetFullPath(configFile));
            else if (clothingTableId.HasValue || engine.Dats.Portal.Tree.TryGetFile(TuskerSleeves, out _))
            {
                uint id = clothingTableId ?? TuskerSleeves;
                tableId.Text = JsonFiles.Hex(id);
                if (id == TuskerSleeves)
                    outfitIds.Text = string.Join(", ", TuskerOutfit.Where(table => engine.Dats.Portal.Tree.TryGetFile(table, out _)).Select(JsonFiles.Hex));
                ApplyRoute();
            }
            else
                Status("Enter the clothing table ID to load an armor item.");
        });
    }

    private FrameworkElement Layout()
    {
        var root = new DockPanel { Margin = new Thickness(14) };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        var files = new WrapPanel();
        files.Children.Add(Button("Open placement…", OpenProject));
        files.Children.Add(Button("Save placement…", SaveProject, true));
        DockPanel.SetDock(files, Dock.Left);
        toolbar.Children.Add(files);
        project.Foreground = StudioTheme.Brush("Muted");
        project.Margin = new Thickness(12, 0, 0, 0);
        toolbar.Children.Add(project);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        var inspector = new StackPanel { Margin = new Thickness(13) };
        inspector.Children.Add(new TextBlock { Text = "Armor fit", FontSize = 19, FontWeight = FontWeights.SemiBold });
        var inputs = new StackPanel();
        inputs.Children.Add(Field("Clothing table ID", tableId));
        inputs.Children.Add(Field("Other worn clothing tables", outfitIds));
        outfitIds.ToolTip = "Optional clothing table IDs separated by commas or spaces.";
        inputs.Children.Add(Button("Load outfit", ApplyRoute));
        outfitSource.Content = inputs;
        inspector.Children.Add(outfitSource);
        inspector.Children.Add(Field("Part of this item", parts));
        inspector.Children.Add(Field("Material", surfaces));

        transformFields.Children.Add(AxisGroup("Translation · joint-local units", 0));
        transformFields.Children.Add(AxisGroup("Rotation · degrees", 3));
        transformFields.Children.Add(AxisGroup("Scale · multiplier", 6));
        transformFields.Children.Add(original);
        var reset = Button("Reset this body", ResetFit);
        transformFields.Children.Add(reset);
        transformFields.IsEnabled = false;
        inspector.Children.Add(transformFields);

        var sidebar = new Border
        {
            Child = new ScrollViewer { Content = inspector, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Background = StudioTheme.Brush("Panel"), CornerRadius = new CornerRadius(8), Width = 337, Margin = new Thickness(10, 0, 0, 0)
        };
        DockPanel.SetDock(sidebar, Dock.Right);
        root.Children.Add(sidebar);

        var preview = new DockPanel();
        var viewBar = new WrapPanel { Margin = new Thickness(8, 6, 6, 5) };
        AutomationProperties.SetName(bodies, "Player body");
        bodies.Margin = new Thickness(0, 3, 7, 0);
        viewBar.Children.Add(bodies);
        viewBar.Children.Add(Button("Front", () => Face(90)));
        viewBar.Children.Add(Button("Left", () => Face(180)));
        viewBar.Children.Add(Button("Back", () => Face(270)));
        viewBar.Children.Add(Button("Fit body", FrameBody));
        viewBar.Children.Add(Button("Fit selection", FrameSelection));
        DockPanel.SetDock(viewBar, Dock.Top);
        preview.Children.Add(viewBar);
        var help = new TextBlock
        {
            Text = "Shift-drag to move the selected armor · Drag to orbit · Middle-drag to pan · Scroll to zoom",
            Foreground = StudioTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(9, 6, 9, 6)
        };
        DockPanel.SetDock(help, Dock.Bottom);
        preview.Children.Add(help);
        preview.Children.Add(new Border
        {
            Background = new RadialGradientBrush(Color.FromRgb(46, 61, 76), Color.FromRgb(21, 29, 41)),
            Child = viewport
        });
        root.Children.Add(new Border { Background = StudioTheme.Brush("Panel"), CornerRadius = new CornerRadius(8), Child = preview });
        return root;
    }

    private FrameworkElement AxisGroup(string title, int first)
    {
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        for (int index = first; index < first + 3; index++)
        {
            int axis = index;
            string name = Labels[axis];
            var cell = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            cell.Children.Add(new TextBlock { Text = name, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 2) });
            var box = values[axis];
            AutomationProperties.SetName(box, $"{title} {name}");
            box.ToolTip = "Type a value or press Up or Down to nudge.";
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) return;
                Nudge(axis, e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            };
            cell.Children.Add(box);
            row.Children.Add(cell);
        }
        return Field(title, row);
    }

    private void WireInput()
    {
        bodies.SelectionChanged += (_, _) => { if (!updating) Run(() => LoadBody()); };
        parts.SelectionChanged += (_, _) =>
        {
            if (updating || config is null || parts.SelectedItem is not PartChoice part) return;
            if (config.PartIndex == part.Index) return;
            int old = config.PartIndex;
            if (!Run(() => Retarget(part.Index, 0)))
                RestorePart(old);
        };
        surfaces.SelectionChanged += (_, _) =>
        {
            if (updating || config is null || surfaces.SelectedItem is not SurfaceChoice surface) return;
            if (config.SurfaceId == surface.Id) return;
            uint old = config.SurfaceId;
            if (!Run(() => Retarget(config.PartIndex, surface.Id)))
                RestoreSurface(old);
        };
        foreach (var field in values)
            field.TextChanged += (_, _) => { if (!updating) Run(ApplyFields); };
        original.Checked += (_, _) => Run(ApplyPreviewFit);
        original.Unchecked += (_, _) => Run(ApplyPreviewFit);
        viewport.SizeChanged += (_, _) => Aim();
        viewport.MouseWheel += (_, e) =>
        {
            viewWidth = Math.Clamp(viewWidth * Math.Pow(.88, e.Delta / 120d), .03, 200);
            Aim();
            e.Handled = true;
        };
        viewport.MouseDown += (_, e) =>
        {
            if (scene is null) return;
            pointer = e.GetPosition(viewport);
            gesture = e.ChangedButton switch
            {
                MouseButton.Middle => Gesture.Pan,
                MouseButton.Left when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && geometry.Count != 0 => Gesture.Move,
                MouseButton.Left or MouseButton.Right => Gesture.Orbit,
                _ => Gesture.None
            };
            if (gesture != Gesture.None && viewport.CaptureMouse()) e.Handled = true;
            else gesture = Gesture.None;
        };
        viewport.MouseUp += (_, _) => viewport.ReleaseMouseCapture();
        viewport.LostMouseCapture += (_, _) => gesture = Gesture.None;
        viewport.MouseMove += (_, e) =>
        {
            if (gesture == Gesture.None) return;
            Point next = e.GetPosition(viewport);
            Vector delta = next - pointer;
            pointer = next;
            if (gesture == Gesture.Orbit)
            {
                yaw -= delta.X * .45;
                elevation = Math.Clamp(elevation + delta.Y * .35, -80, 80);
                Aim();
                return;
            }
            if (viewport.ActualWidth <= 0 || delta.LengthSquared <= 0) return;
            Vector3D move = ScreenOffset(delta);
            if (gesture == Gesture.Pan)
            {
                orbitCenter -= move;
                Aim();
            }
            else
                Run(() => DragArmor(move));
        };
    }

    private void ApplyRoute()
    {
        uint id = JsonFiles.Id(tableId.Text.Trim());
        var underlay = ReadUnderlay(id);
        if (config?.ClothingTableId == id)
        {
            if (config.OutfitTableIds.SequenceEqual(underlay))
            {
                outfitSource.IsExpanded = false;
                return;
            }
            var next = new ArmorPlacementConfig
            {
                ClothingTableId = id, OutfitTableIds = underlay, PartIndex = config.PartIndex, SurfaceId = config.SurfaceId,
                Fits = new Dictionary<uint, ArmorPlacementTransform>(config.Fits)
            };
            Install(next, projectPath, CurrentBody?.SetupId);
            Changed();
            return;
        }
        if (!AllowDiscard()) return;
        var target = ReadClothing(id);
        var nativeBody = MountRiderBodies.Read(engine).FirstOrDefault(body => target.ClothingBaseEffects.ContainsKey(body.SetupId))
            ?? throw new InvalidDataException("The clothing item has no matching playable body.");
        var firstPart = target.ClothingBaseEffects[nativeBody.SetupId].CloObjectEffects.OrderBy(effect => effect.Index).FirstOrDefault()
            ?? throw new InvalidDataException("The clothing item has no editable worn parts.");
        bool isTusker = id == TuskerSleeves && target.ClothingBaseEffects[nativeBody.SetupId].CloObjectEffects.Any(effect => effect.Index == 10);
        uint material = 0;
        if (isTusker)
        {
            var setup = (Setup)engine.Read(nativeBody.SetupId);
            var effect = target.ClothingBaseEffects[nativeBody.SetupId].CloObjectEffects.Last(effect => effect.Index == 10);
            uint mesh = effect.ModelId.DataId != 0 ? effect.ModelId.DataId : setup.Parts[10].DataId;
            if (engine.Read(mesh) is GfxObj head && head.Surfaces.Any(surface => surface.DataId == TuskerHead)) material = TuskerHead;
        }
        Install(new ArmorPlacementConfig
        {
            ClothingTableId = id, OutfitTableIds = underlay, PartIndex = isTusker ? 10 : checked((int)firstPart.Index), SurfaceId = material
        }, null);
    }

    private bool Retarget(int part, uint surface)
    {
        if (config is null) return false;
        if (config.Fits.Count != 0 && !AllowDiscard())
            return false;
        var next = new ArmorPlacementConfig
        {
            ClothingTableId = config.ClothingTableId, OutfitTableIds = config.OutfitTableIds,
            PartIndex = part, SurfaceId = surface
        };
        Install(next, null, CurrentBody?.SetupId, reframe: false);
        Changed();
        return true;
    }

    private void RestorePart(int index)
    {
        updating = true;
        try { parts.SelectedItem = parts.Items.OfType<PartChoice>().FirstOrDefault(item => item.Index == index); }
        finally { updating = false; }
    }

    private void RestoreSurface(uint id)
    {
        updating = true;
        try { surfaces.SelectedItem = surfaces.Items.OfType<SurfaceChoice>().FirstOrDefault(item => item.Id == id); }
        finally { updating = false; }
    }

    private uint[] ReadUnderlay(uint target) => outfitIds.Text
        .Split([',', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(JsonFiles.Id).Where(item => item != target).Distinct().ToArray();

    private ClothingTable ReadClothing(uint id)
    {
        if (id >> 24 != 0x10 || engine.Read(id) is not ClothingTable table)
            throw new InvalidDataException("Enter a native clothing table ID beginning with 10.");
        return table;
    }

    private void Install(ArmorPlacementConfig next, string? path, uint? preferredBody = null, bool reframe = true)
    {
        var target = ReadClothing(next.ClothingTableId);
        var wholePart = new ArmorPlacementConfig
        {
            ClothingTableId = next.ClothingTableId, OutfitTableIds = next.OutfitTableIds, PartIndex = next.PartIndex
        };
        var native = ArmorPlacement.FindBodies(engine, wholePart).Select(body => new BodyChoice(body, $"{body.Name} · {body.SetupId:X8}")).ToArray();
        var initial = native.FirstOrDefault(row => row.Body.SetupId == preferredBody) ?? native.FirstOrDefault()
            ?? throw new InvalidDataException("The clothing item has no matching playable body.");
        _ = ArmorPlacement.ResolveOutfit(engine, next, initial.Body.SetupId);
        config = next;
        clothing = target;
        projectPath = path;
        dirty = false;
        updating = true;
        try
        {
            tableId.Text = JsonFiles.Hex(next.ClothingTableId);
            outfitIds.Text = string.Join(", ", next.OutfitTableIds.Select(JsonFiles.Hex));
            outfitSource.IsExpanded = false;
            bodies.ItemsSource = native;
            bodies.SelectedItem = initial;
        }
        finally { updating = false; }
        RefreshProjectName();
        LoadBody(reframe);
    }

    private void LoadBody(bool reframe = true)
    {
        if (config is null || clothing is null || CurrentBody is not { } body) return;
        var setup = (Setup)engine.Read(body.SetupId);
        var choices = clothing.ClothingBaseEffects[body.SetupId].CloObjectEffects.Select(effect => checked((int)effect.Index)).Distinct().Order()
            .Where(index => index < setup.Parts.Count).Select(index => new PartChoice(index, PartLabel(index))).ToArray();
        updating = true;
        try
        {
            parts.ItemsSource = choices;
            parts.SelectedItem = choices.FirstOrDefault(choice => choice.Index == config.PartIndex);
            SetFields(config.GetFit(body.SetupId));
        }
        finally { updating = false; }
        BuildScene(reframe);
    }

    private void BuildScene(bool reframe)
    {
        if (config is null || CurrentBody is not { } body) return;
        var outfit = ArmorPlacement.ResolveOutfit(engine, config, body.SetupId);
        var layers = config.OutfitTableIds.Where(id => id != config.ClothingTableId)
            .Select(id => engine.Dats.Get<ClothingTable>(id)).OfType<ClothingTable>()
            .Where(table => table.ClothingBaseEffects.ContainsKey(body.SetupId)).Append(outfit);
        var next = StudioPreview.Load(engine, outfit, body.SetupId, ArmorWorldCatalog.PreviewPalette(engine, layers, 420, .5));
        var rendered = next.Model.Children.OfType<Model3DGroup>().ToArray();
        next.Model.Transform = new ScaleTransform3D(body.NativeScale, body.NativeScale, body.NativeScale);
        visual.Content = next.Model;
        scene = next;
        geometry.Clear();
        activePart = null;
        ghosts = null;
        var available = new List<SurfaceChoice> { new(0, "Entire part") };

        if (parts.SelectedItem is PartChoice part && part.Index < rendered.Length)
        {
            var fallback = ((Setup)engine.Read(body.SetupId)).Parts[part.Index].DataId;
            var effect = outfit.ClothingBaseEffects[body.SetupId].CloObjectEffects.LastOrDefault(entry => entry.Index == part.Index);
            uint meshId = effect is not null && effect.ModelId.DataId != 0 ? effect.ModelId.DataId : fallback;
            var mesh = (GfxObj)engine.Read(meshId);
            var visibleSlots = mesh.Polygons.Values.Select(polygon => polygon.Stippling.HasFlag(StipplingType.NoPos) ? polygon.NegSurface : polygon.PosSurface)
                .Where(slot => slot >= 0 && slot < mesh.Surfaces.Count).Distinct().ToArray();
            activePart = rendered[part.Index];
            var originals = activePart.Children.OfType<GeometryModel3D>().ToArray();
            if (originals.Length != visibleSlots.Length)
                throw new InvalidDataException("The clothing preview could not match its drawn materials to the selected mesh.");
            for (int i = 0; i < originals.Length; i++)
            {
                uint id = mesh.Surfaces[visibleSlots[i]].DataId;
                var item = originals[i];
                var editable = new GeometryModel3D(item.Geometry, item.Material) { BackMaterial = item.BackMaterial, Transform = item.Transform };
                activePart.Children[activePart.Children.IndexOf(item)] = editable;
                geometry.Add(new EditableSurface(id, editable, item.Transform));
            }
            foreach (uint id in geometry.Select(item => item.Id).Distinct())
                available.Add(new SurfaceChoice(id, id == TuskerHead ? $"Snow Tusker head · {id:X8}" : $"Material {id:X8}"));
            ghosts = new Model3DGroup();
            activePart.Children.Add(ghosts);
        }

        updating = true;
        try
        {
            surfaces.ItemsSource = available;
            surfaces.SelectedItem = available.FirstOrDefault(item => item.Id == config.SurfaceId);
            surfaces.IsEnabled = geometry.Count != 0;
        }
        finally { updating = false; }
        ApplyPreviewFit();
        if (reframe) FrameBody();
    }

    private void ApplyPreviewFit()
    {
        if (config is null || CurrentBody is not { } body) return;
        var selection = geometry.Where(item => config.SurfaceId == 0 || item.Id == config.SurfaceId).ToArray();
        transformFields.IsEnabled = selection.Length != 0;
        ghosts?.Children.Clear();
        var fit = config.GetFit(body.SetupId);
        Matrix3D matrix = ToMatrix(fit.ToMatrix());
        foreach (var item in geometry)
        {
            bool moves = config.SurfaceId == 0 || item.Id == config.SurfaceId;
            Matrix3D transform = item.Native.Value;
            if (moves) transform.Append(matrix);
            item.Model.Transform = moves ? new MatrixTransform3D(transform) : item.Native;
            if (moves && !matrix.IsIdentity && original.IsChecked == true && ghosts is not null)
            {
                ghosts.Children.Add(new GeometryModel3D(item.Model.Geometry, ghostMaterial)
                {
                    BackMaterial = ghostMaterial, Transform = item.Native
                });
            }
        }
        Status(selection.Length == 0 ? "Choose a part and material available for this body." :
            $"{body.Name} · {PartLabel(config.PartIndex)} · {(config.SurfaceId == 0 ? "Entire part" : JsonFiles.Hex(config.SurfaceId))}");
    }

    private void ApplyFields()
    {
        if (config is null || CurrentBody is not { } body || !transformFields.IsEnabled) return;
        if (!TryReadFields(out var fit))
        {
            Status("Enter finite position and rotation values, with scale greater than zero.", true);
            return;
        }
        SetFit(body.SetupId, fit);
    }

    private bool TryReadFields(out ArmorPlacementTransform fit)
    {
        fit = new ArmorPlacementTransform();
        var stored = config is not null && CurrentBody is { } body ? config.GetFit(body.SetupId) : fit;
        double[] numbers = TransformValues(stored);
        for (int i = 0; i < values.Length; i++)
        {
            string text = values[i].Text.Trim();
            if (text == Display(numbers[i])) continue;
            if (!TryNumber(text, out numbers[i]) || i >= 6 && numbers[i] <= 0) return false;
        }
        fit = new ArmorPlacementTransform
        {
            X = numbers[0], Y = numbers[1], Z = numbers[2], Pitch = numbers[3], Yaw = numbers[4], Roll = numbers[5],
            ScaleX = numbers[6], ScaleY = numbers[7], ScaleZ = numbers[8]
        };
        return true;
    }

    private void SetFit(uint body, ArmorPlacementTransform fit)
    {
        if (config is null) return;
        _ = fit.ToMatrix();
        if (fit != config.GetFit(body))
        {
            config.Fits[body] = fit;
            Changed();
        }
        ApplyPreviewFit();
    }

    private void SetFields(ArmorPlacementTransform fit)
    {
        double[] numbers = TransformValues(fit);
        bool wasUpdating = updating;
        updating = true;
        try
        {
            for (int i = 0; i < numbers.Length; i++) values[i].Text = Display(numbers[i]);
        }
        finally { updating = wasUpdating; }
    }

    private static double[] TransformValues(ArmorPlacementTransform fit) =>
        [fit.X, fit.Y, fit.Z, fit.Pitch, fit.Yaw, fit.Roll, fit.ScaleX, fit.ScaleY, fit.ScaleZ];

    private void Nudge(int axis, int direction)
    {
        if (!TryNumber(values[axis].Text, out double value)) return;
        double candidate = value + Steps[axis] * direction;
        if (axis < 6 || candidate > 0) values[axis].Text = Display(candidate);
    }

    private void DragArmor(Vector3D worldOffset)
    {
        if (config is null || scene is null || activePart is null || CurrentBody is not { } body || !transformFields.IsEnabled) return;
        Matrix3D world = activePart.Transform.Value;
        world.Append(scene.Model.Transform.Value);
        if (!world.HasInverse) return;
        world.Invert();
        Vector3D move = world.Transform(worldOffset);
        ArmorPlacementTransform fit = config.GetFit(body.SetupId);
        fit = fit with { X = fit.X + move.X, Y = fit.Y + move.Y, Z = fit.Z + move.Z };
        SetFields(fit);
        SetFit(body.SetupId, fit);
    }

    private Vector3D ScreenOffset(Vector delta)
    {
        var forward = camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, camera.UpDirection);
        right.Normalize();
        var vertical = Vector3D.CrossProduct(right, forward);
        return (delta.X * right - delta.Y * vertical) * (camera.Width / viewport.ActualWidth);
    }

    private void FrameBody()
    {
        if (scene is not null) Frame(scene.Model.Bounds);
    }

    private void FrameSelection()
    {
        if (scene is null || config is null || activePart is null) return;
        Rect3D bounds = Rect3D.Empty;
        foreach (var item in geometry.Where(item => config.SurfaceId == 0 || config.SurfaceId == item.Id))
            bounds.Union(item.Model.Bounds);
        if (bounds.IsEmpty) return;
        Frame(scene.Model.Transform.TransformBounds(activePart.Transform.TransformBounds(bounds)));
    }

    private void Frame(Rect3D bounds)
    {
        if (bounds.IsEmpty) return;
        orbitCenter = new Point3D(bounds.X + bounds.SizeX * .5, bounds.Y + bounds.SizeY * .5, bounds.Z + bounds.SizeZ * .5);
        viewWidth = Math.Max(.04, Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ)) * 1.23);
        Aim();
    }

    private void Face(double horizontal)
    {
        yaw = horizontal;
        elevation = 0;
        Aim();
    }

    private void Aim()
    {
        double a = yaw * Math.PI / 180, b = elevation * Math.PI / 180;
        var ray = new Vector3D(Math.Cos(a) * Math.Cos(b), Math.Sin(a) * Math.Cos(b), Math.Sin(b)) * Math.Max(6, viewWidth * 2);
        camera.Position = orbitCenter + ray;
        camera.LookDirection = -ray;
        camera.Width = viewWidth * Math.Max(1, viewport.ActualWidth / Math.Max(1, viewport.ActualHeight));
    }

    private void ResetFit()
    {
        if (config is null || CurrentBody is not { } body) return;
        if (config.Fits.Remove(body.SetupId)) Changed();
        SetFields(config.GetFit(body.SetupId));
        ApplyPreviewFit();
    }

    private void OpenProject()
    {
        if (!AllowDiscard()) return;
        var dialog = new OpenFileDialog { Title = "Open armor placement", Filter = "Placement JSON (*.json)|*.json|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true) Install(ArmorPlacementConfig.Load(dialog.FileName), dialog.FileName);
    }

    private void SaveProject()
    {
        if (config is null) throw new InvalidOperationException("Load an outfit before saving a placement.");
        if (JsonFiles.Id(tableId.Text.Trim()) != config.ClothingTableId || !config.OutfitTableIds.SequenceEqual(ReadUnderlay(config.ClothingTableId)))
            throw new InvalidDataException("Load the edited outfit fields before saving a placement.");
        if (transformFields.IsEnabled)
        {
            if (!TryReadFields(out var fit)) throw new InvalidDataException("Complete the invalid transform values before saving.");
            _ = fit.ToMatrix();
        }
        var drawable = ArmorPlacement.FindBodies(engine, config).Select(body => body.SetupId).ToHashSet();
        foreach (var (body, fit) in config.Fits)
            if (!fit.ToMatrix().IsIdentity && !drawable.Contains(body))
                throw new InvalidDataException($"Body {body:X8} has a saved fit for a missing part or material.");
        string? destination = projectPath;
        if (destination is null)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save armor placement", Filter = "Placement JSON (*.json)|*.json", DefaultExt = ".json", FileName = "armor-placement.json"
            };
            if (dialog.ShowDialog(this) != true) return;
            destination = dialog.FileName;
        }
        config.Save(destination);
        projectPath = destination;
        dirty = false;
        RefreshProjectName();
        Status($"Saved {Path.GetFileName(destination)}.");
    }

    private bool AllowDiscard() => !dirty || MessageBox.Show(this, "Discard unsaved armor placement changes?",
        "Armor placement", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private void Changed()
    {
        dirty = true;
        RefreshProjectName();
    }

    private void RefreshProjectName()
    {
        project.Text = (projectPath is null ? "Unsaved placement" : Path.GetFileName(projectPath)) + (dirty ? " *" : "");
        project.ToolTip = projectPath;
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception error) { Status(error.Message, true); }
    }

    private bool Run(Func<bool> action)
    {
        try { return action(); }
        catch (Exception error) { Status(error.Message, true); return false; }
    }

    private void Status(string message, bool error = false)
    {
        status.Text = message;
        status.Foreground = error ? Brushes.LightSalmon : StudioTheme.Brush("Muted");
    }

    private Button Button(string text, Action action, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 3, 5, 1) };
        if (primary) button.Style = StudioTheme.PrimaryButton;
        button.Click += (_, _) => Run(action);
        return button;
    }

    private static FrameworkElement Field(string label, FrameworkElement element)
    {
        if (element is Control control && string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetName(control, label);
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(element);
        return panel;
    }

    private MountRiderBody? CurrentBody => (bodies.SelectedItem as BodyChoice)?.Body;
    private static bool TryNumber(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) && double.IsFinite(value);
    private static string Display(double value) => value.ToString("0.#####", CultureInfo.InvariantCulture);
    private static Matrix3D ToMatrix(Matrix4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
    private static string PartLabel(int index) => index switch
    {
        0 => "00 · Waist", 1 => "01 · Upper leg", 2 => "02 · Lower leg", 5 => "05 · Upper leg", 6 => "06 · Lower leg",
        9 => "09 · Chest", 10 => "10 · Left upper arm", 11 => "11 · Left forearm", 12 => "12 · Left hand",
        13 => "13 · Right upper arm", 14 => "14 · Right forearm", 15 => "15 · Right hand", 16 => "16 · Head", _ => $"{index:D2} · Body part"
    };

    private enum Gesture { None, Orbit, Pan, Move }
    private sealed record BodyChoice(MountRiderBody Body, string Label);
    private sealed record PartChoice(int Index, string Label);
    private sealed record SurfaceChoice(uint Id, string Label);
    private sealed record EditableSurface(uint Id, GeometryModel3D Model, Transform3D Native);
}
