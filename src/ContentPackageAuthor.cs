using System.Security.Cryptography;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

/// <summary>Exports only the selected asset graph's changes relative to a clean baseline.</summary>
public static class ContentPackageAuthor
{
    public static string Export(string baselineFolder, string editedFolder, IEnumerable<uint> rootIds,
        string outputFolder, string id, string name, string category = "Custom", string? previewImage = null,
        string? serverTemplate = null, bool replaceRoots = false, Action<string>? log = null)
    {
        log ??= _ => { };
        if (id.Length > 64 || !System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9]+(?:-[a-z0-9]+)*$"))
            throw new InvalidDataException("Use a short lowercase content ID, such as runebound-shield.");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Give the content a display name.");
        var roots = rootIds.Distinct().Order().ToArray();
        if (roots.Length == 0) throw new InvalidDataException("Choose at least one root DAT record.");
        outputFolder = Path.GetFullPath(outputFolder);
        baselineFolder = Path.GetFullPath(baselineFolder); editedFolder = Path.GetFullPath(editedFolder);
        if (Directory.Exists(outputFolder) || File.Exists(outputFolder)) throw new IOException("Choose a new empty output folder.");
        foreach (var source in new[] { baselineFolder, editedFolder })
            if (Within(outputFolder, source) || Within(source, outputFolder))
                throw new IOException("Keep the package output separate from both DAT folders.");
        Engine.RejectReparseAncestors(outputFolder);
        if (previewImage != null && (!File.Exists(previewImage) || !new[] { ".png", ".jpg", ".jpeg" }.Contains(Path.GetExtension(previewImage).ToLowerInvariant())))
            throw new InvalidDataException("Choose an existing PNG or JPEG preview.");
        if (serverTemplate != null && !File.Exists(serverTemplate)) throw new FileNotFoundException("Server template not found.", serverTemplate);

        using var baseline = new Engine(baselineFolder);
        using var edited = new Engine(editedFolder);
        var package = new ContentPackage { Id = id, Roots = roots.Select(JsonFiles.Hex).ToList(),
            Notes = replaceRoots ? "Selected roots replace the exact baseline records; linked changed assets receive new IDs."
                : "New item: the selected graph receives unused IDs. A shard must share this same mapped pack and its matching ACE bindings." };
        var pending = new Queue<uint>(roots); var visited = new HashSet<uint>();
        if (serverTemplate != null)
        {
            var definition = File.ReadAllText(serverTemplate);
            _ = ContentServerData.RenderInsertOnlySql(definition);
            using var template = System.Text.Json.JsonDocument.Parse(definition);
            foreach (var property in template.RootElement.GetProperty("DID").EnumerateObject())
            {
                uint dependency = property.Value.GetUInt32();
                if (ContentServerData.IsDatReference(uint.Parse(property.Name), dependency)) pending.Enqueue(dependency);
            }
        }
        var payloads = new List<(ContentPackageRecord Record, byte[] Bytes)>();
        while (pending.TryDequeue(out var recordId))
        {
            if (recordId == 0 || !visited.Add(recordId)) continue;
            var variants = new List<(string Database, byte[] Bytes, byte[]? Baseline)>();
            foreach (var database in new[] { "client_portal.dat", "client_highres.dat" })
                if (edited.Database(database).TryGetFileBytes(recordId, out var bytes))
                {
                    byte[]? original = baseline.Database(database).TryGetFileBytes(recordId, out var old) ? old : null;
                    variants.Add((database, bytes, original));
                }
            if (variants.Count == 0) throw new InvalidDataException($"Referenced asset {recordId:X8} is missing from the edited DATs.");
            bool include = roots.Contains(recordId) || variants.Any(v => v.Baseline == null || !v.Bytes.SequenceEqual(v.Baseline));
            if (!include)
            {
                foreach (var variant in variants) package.ExternalReferences.Add(new ContentExternalReference
                { Id = JsonFiles.Hex(recordId), Database = variant.Database, Sha256 = Hash(variant.Bytes) });
                continue;
            }
            if (variants.Count > 1 && (recordId >> 24) is not (6 or 7))
                throw new NotSupportedException($"Only image records can have matching portal/highres variants: {recordId:X8}.");
            foreach(var value in variants)
            {
                var obj = ContentPatcher.Parse(recordId, value.Bytes);
                if (!Engine.Pack(obj).SequenceEqual(value.Bytes))
                    throw new InvalidDataException($"The parser cannot preserve all bytes of {recordId:X8}; no package was published.");
                bool replace = replaceRoots && roots.Contains(recordId);
                if (replace && value.Baseline == null) throw new InvalidDataException($"Replacement root {recordId:X8} does not exist in baseline {value.Database}.");
                var record = new ContentPackageRecord { Id = JsonFiles.Hex(recordId), Database = value.Database,
                    File = $"records/{value.Database}/{recordId:X8}.bin", Sha256 = Hash(value.Bytes), Mode = replace ? "replace" : "add",
                    ExpectedOriginalSha256 = replace ? Hash(value.Baseline!) : null };
                package.Records.Add(record); payloads.Add((record, value.Bytes));
                foreach (var dependency in ContentPatcher.EnumerateReferences(obj).Distinct().Order()) pending.Enqueue(dependency);
                log($"Packaged {obj.GetType().Name} {recordId:X8} ({value.Database})");
            }
        }
        package.Records = package.Records.OrderBy(r => r.Database).ThenBy(r => r.Id).ToList();
        package.ExternalReferences = package.ExternalReferences.OrderBy(r => r.Database).ThenBy(r => r.Id).ToList();
        string parent = Path.GetDirectoryName(outputFolder)!; Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".content-author-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            string packageFolder = Path.Combine(staging, "packages", id); Directory.CreateDirectory(Path.Combine(packageFolder, "records"));
            foreach (var payload in payloads)
            {
                string file=Engine.SafePath(packageFolder,payload.Record.File);Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllBytes(file,payload.Bytes);
            }
            if (serverTemplate != null)
            {
                package.ServerTemplate = "server-template.json";
                File.Copy(serverTemplate, Path.Combine(packageFolder, package.ServerTemplate));
                package.ServerTemplateSha256 = Engine.Hash(Path.Combine(packageFolder, package.ServerTemplate));
            }
            string previewPath = "";
            if (previewImage != null)
            {
                Directory.CreateDirectory(Path.Combine(staging, "previews"));
                previewPath = "previews/" + id + Path.GetExtension(previewImage).ToLowerInvariant();
                File.Copy(previewImage, Engine.SafePath(staging, previewPath));
            }
            JsonFiles.Write(Path.Combine(packageFolder, "package.json"), package);
            JsonFiles.Write(Path.Combine(staging, "catalog.json"), new ContentCatalog { Title = name,
                Items = [new ContentCatalogItem { Id = id, Name = name, Category = category,
                    Description = package.Notes, PreviewImage = previewPath, Package = $"packages/{id}/package.json",
                    Tags = replaceRoots ? ["Appearance replacement"] : ["New item", "Automatic IDs"] }] });
            JsonFiles.Write(Path.Combine(staging, "author-report.json"), new { Passed = true, Id = id, Roots = package.Roots,
                IncludedRecords = package.Records.Count, NativeDependencies = package.ExternalReferences.Count,
                IncludedPayloadBytes = payloads.Sum(p => (long)p.Bytes.Length), NoDatFilesCopied = true,
                Validation = "Binary round trips verified. Scan the generated catalog against the intended base DATs before distribution." });
            Directory.Move(staging, outputFolder);
            return Path.Combine(outputFolder, "catalog.json");
        }
        catch
        {
            File.WriteAllText(Path.Combine(staging, "INCOMPLETE.txt"), "Package export failed. This folder is not a usable content catalog.");
            throw;
        }
    }

    public static int RunCommand(string[] args)
    {
        if (args.Length < 7) throw new ArgumentException("content-package <baselineDATs> <editedDATs> <rootIDs,comma-separated> <newFolder> <id> <displayName> [--category value] [--preview image.png] [--server-template definition.json] [--replace-roots]");
        string category = "Custom"; string? preview = null, template = null; bool replace = false;
        for (int i = 7; i < args.Length; i++)
        {
            if (args[i] == "--replace-roots") { replace = true; continue; }
            if (i + 1 >= args.Length) throw new ArgumentException("Missing content-package option value.");
            switch (args[i++])
            {
                case "--category": category = args[i]; break;
                case "--preview": preview = args[i]; break;
                case "--server-template": template = args[i]; break;
                default: throw new ArgumentException("Unknown content-package option.");
            }
        }
        Console.WriteLine(Export(args[1], args[2], args[3].Split(',').Select(JsonFiles.Id), args[4], args[5], args[6], category, preview, template, replace, Console.WriteLine));
        return 0;
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool Within(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
