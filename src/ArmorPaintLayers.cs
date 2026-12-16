using System.Windows;
using System.Windows.Media;

namespace ACAssetTool;

internal enum ArmorPaintBlendMode : byte
{
    Normal = 0,
    Multiply = 1,
    Screen = 2,
    Overlay = 3,
    SoftLight = 4,
    Darken = 5,
    Lighten = 6,
    Add = 7,
    Difference = 8
}

internal sealed record ArmorPaintLayerSnapshot(Guid Id, string Name, bool Visible, double Opacity, PixelImage Image,
    ArmorPaintBlendMode BlendMode = ArmorPaintBlendMode.Normal);
internal sealed record ArmorPaintStackSnapshot(PixelImage Basis, IReadOnlyList<ArmorPaintLayerSnapshot> Layers, Guid ActiveLayerId);

internal sealed class ArmorPaintLayer(Guid id, string name, bool visible, double opacity, byte[]? pixels = null,
    ArmorPaintBlendMode blendMode = ArmorPaintBlendMode.Normal)
{
    public Guid Id { get; } = id;
    public string Name { get; internal set; } = name;
    public bool Visible { get; internal set; } = visible;
    public double Opacity { get; internal set; } = opacity;
    public ArmorPaintBlendMode BlendMode { get; internal set; } = blendMode;
    internal byte[]? Pixels { get; set; } = pixels;
}

/// <summary>Paint layers use the same native UV coverage as the base texture.</summary>
internal sealed class ArmorPaintLayerStack
{
    public const int MaxLayers = 64;
    private const long MaxLayerBytes = 384L * 1024 * 1024;
    private readonly ArmorPaintSurface surface;
    private readonly List<ArmorPaintLayer> layers = [];
    private Guid activeLayerId;
    private long revision, nextRevision;

    public ArmorPaintLayerStack(PixelImage basis, IReadOnlyList<Meshes.Face> faces, ArmorPaintStackSnapshot? saved = null)
    {
        if (saved == null)
        {
            surface = new ArmorPaintSurface(basis, faces);
            var first = new ArmorPaintLayer(Guid.NewGuid(), "Paint 1", true, 1);
            layers.Add(first);
            activeLayerId = first.Id;
            return;
        }

        if (saved.Basis.Width != basis.Width || saved.Basis.Height != basis.Height ||
            saved.Basis.Bgra.Length != basis.Bgra.Length ||
            saved.Layers.Count is < 1 or > MaxLayers ||
            (long)saved.Basis.Bgra.Length * saved.Layers.Count > MaxLayerBytes)
            throw new InvalidDataException("The saved layer stack exceeds the texture dimensions or layer capacity.");
        surface = new ArmorPaintSurface(saved.Basis, faces);
        var ids = new HashSet<Guid>();
        foreach (var layer in saved.Layers)
        {
            if (layer.Id == Guid.Empty || !ids.Add(layer.Id) || !ValidSize(layer.Image))
                throw new InvalidDataException("The saved paint layer identifiers or texture sizes are invalid.");
            layers.Add(new(layer.Id, ValidateName(layer.Name), layer.Visible, ValidateOpacity(layer.Opacity),
                IsEmpty(layer.Image.Bgra) ? null : (byte[])layer.Image.Bgra.Clone(), ValidateBlendMode(layer.BlendMode)));
        }
        ActiveLayerId = saved.ActiveLayerId;
        CompositeOver(Basis, Image, FullArea);
    }

    public PixelImage Basis => surface.Basis;
    public PixelImage Image => surface.Image;
    public int Width => surface.Width;
    public int Height => surface.Height;
    public IReadOnlyList<ArmorPaintLayer> Layers => layers;
    public bool Changed => revision != 0;
    public ArmorPaintLayer ActiveLayer => layers[ActiveIndex()];
    internal Int32Rect FullArea => new(0, 0, Width, Height);
    internal ArmorPaintHistory.Transaction? PendingEdit { get; set; }

    public Guid ActiveLayerId
    {
        get => activeLayerId;
        set
        {
            if (!layers.Any(layer => layer.Id == value)) throw new ArgumentException("Select an existing paint layer.", nameof(value));
            activeLayerId = value;
        }
    }

    public ArmorPaintStackSnapshot ToSnapshot() => new(
        new(Width, Height, (byte[])Basis.Bgra.Clone()),
        layers.Select(layer => new ArmorPaintLayerSnapshot(layer.Id, layer.Name, layer.Visible, layer.Opacity,
            new(Width, Height, layer.Pixels == null ? new byte[Image.Bgra.Length] : (byte[])layer.Pixels.Clone()), layer.BlendMode)).ToArray(),
        activeLayerId);

