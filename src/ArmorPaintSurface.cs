using System.Windows;
using System.Windows.Media;
using Vector2 = System.Numerics.Vector2;

namespace ACAssetTool;

internal readonly record struct ArmorPaintKey(int Part, int Material);
internal sealed record ArmorPaintEdit(ArmorPaintKey Key, PixelImage Image, ArmorPaintStackSnapshot? Layers = null);

/// <summary>Texture-space editing for the rendered UV footprint of one armor material.</summary>
internal sealed class ArmorPaintSurface
{
    public const double DefaultHardness = 2d / 3;
    private readonly byte[] original;
    private readonly bool[] coverage;
    public PixelImage Image { get; }
    internal PixelImage Basis { get; }
    public int Width => Image.Width;
    public int Height => Image.Height;
    public bool Changed => !Image.Bgra.AsSpan().SequenceEqual(original);

    public ArmorPaintSurface(PixelImage input, IReadOnlyList<Meshes.Face> faces)
    {
        original = (byte[])input.Bgra.Clone();
        Basis = new(input.Width, input.Height, original);
        Image = new(input.Width, input.Height, (byte[])original.Clone());
        coverage = new bool[checked(Width * Height)];
        foreach (var face in faces)
            for (int i = 1; i < face.Corners.Count - 1; i++)
                Rasterize(face.Corners[0].UV, face.Corners[i].UV, face.Corners[i + 1].UV);
    }

    public static Point InterpolateUV(Point a, Point b, Point c, double wa, double wb, double wc) =>
        new(a.X * wa + b.X * wb + c.X * wc, a.Y * wa + b.Y * wb + c.Y * wc);

    public Point UVToPixel(Point uv) => new(Wrap(uv.X) * Width, Wrap(uv.Y) * Height);

    private static double Wrap(double value)
    {
        if (value is >= 0 and <= 1) return Math.Min(value, Math.BitDecrement(1d));
        return value - Math.Floor(value);
    }

