using System.Globalization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public PaletteEdit? Palette { get; set; }
    public PaletteSetEdit? PaletteSet { get; set; }
}

/// <summary>
/// Colors retain their positions: texture pixels and clothing shade ranges refer
/// to palette indices, so resizing/reordering an existing palette is not implicit.
/// </summary>
public sealed class PaletteEdit
{
    public List<string> Colors { get; set; } = [];
    public string? PreviewFile { get; set; }
}

public sealed class PaletteSetEdit
{
    public List<string> Palettes { get; set; } = [];
}

public static class PaletteEditing
{
    public const int MaximumColors = 65536;

    public static void Export(DBObj obj, AssetRecord record, string folder)
    {
        switch (obj)
        {
            case Palette palette:
                Validate(palette);
                var preview = $"palette_{palette.Id:X8}.png";
                record.Palette = new PaletteEdit
                {
                    Colors = palette.Colors.Select(FormatColor).ToList(),
                    PreviewFile = preview
                };
                SaveSwatches(palette, Engine.SafePath(folder, preview));
                break;
            case PalSet set:
                Validate(set);
                record.PaletteSet = new PaletteSetEdit
                {
                    Palettes = set.Palettes.Select(p => JsonFiles.Hex(p.DataId)).ToList()
                };
                break;
        }
    }

    public static void Apply(DBObj obj, AssetRecord record)
    {
        if (obj is Palette palette && record.Palette is { } edit)
        {
            if (edit.Colors == null || edit.Colors.Count != palette.Colors.Count)
                throw new InvalidDataException($"Palette {palette.Id:X8}: keep its original {palette.Colors.Count} color entries. Texture and clothing indices depend on their positions.");
            // Parse every entry before replacing anything, so an invalid color cannot
            // leave an object half-edited in an interactive editor.
            var colors = new List<ColorARGB>(edit.Colors.Count);
            for (int i = 0; i < edit.Colors.Count; i++)
            {
                try { colors.Add(ParseColor(edit.Colors[i])); }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"Palette {palette.Id:X8}, index {i}: {ex.Message}", ex);
                }
            }
            palette.Colors = colors;
        }
        if (obj is PalSet set && record.PaletteSet is { } setEdit)
        {
            if (setEdit.Palettes == null || setEdit.Palettes.Count is < 1 or > MaximumColors)
                throw new InvalidDataException($"Palette set {set.Id:X8} must contain 1–{MaximumColors:N0} palette references.");
            var palettes = new List<QualifiedDataId<Palette>>(setEdit.Palettes.Count);
            for (int i = 0; i < setEdit.Palettes.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(setEdit.Palettes[i]))
                    throw new InvalidDataException($"Palette set {set.Id:X8}, entry {i}: a palette ID is required.");
                uint id;
                try { id = JsonFiles.Id(setEdit.Palettes[i]); }
                catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
                {
                    throw new InvalidDataException($"Palette set {set.Id:X8}, entry {i}: use a hexadecimal palette ID such as 0x04000001.", ex);
                }
                if ((id >> 24) != 4)
                    throw new InvalidDataException($"Palette set {set.Id:X8}, entry {i}: {id:X8} is not a palette ID (04xxxxxx).");
                palettes.Add(id);
            }
            set.Palettes = palettes;
        }
        Validate(obj);
    }

    public static void Validate(DBObj obj)
    {
        switch (obj)
        {
            case Palette palette:
                if (palette.Colors == null || palette.Colors.Count is < 1 or > MaximumColors)
                    throw new InvalidDataException($"Palette {palette.Id:X8} must contain 1–{MaximumColors:N0} colors.");
                if (palette.Colors.Any(color => color == null))
                    throw new InvalidDataException($"Palette {palette.Id:X8} contains a missing color entry.");
                break;
            case PalSet set:
                if (set.Palettes == null || set.Palettes.Count is < 1 or > MaximumColors)
                    throw new InvalidDataException($"Palette set {set.Id:X8} must contain 1–{MaximumColors:N0} palette references.");
                if (set.Palettes.Any(palette => palette == null || (palette.DataId >> 24) != 4))
                    throw new InvalidDataException($"Palette set {set.Id:X8} contains a reference that is not a palette ID (04xxxxxx).");
                break;
        }
    }

    public static string FormatColor(ColorARGB color) =>
        $"#{color.Alpha:X2}{color.Red:X2}{color.Green:X2}{color.Blue:X2}";

    public static ColorARGB ParseColor(string text)
    {
        var value = text?.Trim();
        if (value == null || value.Length != 9 || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint argb))
            throw new InvalidDataException("Use an eight-digit #AARRGGBB color, for example #FF336699. The first two digits are alpha.");
        return new ColorARGB
        {
            Alpha = (byte)(argb >> 24), Red = (byte)(argb >> 16),
            Green = (byte)(argb >> 8), Blue = (byte)argb
        };
    }

    /// <summary>
    /// Reference PNG only; color edits are applied through the indexed Colors list.
    /// Small palettes use 16 columns, large palettes 256. Transparent cells retain
    /// their actual alpha rather than baking in a checkerboard.
    /// </summary>
    public static void SaveSwatches(Palette palette, string path)
    {
        Validate(palette);
        int columns = palette.Colors.Count <= 256 ? Math.Min(16, palette.Colors.Count) : 256;
        int cellSize = palette.Colors.Count <= 256 ? 12 : 4;
        int rows = (palette.Colors.Count + columns - 1) / columns;
        int width = columns * cellSize, height = rows * cellSize;
        var bytes = new byte[checked(width * height * 4)];
        for (int index = 0; index < palette.Colors.Count; index++)
        {
            var color = palette.Colors[index];
            int left = index % columns * cellSize, top = index / columns * cellSize;
            for (int y = top; y < top + cellSize; y++)
            for (int x = left; x < left + cellSize; x++)
            {
                int offset = (y * width + x) * 4;
                bytes[offset] = color.Blue; bytes[offset + 1] = color.Green;
                bytes[offset + 2] = color.Red; bytes[offset + 3] = color.Alpha;
            }
        }
        new PixelImage(width, height, bytes).SavePng(path);
    }
}