    public Point UVToPixel(Point uv) => surface.UVToPixel(uv);
    public Int32Rect Bounds(double left, double top, double right, double bottom) => surface.Bounds(left, top, right, bottom);
    public PixelImage Copy(Int32Rect bounds) => surface.Copy(bounds);

    public ArmorPaintLayer AddLayer(string? name = null)
    {
        EnsureLayerSlot();
        var layer = new ArmorPaintLayer(Guid.NewGuid(), ValidateName(name ?? $"Paint {layers.Count + 1}"), true, 1);
        layers.Insert(ActiveIndex() + 1, layer);
        activeLayerId = layer.Id;
        MarkChanged();
        return layer;
    }

    public ArmorPaintLayer DuplicateLayer()
    {
        EnsureLayerSlot();
        var source = ActiveLayer;
        var duplicate = new ArmorPaintLayer(Guid.NewGuid(), source.Name[..Math.Min(source.Name.Length, 91)] + " copy",
            source.Visible, source.Opacity, source.Pixels == null ? null : (byte[])source.Pixels.Clone(), source.BlendMode);
        layers.Insert(ActiveIndex() + 1, duplicate);
        activeLayerId = duplicate.Id;
        UpdateComposite();
        return duplicate;
    }

    public void RemoveLayer()
    {
        int index = ActiveIndex();
        layers.RemoveAt(index);
        if (layers.Count == 0)
            layers.Add(new(Guid.NewGuid(), "Paint 1", true, 1));
        activeLayerId = layers[Math.Min(index, layers.Count - 1)].Id;
        UpdateComposite();
    }

    public bool MoveLayer(int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        int from = ActiveIndex(), to = from + direction;
        if ((uint)to >= layers.Count) return false;
        (layers[from], layers[to]) = (layers[to], layers[from]);
        UpdateComposite();
        return true;
    }

    public void RenameLayer(string name)
    {
        var layer = ActiveLayer;
        name = ValidateName(name);
        if (layer.Name == name) return;
        layer.Name = name;
        MarkChanged();
    }

    public void SetLayerVisible(bool value)
    {
        var layer = ActiveLayer;
        if (layer.Visible == value) return;
        layer.Visible = value;
        UpdateComposite();
    }

    public void SetLayerOpacity(double value)
    {
        value = ValidateOpacity(value);
        var layer = ActiveLayer;
        if (layer.Opacity == value) return;
        layer.Opacity = value;
        UpdateComposite();
    }

    public void SetLayerBlendMode(ArmorPaintBlendMode value)
    {
        value = ValidateBlendMode(value);
        var layer = ActiveLayer;
        if (layer.BlendMode == value) return;
        layer.BlendMode = value;
        UpdateComposite();
    }

    public Int32Rect Stamp(Point center, double radius, double opacity, Color color,
        bool erase, byte[]? clonePixels = null, Vector cloneOffset = default, double hardness = ArmorPaintSurface.DefaultHardness)
    {
        var layer = ActiveLayer;
        if (erase && layer.Pixels == null) return Int32Rect.Empty;
        var pixels = GetPaintPixels(layer);
        var area = surface.StampOnto(pixels, center, radius, opacity, color, erase, clonePixels, cloneOffset, hardness,
            bounds => PendingEdit?.Capture(layer, bounds));
        return RefreshMovedPixels(area);
    }

    public Int32Rect Paste(PixelImage decal, Point center, double scale, double degrees, double opacity)
    {
        var layer = ActiveLayer;
        var area = surface.PasteOnto(GetPaintPixels(layer), decal, center, scale, degrees, opacity,
            bounds => PendingEdit?.Capture(layer, bounds));
        return RefreshMovedPixels(area);
    }

    /// <summary>Shows the paint over a replacement base without changing the undyed edit.</summary>
    public void CompositeOver(PixelImage basis, PixelImage destination, Int32Rect area)
    {
        if (!ValidSize(basis) || !ValidSize(destination))
            throw new ArgumentException("Palette preview and destination must match the paint texture dimensions.");
        if (ReferenceEquals(destination.Bgra, Basis.Bgra))
            throw new ArgumentException("The original paint texture is read-only.", nameof(destination));
        if (ReferenceEquals(basis.Bgra, destination.Bgra))
            throw new ArgumentException("Composite to a separate image to preserve the palette base.", nameof(destination));
        if (area.Width == 0 || area.Height == 0) return;
        if ((uint)area.X >= Width || (uint)area.Y >= Height || area.Width > Width - area.X || area.Height > Height - area.Y)
            throw new ArgumentOutOfRangeException(nameof(area));

        byte[] output = destination.Bgra;
        int stride = Width * 4, left = area.X * 4, rowBytes = area.Width * 4;
        for (int y = area.Y; y < area.Y + area.Height; y++)
        {
            int start = y * stride + left;
            Buffer.BlockCopy(basis.Bgra, start, output, start, rowBytes);
        }
        foreach (var layer in layers)
        {
            if (!layer.Visible || layer.Opacity <= 0 || layer.Pixels is not { } paint) continue;
            for (int y = area.Y; y < area.Y + area.Height; y++)
            {
                int start = y * stride + left, end = start + rowBytes;
                for (int slot = start; slot < end; slot += 4)
                    if (paint[slot + 3] != 0)
                        ArmorPaintSurface.Blend(output, slot, paint[slot], paint[slot + 1], paint[slot + 2], paint[slot + 3],
                            layer.Opacity, layer.BlendMode);
            }
        }
    }