    private void Rasterize(Vector2 a, Vector2 b, Vector2 c)
    {
        var min = Vector2.Min(a, Vector2.Min(b, c));
        var max = Vector2.Max(a, Vector2.Max(b, c));
        if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(max.X) || !float.IsFinite(max.Y))
            return;
        // Enormously repeated UVs have no useful single island boundary.
        // Their material is still isolated from every other lock target.
        if (max.X - min.X > 8 || max.Y - min.Y > 8 ||
            Math.Max(Math.Max(Math.Abs(min.X), Math.Abs(max.X)), Math.Max(Math.Abs(min.Y), Math.Abs(max.Y))) > 100000)
        {
            Array.Fill(coverage, true);
            return;
        }
        float area = Edge(a, b, c);
        if (Math.Abs(area) < 1e-10) return;
        float sign = Math.Sign(area);
        for (int tileY = (int)Math.Floor(min.Y); tileY <= (int)Math.Floor(max.Y); tileY++)
        for (int tileX = (int)Math.Floor(min.X); tileX <= (int)Math.Floor(max.X); tileX++)
        {
            var tile = new Vector2(tileX, tileY);
            var bounds = Bounds((min.X - tileX) * Width, (min.Y - tileY) * Height,
                                (max.X - tileX) * Width, (max.Y - tileY) * Height);
            for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
            for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
            {
                var point = tile + new Vector2((x + .5f) / Width, (y + .5f) / Height);
                if (sign * Edge(a, b, point) >= -1e-7f && sign * Edge(b, c, point) >= -1e-7f &&
                    sign * Edge(c, a, point) >= -1e-7f)
                    coverage[y * Width + x] = true;
            }
        }
    }

    private static float Edge(Vector2 a, Vector2 b, Vector2 p) =>
        (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    public Int32Rect Bounds(double left, double top, double right, double bottom)
    {
        int x1 = (int)Math.Clamp(Math.Floor(left), 0, Width);
        int y1 = (int)Math.Clamp(Math.Floor(top), 0, Height);
        int x2 = (int)Math.Clamp(Math.Ceiling(right), x1, Width);
        int y2 = (int)Math.Clamp(Math.Ceiling(bottom), y1, Height);
        return new(x1, y1, x2 - x1, y2 - y1);
    }

    public Int32Rect Stamp(Point center, double radius, double opacity, Color color,
        bool erase, byte[]? clonePixels = null, Vector cloneOffset = default, double hardness = DefaultHardness) =>
        StampOnto(Image.Bgra, center, radius, opacity, color, erase, clonePixels, cloneOffset, hardness);

    internal Int32Rect StampOnto(byte[] destination, Point center, double radius, double opacity, Color color,
        bool erase, byte[]? clonePixels, Vector cloneOffset, double hardness, Action<Int32Rect>? capture = null)
    {
        if (!double.IsFinite(hardness) || hardness is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(hardness));
        if (radius <= 0 || opacity <= 0) return Int32Rect.Empty;
        var bounds = Bounds(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);
        capture?.Invoke(bounds);
        double radiusSquared = radius * radius;
        double edgeSlope = hardness == DefaultHardness ? 3 : 1 / (1 - hardness);
        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
        for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
        {
            int pixel = y * Width + x;
            if (!coverage[pixel]) continue;
            double dx = x + .5 - center.X, dy = y + .5 - center.Y;
            double distanceSquared = dx * dx + dy * dy;
            if (distanceSquared > radiusSquared) continue;
            double falloff = hardness == 1 ? opacity : Math.Clamp((1 - Math.Sqrt(distanceSquared) / radius) * edgeSlope, 0, 1) * opacity;
            if (falloff <= 0) continue;
            if (erase) Restore(destination, pixel * 4, falloff);
            else if (clonePixels != null)
            {
                int sx = (int)Math.Floor(x + .5 + cloneOffset.X), sy = (int)Math.Floor(y + .5 + cloneOffset.Y);
                if ((uint)sx < Width && (uint)sy < Height)
                {
                    int sample = (sy * Width + sx) * 4;
                    Blend(destination, pixel * 4, clonePixels[sample], clonePixels[sample + 1], clonePixels[sample + 2], clonePixels[sample + 3], falloff);
                }
            }
            else Blend(destination, pixel * 4, color.B, color.G, color.R, color.A, falloff);
        }
        return bounds;
    }

    private void Restore(byte[] destination, int slot, double strength)
    {
        if (!ReferenceEquals(destination, Image.Bgra))
        {
            // Removing paint from a transparent layer reveals what is underneath.
            byte alpha = (byte)Math.Round(destination[slot + 3] * (1 - strength));
            if (alpha == 0) Array.Clear(destination, slot, 4);
            else destination[slot + 3] = alpha;
            return;
        }
        for (int channel = 0; channel < 4; channel++)
            destination[slot + channel] = (byte)Math.Round(destination[slot + channel] * (1 - strength) + original[slot + channel] * strength);
    }

    internal static void Blend(byte[] destination, int slot, byte blue, byte green, byte red, byte alpha, double strength,
        ArmorPaintBlendMode mode = ArmorPaintBlendMode.Normal)
    {
        double source = alpha / 255d * strength;
        if (source <= 0) return;
        double backdrop = destination[slot + 3] / 255d;
        if (mode == ArmorPaintBlendMode.Normal && source >= 1)
        {
            destination[slot] = blue;
            destination[slot + 1] = green;
            destination[slot + 2] = red;
            destination[slot + 3] = 255;
            return;
        }
        double retained = backdrop * (1 - source);
        double total = source + retained;
        byte outputAlpha = (byte)Math.Round(total * 255);
        if (outputAlpha == 0) return;
        if (mode == ArmorPaintBlendMode.Normal || backdrop == 0)
        {
            destination[slot] = (byte)Math.Round((blue * source + destination[slot] * retained) / total);
            destination[slot + 1] = (byte)Math.Round((green * source + destination[slot + 1] * retained) / total);
            destination[slot + 2] = (byte)Math.Round((red * source + destination[slot + 2] * retained) / total);
        }
        else
        {
            destination[slot] = BlendChannel(destination[slot], blue, mode, backdrop, source, retained, total);
            destination[slot + 1] = BlendChannel(destination[slot + 1], green, mode, backdrop, source, retained, total);
            destination[slot + 2] = BlendChannel(destination[slot + 2], red, mode, backdrop, source, retained, total);
        }
        destination[slot + 3] = outputAlpha;
    }

    private static byte BlendChannel(byte bottom, byte top, ArmorPaintBlendMode mode, double backdrop, double source,
        double retained, double total)
    {
        double b = bottom / 255d, t = top / 255d;
        double blend = mode switch
        {
            ArmorPaintBlendMode.Multiply => b * t,
            ArmorPaintBlendMode.Screen => 1 - (1 - b) * (1 - t),
            ArmorPaintBlendMode.Overlay => b <= .5 ? 2 * b * t : 1 - 2 * (1 - b) * (1 - t),
            ArmorPaintBlendMode.SoftLight => SoftLight(b, t),
            ArmorPaintBlendMode.Darken => Math.Min(b, t),
            ArmorPaintBlendMode.Lighten => Math.Max(b, t),
            ArmorPaintBlendMode.Add => Math.Min(1, b + t),
            ArmorPaintBlendMode.Difference => Math.Abs(b - t),
            _ => t
        };
        // The blend only applies where the backdrop exists. Transparent pixels use the source color.
        double over = top * (1 - backdrop) + blend * 255 * backdrop;
        return (byte)Math.Clamp(Math.Round((over * source + bottom * retained) / total), 0, 255);
    }

    private static double SoftLight(double bottom, double top)
    {
        if (top <= .5) return bottom - (1 - 2 * top) * bottom * (1 - bottom);
        double curve = bottom <= .25 ? ((16 * bottom - 12) * bottom + 4) * bottom : Math.Sqrt(bottom);
        return bottom + (2 * top - 1) * (curve - bottom);
    }

    public PixelImage Copy(Int32Rect bounds)
    {
        if (bounds.Width < 1 || bounds.Height < 1) throw new InvalidDataException("Select an area on the UV texture first.");
        byte[] pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        for (var row = 0; row < bounds.Height; row++)
            Buffer.BlockCopy(Image.Bgra, ((bounds.Y + row) * Width + bounds.X) * 4,
                pixels, row * bounds.Width * 4, bounds.Width * 4);
        return new(bounds.Width, bounds.Height, pixels);
    }

    public Int32Rect Paste(PixelImage decal, Point center, double scale, double degrees, double opacity) =>
        PasteOnto(Image.Bgra, decal, center, scale, degrees, opacity);

    internal Int32Rect PasteOnto(byte[] destination, PixelImage decal, Point center, double scale, double degrees,
        double opacity, Action<Int32Rect>? capture = null)
    {
        double radians = degrees * Math.PI / 180, cosine = Math.Cos(radians), sine = Math.Sin(radians);
        double halfW = decal.Width * scale / 2, halfH = decal.Height * scale / 2;
        double extentX = Math.Abs(cosine) * halfW + Math.Abs(sine) * halfH;
        double extentY = Math.Abs(sine) * halfW + Math.Abs(cosine) * halfH;
        var bounds = Bounds(center.X - extentX, center.Y - extentY, center.X + extentX, center.Y + extentY);
        capture?.Invoke(bounds);
        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
        for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
        {
            int pixel = y * Width + x;
            if (!coverage[pixel]) continue;
            double dx = x + .5 - center.X, dy = y + .5 - center.Y;
            int sx = (int)Math.Floor((cosine * dx + sine * dy) / scale + decal.Width / 2d);
            int sy = (int)Math.Floor((-sine * dx + cosine * dy) / scale + decal.Height / 2d);
            if ((uint)sx >= decal.Width || (uint)sy >= decal.Height) continue;
            int read = (sy * decal.Width + sx) * 4;
            Blend(destination, pixel * 4, decal.Bgra[read], decal.Bgra[read + 1], decal.Bgra[read + 2], decal.Bgra[read + 3], opacity);
        }
        return bounds;
    }
}

