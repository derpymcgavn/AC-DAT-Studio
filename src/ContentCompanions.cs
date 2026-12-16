using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ACAssetTool;

public sealed record PreparedContentCompanion(string OutputPath, byte[] Bytes, string SourceSha256);

/// <summary>Remaps declared data fields in server support files; never executes them.</summary>
public static class ContentCompanions
{
    private static readonly Regex DatToken = new(@"\{\{DAT(HEX|DEC):(0x[0-9A-Fa-f]{8})\}\}", RegexOptions.CultureInvariant);
    private static readonly Regex HashToken = new(@"\{\{SHA256:([^{}]+)\}\}", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Extensions = new([".json", ".txt", ".md", ".cs", ".csproj"], StringComparer.OrdinalIgnoreCase);

    public static List<PreparedContentCompanion> Prepare(ContentPackage package, string packageRoot,
        IReadOnlyDictionary<uint,uint> map, Action<uint> requireExternal)
    {
        var pending = new Dictionary<string, (ContentCompanionFile Spec, string Text, string Hash)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in package.CompanionFiles)
        {
            if (file.Format is not ("json" or "text") || !Extensions.Contains(Path.GetExtension(file.OutputPath)))
                throw new InvalidDataException("Server support files must be declared JSON or reviewable text/source files.");
            // Validate destination without creating it; SafePath rejects traversal and aliases.
            _ = Engine.SafePath(packageRoot, file.OutputPath);
            string path = Engine.SafePath(packageRoot, file.File);
            if (!File.Exists(path) || new FileInfo(path).Length > 32 * 1024 * 1024 || Engine.Hash(path) != file.Sha256.ToUpperInvariant())
                throw new InvalidDataException($"Server support fingerprint differs: {file.File}.");
            string output = file.OutputPath.Replace('\\', '/');
            byte[] inputBytes = File.ReadAllBytes(path);
            if (Convert.ToHexString(SHA256.HashData(inputBytes)) != file.Sha256.ToUpperInvariant()) throw new InvalidDataException("Server support file changed while reading.");
            string text = Encoding.UTF8.GetString(inputBytes).TrimStart('\uFEFF');
            if (file.Format == "json")
            {
                var json = JsonNode.Parse(text) ?? throw new InvalidDataException("Empty server support JSON.");
                foreach (string pointer in file.RemapPaths)
                {
                    var (parent, key) = Parent(json, pointer); var value = Child(parent, key);
                    uint id = ReadId(value); uint target = Remap(id);
                    JsonNode replacement = value is JsonValue j && j.TryGetValue<string>(out _) ? JsonValue.Create(JsonFiles.Hex(target))! : JsonValue.Create(target)!;
                    if (parent is JsonObject obj) obj[key] = replacement;
                    else ((JsonArray)parent)[Index(key, ((JsonArray)parent).Count)] = replacement;
                }
                text = json.ToJsonString(JsonFiles.Options);
            }
            else
            {
                if (file.RemapPaths.Count != 0) throw new InvalidDataException("Text support files use explicit DAT placeholders, not JSON paths.");
                text = DatToken.Replace(text, match =>
                {
                    uint target = Remap(JsonFiles.Id(match.Groups[2].Value));
                    return match.Groups[1].Value == "HEX" ? JsonFiles.Hex(target) : target.ToString(CultureInfo.InvariantCulture);
                });
            }
            if (!pending.TryAdd(output, (file, text, file.Sha256))) throw new InvalidDataException("Duplicate server support output path.");
        }
        var finished = new Dictionary<string, PreparedContentCompanion>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string output in pending.Keys.Order(StringComparer.Ordinal)) Resolve(output);
        return finished.Values.OrderBy(f => f.OutputPath, StringComparer.Ordinal).ToList();

        uint Remap(uint id)
        {
            if (id == 0) return 0;
            if (map.TryGetValue(id, out uint value)) return value;
            requireExternal(id); return id;
        }
        PreparedContentCompanion Resolve(string output)
        {
            if (finished.TryGetValue(output, out var known)) return known;
            if (!pending.TryGetValue(output, out var item) || !visiting.Add(output)) throw new InvalidDataException("Missing or cyclic support-file hash reference.");
            string text = HashToken.Replace(item.Text, match =>
            {
                string key = match.Groups[1].Value.Replace('\\', '/');
                return Convert.ToHexString(SHA256.HashData(Resolve(key).Bytes));
            });
            if (text.Contains("{{DAT", StringComparison.Ordinal) || text.Contains("{{SHA256:", StringComparison.Ordinal))
                throw new InvalidDataException("Unresolved server support placeholder.");
            var result = new PreparedContentCompanion(output, new UTF8Encoding(false).GetBytes(text), item.Hash);
            visiting.Remove(output); finished.Add(output, result); return result;
        }
    }

    public static IEnumerable<uint> ReferenceIds(ContentCompanionFile file, string path)
    {
        string text = File.ReadAllText(path);
        if (file.Format == "json")
        {
            var json = JsonNode.Parse(text) ?? throw new InvalidDataException("Empty support JSON.");
            foreach (string pointer in file.RemapPaths) { var (parent, key) = Parent(json, pointer); uint id = ReadId(Child(parent, key)); if (id != 0) yield return id; }
        }
        else foreach (Match match in DatToken.Matches(text)) yield return JsonFiles.Id(match.Groups[2].Value);
    }
    private static uint ReadId(JsonNode value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? JsonFiles.Id(text!) : value.GetValue<uint>();
    private static (JsonNode Parent, string Key) Parent(JsonNode root, string pointer)
    {
        if (!pointer.StartsWith('/') || pointer.Length < 2) throw new InvalidDataException("Support remap paths must be literal JSON pointers.");
        var tokens = pointer[1..].Split('/').Select(s => s.Replace("~1", "/").Replace("~0", "~")).ToArray();
        JsonNode node = root;
        foreach (string token in tokens[..^1]) node = Child(node, token);
        return (node, tokens[^1]);
    }
    private static JsonNode Child(JsonNode node, string key) => node switch
    {
        JsonObject obj when obj.TryGetPropertyValue(key, out var value) && value != null => value,
        JsonArray array => array[Index(key, array.Count)] ?? throw new InvalidDataException("Null support remap value."),
        _ => throw new InvalidDataException($"Missing server support JSON field: {key}.")
    };
    private static int Index(string key, int count) => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < count ? index : throw new InvalidDataException("Invalid support JSON array index.");
}