    internal sealed record LayerLayout(ArmorPaintLayer Layer, string Name, bool Visible, double Opacity, ArmorPaintBlendMode BlendMode);
    internal sealed record Layout(LayerLayout[] Layers, Guid ActiveLayerId, long Revision);

    internal Layout CaptureLayout() =>
        new(layers.Select(layer => new LayerLayout(layer, layer.Name, layer.Visible, layer.Opacity, layer.BlendMode)).ToArray(),
            activeLayerId, revision);

    internal void RestoreLayout(Layout layout)
    {
        layers.Clear();
        foreach (var item in layout.Layers)
        {
            item.Layer.Name = item.Name;
            item.Layer.Visible = item.Visible;
            item.Layer.Opacity = item.Opacity;
            item.Layer.BlendMode = item.BlendMode;
            layers.Add(item.Layer);
        }
        activeLayerId = layout.ActiveLayerId;
        revision = layout.Revision;
        CompositeOver(Basis, Image, FullArea);
    }

    internal void RestoreRevision(long value) => revision = value;

    private int ActiveIndex() => layers.FindIndex(layer => layer.Id == activeLayerId);
    private void MarkChanged() => revision = ++nextRevision;

    private void UpdateComposite()
    {
        MarkChanged();
        CompositeOver(Basis, Image, FullArea);
    }

    private Int32Rect RefreshMovedPixels(Int32Rect area)
    {
        if (area.Width == 0 || area.Height == 0) return Int32Rect.Empty;
        MarkChanged();
        CompositeOver(Basis, Image, area);
        return area;
    }

    private byte[] GetPaintPixels(ArmorPaintLayer layer)
    {
        return layer.Pixels ??= new byte[Image.Bgra.Length];
    }

    private void EnsureLayerSlot()
    {
        if (layers.Count >= MaxLayers)
            throw new InvalidOperationException($"This surface already has {MaxLayers} paint layers.");
        if ((layers.Count + 1L) * Image.Bgra.Length > MaxLayerBytes)
            throw new InvalidOperationException("The paint layers for this surface reached their texture memory limit.");
    }

    private bool ValidSize(PixelImage image) =>
        image.Width == Width && image.Height == Height && image.Bgra.Length == Image.Bgra.Length;

    private static string ValidateName(string value)
    {
        string name = value.Trim();
        if (name.Length is < 1 or > 96) throw new ArgumentException("Use a layer name between 1 and 96 characters.", nameof(value));
        return name;
    }

    private static double ValidateOpacity(double value)
    {
        if (!double.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(value));
        return value;
    }

    private static ArmorPaintBlendMode ValidateBlendMode(ArmorPaintBlendMode value) => Enum.IsDefined(value)
        ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private static bool IsEmpty(byte[] pixels)
    {
        for (int slot = 3; slot < pixels.Length; slot += 4)
            if (pixels[slot] != 0) return false;
        return true;
    }
}

/// <summary>History captures only the tiles touched by a paint gesture.</summary>
internal sealed class ArmorPaintHistory
{
    private const long ByteLimit = 256L * 1024 * 1024;
    private readonly LinkedList<Change> undo = [], redo = [];
    private Transaction? pending;
    private int limit = 25;

    public int Limit
    {
        get => limit;
        set { limit = Math.Clamp(value, 1, 100); Trim(); }
    }

    public int UndoCount => undo.Count;
    public int RedoCount => redo.Count;

    public void Begin(ArmorPaintLayerStack stack)
    {
        Commit();
        if (stack.PendingEdit != null) throw new InvalidOperationException("This surface already has a paint edit in progress.");
        pending = new Transaction(stack);
        stack.PendingEdit = pending;
    }