internal static class ArmorPaintDraft
{
    public static (ArmorBuilderDocument Document, Dictionary<int,int> SourceMaterialByEdit) Apply(
        ArmorBuilderDocument basis, IReadOnlyList<ArmorPaintEdit> edits, string newFolder)
    {
        if (Directory.Exists(newFolder)) throw new IOException("Choose a new painted texture folder.");
        var document = ArmorGeometry.Clone(basis);
        var assignments = document.Assignments.ToDictionary(a => a.TriangleId, a => a.PartIndex);
        var changes = new Dictionary<int,int>();
        var seen = new HashSet<ArmorPaintKey>();
        Directory.CreateDirectory(newFolder);
        foreach (var edit in edits)
        {
            if (!seen.Add(edit.Key)) throw new InvalidDataException("An armor surface was edited twice in the same commit.");
            var original = document.Materials.Single(m => m.Index == edit.Key.Material);
            var uses = document.Triangles.Where(t => t.Material == original.Index).ToArray();
            var forPart = uses.Where(t => assignments[t.Id] == edit.Key.Part).ToArray();
            if (forPart.Length == 0) throw new InvalidDataException("The painted part no longer uses that material.");
            var material = uses.Length == forPart.Length ? original : new ArmorBuilderMaterial
            {
                Index = document.Materials.Count, Name = original.Name + " · " + document.Parts.Single(p => p.Index == edit.Key.Part).Name,
                NativeSurfaceId = original.NativeSurfaceId, NativeTextureId = original.NativeTextureId,
                NativePaletteId = original.NativePaletteId, NativeClothingTableId = original.NativeClothingTableId
            };
            if (material != original) document.Materials.Add(material);
            string png = Path.Combine(newFolder, $"part-{edit.Key.Part}-material-{material.Index}.png");
            edit.Image.SavePng(png);
            material.TexturePath = png;
            material.TextureSHA256 = Engine.Hash(png);
            material.UseNativeTexture = false;
            material.PaintLayerPath = material.PaintLayerSHA256 = null;
            if (edit.Layers != null)
            {
                string layerPath = Path.ChangeExtension(png, ".armorpaint");
                ArmorPaintLayerArchive.Save(layerPath, edit.Layers);
                material.PaintLayerPath = layerPath;
                material.PaintLayerSHA256 = Engine.Hash(layerPath);
            }
            foreach (var triangle in forPart) triangle.Material = material.Index;
            changes.Add(material.Index, original.Index);
        }
        ArmorGeometry.Validate(document);
        return (document,changes);
    }
}
