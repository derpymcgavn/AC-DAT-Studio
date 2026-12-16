using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ACAssetTool;

public static class JsonFiles
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static T Read<T>(string path) {using var stream=File.OpenRead(path);return JsonSerializer.Deserialize<T>(stream,Options)??throw new InvalidDataException($"Empty JSON: {path}");}
    public static void Write<T>(string path, T value) {using var stream=File.Create(path);JsonSerializer.Serialize(stream,value,Options);}
    public static uint Id(string value) => uint.Parse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    public static string Hex(uint value) => $"0x{value:X8}";
}

public sealed class AssetProject
{
    public int Version { get; set; } = 1;
    public string RootId { get; set; } = "";
    public List<string> RootIds { get; set; } = [];
    public string Database { get; set; } = "client_portal.dat";
    public bool RecordWorkspace { get; set; }
    public RidingSkillEdit? RidingSkill { get; set; }
    public string? GuidedUndoFile { get; set; }
    public Dictionary<string, string> SourceHashes { get; set; } = [];
    public List<AssetRecord> Records { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed partial class AssetRecord
{
    public string Id { get; set; } = "";
    public string? SourceId { get; set; }
    public string Kind { get; set; } = "";
    public string Binary { get; set; } = "";
    public string BinaryHash { get; set; } = "";
    public string? RecordJson { get; set; }
    public string? RecordJsonHash { get; set; }
    public bool AllowBinaryEdit { get; set; }
    public string? Mesh { get; set; }
    public string? MeshHash { get; set; }
    public string? Texture { get; set; }
    public string? TextureHash { get; set; }
    public List<TextureAlias> TextureAliases { get; set; } = [];
    public SetupEdit? Setup { get; set; }
    public List<ClothingBaseEdit>? Clothing { get; set; }
    public MaterialEdit? Material { get; set; }
}

public sealed class TextureAlias
{
    public string File { get; set; } = "";
    public string Hash { get; set; } = "";
    public string PaletteId { get; set; } = "0x00000000";
}

public sealed class SetupEdit
{
    public List<string> Parts { get; set; } = [];
    public List<float[]> DefaultScales { get; set; } = [];
    public float Height { get; set; }
    public float Radius { get; set; }
    public float StepUpHeight { get; set; }
    public float StepDownHeight { get; set; }
}
public sealed class ClothingBaseEdit
{
    public string SetupId { get; set; } = "";
    public List<ClothingPartEdit> Parts { get; set; } = [];
}
public sealed class ClothingPartEdit
{
    public uint Index { get; set; }
    public string ModelId { get; set; } = "";
    public List<TextureSwapEdit> TextureSwaps { get; set; } = [];
}
public sealed class TextureSwapEdit
{
    public string OldTexture { get; set; } = "";
    public string NewTexture { get; set; } = "";
}
public sealed class MaterialEdit
{
    public string TextureId { get; set; } = "";
    public string PaletteId { get; set; } = "";
    public float Translucency { get; set; }
    public float Luminosity { get; set; }
    public float Diffuse { get; set; }
}