    public bool Commit()
    {
        if (pending == null) return false;
        var transaction = pending;
        pending = null;
        transaction.Stack.PendingEdit = null;
        var change = transaction.Complete();
        if (change == null) return false;
        undo.AddLast(change);
        redo.Clear();
        Trim();
        return true;
    }

    public ArmorPaintLayerStack? Undo() => Step(undo, redo, false);
    public ArmorPaintLayerStack? Redo() => Step(redo, undo, true);

    private ArmorPaintLayerStack? Step(LinkedList<Change> from, LinkedList<Change> to, bool forward)
    {
        Commit();
        if (from.Last is not { } current) return null;
        var change = current.Value;
        change.Apply(forward);
        from.RemoveLast();
        to.AddLast(change);
        return change.Stack;
    }

    private void Trim()
    {
        long bytes = undo.Sum(entry => entry.Bytes) + redo.Sum(entry => entry.Bytes);
        while (undo.Count + redo.Count > limit || (undo.Count + redo.Count > 1 && bytes > ByteLimit))
        {
            var from = undo.Count > 0 ? undo : redo;
            bytes -= from.First!.Value.Bytes;
            from.RemoveFirst();
        }
    }

    internal sealed class Transaction(ArmorPaintLayerStack stack)
    {
        private const int TileSize = 64;
        private readonly ArmorPaintLayerStack.Layout before = stack.CaptureLayout();
        private readonly Dictionary<(ArmorPaintLayer Layer, int X, int Y), TileBefore> tiles = [];
        public ArmorPaintLayerStack Stack { get; } = stack;

        public void Capture(ArmorPaintLayer layer, Int32Rect bounds)
        {
            if (bounds.Width == 0 || bounds.Height == 0) return;
            int right = bounds.X + bounds.Width, bottom = bounds.Y + bounds.Height;
            for (int y = bounds.Y / TileSize * TileSize; y < bottom; y += TileSize)
            for (int x = bounds.X / TileSize * TileSize; x < right; x += TileSize)
            {
                var key = (layer, x, y);
                if (tiles.ContainsKey(key)) continue;
                var area = new Int32Rect(x, y, Math.Min(TileSize, Stack.Width - x), Math.Min(TileSize, Stack.Height - y));
                var tile = new TileBefore(layer, area, ReadTile(layer, area));
                tiles.Add(key, tile);
            }
        }

        internal Change? Complete()
        {
            var after = Stack.CaptureLayout();
            var edits = new List<TileEdit>();
            foreach (var tile in tiles.Values)
            {
                byte[] refreshed = ReadTile(tile.Layer, tile.Area);
                if (!tile.Bytes.AsSpan().SequenceEqual(refreshed)) edits.Add(new(tile.Layer, tile.Area, tile.Bytes, refreshed));
            }
            if (edits.Count == 0 && before.Layers.SequenceEqual(after.Layers))
            {
                Stack.RestoreRevision(before.Revision);
                return null;
            }
            long layerBytes = before.Layers.Select(state => state.Layer).Except(after.Layers.Select(state => state.Layer))
                .Concat(after.Layers.Select(state => state.Layer).Except(before.Layers.Select(state => state.Layer)))
                .Sum(layer => (long)(layer.Pixels?.Length ?? 0));
            return new Change(Stack, before, after, edits, layerBytes + edits.Sum(edit => (long)edit.Before.Length + edit.After.Length));
        }

        private byte[] ReadTile(ArmorPaintLayer layer, Int32Rect area)
        {
            var bytes = new byte[area.Width * area.Height * 4];
            for (int y = 0; y < area.Height; y++)
                Buffer.BlockCopy(layer.Pixels!, ((area.Y + y) * Stack.Width + area.X) * 4, bytes, y * area.Width * 4, area.Width * 4);
            return bytes;
        }
    }

    private sealed record TileBefore(ArmorPaintLayer Layer, Int32Rect Area, byte[] Bytes);
    internal sealed record TileEdit(ArmorPaintLayer Layer, Int32Rect Area, byte[] Before, byte[] After)
    {
        internal void Apply(int stride, bool forward)
        {
            var data = forward ? After : Before;
            for (int y = 0; y < Area.Height; y++)
                Buffer.BlockCopy(data, y * Area.Width * 4, Layer.Pixels!, ((Area.Y + y) * stride + Area.X) * 4, Area.Width * 4);
        }
    }

    internal sealed record Change(ArmorPaintLayerStack Stack, ArmorPaintLayerStack.Layout Before,
        ArmorPaintLayerStack.Layout After, List<TileEdit> Tiles, long Bytes)
    {
        internal void Apply(bool forward)
        {
            foreach (var tile in Tiles) tile.Apply(Stack.Width, forward);
            Stack.RestoreLayout(forward ? After : Before);
        }
    }
}
