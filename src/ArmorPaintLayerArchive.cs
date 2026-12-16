using System.IO.Compression;
using System.Text;

namespace ACAssetTool;

/// <summary>Lossless, self-contained storage for the editor's unflattened pixels.</summary>
internal static class ArmorPaintLayerArchive
{
    private const uint LegacyMagic = 0x31504C41;
    private const uint Magic = 0x32504C41;
    private const long MaxPixelBytes = 512L * 1024 * 1024;
    private const int MaxNameBytes = 512;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static void Save(string path, ArmorPaintStackSnapshot stack)
    {
        int size = ValidateDimensions(stack.Basis.Width, stack.Basis.Height, stack.Layers.Count);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var zipped = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new BinaryWriter(zipped, Utf8);
        writer.Write(Magic);
        writer.Write(stack.Basis.Width);
        writer.Write(stack.Basis.Height);
        writer.Write(stack.Layers.Count);
        writer.Write(stack.ActiveLayerId.ToByteArray());
        WritePixels(writer,stack.Basis,stack.Basis.Width,stack.Basis.Height,size);
        foreach (var layer in stack.Layers)
        {
            byte[] name = Utf8.GetBytes(layer.Name);
            if (name.Length is 0 or > MaxNameBytes)
                throw new InvalidDataException("The layer name is missing or too long.");
            writer.Write(layer.Id.ToByteArray());
            writer.Write(name.Length);
            writer.Write(name);
            writer.Write(layer.Visible);
            writer.Write(layer.Opacity);
            if (!Enum.IsDefined(layer.BlendMode)) throw new InvalidDataException("The paint layer blend mode is invalid.");
            writer.Write((byte)layer.BlendMode);
            WritePixels(writer,layer.Image,stack.Basis.Width,stack.Basis.Height,size);
        }
    }

    public static ArmorPaintStackSnapshot Load(string path, string? expectedHash)
    {
        using var file = Open(path, expectedHash);
        using var zipped = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(zipped, Utf8);
        var (basis, selected, count, hasBlendModes) = ReadBasis(reader);
        int width = basis.Width, height = basis.Height, size = basis.Bgra.Length;
        var layers = new List<ArmorPaintLayerSnapshot>(count);
        var ids = new HashSet<Guid>();
        for (int i = 0; i < count; i++)
        {
            var id = new Guid(ReadExact(reader,16));
            int nameBytes = reader.ReadInt32();
            if (nameBytes is < 1 or > MaxNameBytes || id == Guid.Empty || !ids.Add(id))
                throw new InvalidDataException("The saved layer metadata is invalid.");
            string name = Utf8.GetString(ReadExact(reader,nameBytes));
            bool visible = reader.ReadBoolean();
            double opacity = reader.ReadDouble();
            var blendMode = hasBlendModes ? (ArmorPaintBlendMode)reader.ReadByte() : ArmorPaintBlendMode.Normal;
            if (string.IsNullOrWhiteSpace(name) || !double.IsFinite(opacity) || opacity is < 0 or > 1 || !Enum.IsDefined(blendMode))
                throw new InvalidDataException("The saved layer name, opacity or blend mode is invalid.");
            layers.Add(new(id,name,visible,opacity,new PixelImage(width,height,ReadExact(reader,size)),blendMode));
        }
        if (!ids.Contains(selected) || zipped.ReadByte() != -1)
            throw new InvalidDataException("The saved layer selection or data length is invalid.");
        return new(basis, layers, selected);
    }

    private static (PixelImage Basis, Guid Selected, int Count, bool HasBlendModes) ReadBasis(BinaryReader reader)
    {
        uint magic = reader.ReadUInt32();
        if (magic is not (Magic or LegacyMagic)) throw new InvalidDataException("This is not a supported Armor Painter layer file.");
        int width = reader.ReadInt32(), height = reader.ReadInt32(), count = reader.ReadInt32();
        int size = ValidateDimensions(width, height, count);
        var selected = new Guid(ReadExact(reader, 16));
        return (new PixelImage(width, height, ReadExact(reader, size)), selected, count, magic == Magic);
    }

    private static FileStream Open(string path, string? expectedHash)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length > MaxPixelBytes + 1024 * 1024)
                throw new InvalidDataException("The paint layer file is too large.");
            if (!string.IsNullOrWhiteSpace(expectedHash))
            {
                string actualHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The saved paint layers changed on disk.");
                file.Position = 0;
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static int ValidateDimensions(int width, int height, int layers)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 ||
            layers is < 1 or > ArmorPaintLayerStack.MaxLayers)
            throw new InvalidDataException("The paint layer dimensions or layer count are out of range.");
        int bytes = checked(width * height * 4);
        if ((long)bytes * (layers + 1) > MaxPixelBytes)
            throw new InvalidDataException("This surface's layers exceed the 512 MiB uncompressed paint file limit.");
        return bytes;
    }

    private static void WritePixels(BinaryWriter writer, PixelImage image, int width, int height, int size)
    {
        if (image.Width != width || image.Height != height || image.Bgra.Length != size)
            throw new InvalidDataException("Layer dimensions must match the base texture.");
        writer.Write(image.Bgra);
    }

    private static byte[] ReadExact(BinaryReader reader, int length)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(length);
        reader.BaseStream.ReadExactly(buffer);
        return buffer;
    }
}
