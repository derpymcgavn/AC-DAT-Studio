using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class RecordSafetyTests
{
    public static IReadOnlyList<string> Run(Engine engine, string folder)
    {
        Directory.CreateDirectory(folder);
        var results = new List<string>();

        // Legitimate retail records are baselines for the semantic validators.
        var image = engine.Dats.Portal.GetAllIdsOfType<RenderSurface>()
            .Select(id => engine.Dats.Get<RenderSurface>(id))
            .First(r => r is { Width: > 0, Height: > 0, Format: PixelFormat.PFID_A8R8G8B8 } &&
                r.SourceData.Length == (long)r.Width * r.Height * 4)!;
        var imageBefore = Engine.Pack(image);
        DatValidation.Validate(image, image);
        Pass("Semantic validator accepts a real, unchanged true-color texture");

        var wrongDimensions = Clone<RenderSurface>(image);
        wrongDimensions.Width++;
        ExpectInvalid(() => DatValidation.Validate(wrongDimensions, image),
            "Texture dimension edits with an incompatible payload are rejected");
        var shortPixels = Clone<RenderSurface>(image);
        shortPixels.SourceData = shortPixels.SourceData[..^1];
        ExpectInvalid(() => DatValidation.Validate(shortPixels, image),
            "Truncated true-color pixel data is rejected");

        var mesh = engine.Dats.Portal.GetAllIdsOfType<GfxObj>()
            .Select(id => engine.Dats.Get<GfxObj>(id))
            .First(m => m is { VertexArray.Vertices.Count: > 0 } &&
                m.Polygons.Values.Any(p => p.VertexIds.Count >= 3))!;
        var meshBefore = Engine.Pack(mesh);
        DatValidation.Validate(mesh, mesh);
        Pass("Semantic validator accepts a real, unchanged mesh");
        var missingVertex = Clone<GfxObj>(mesh);
        ushort absent = Enumerable.Range(0, 65536).Select(i => (ushort)i)
            .First(id => !missingVertex.VertexArray.Vertices.ContainsKey(id));
        missingVertex.Polygons.Values.First(p => p.VertexIds.Count >= 3).VertexIds[0] = unchecked((short)absent);
        ExpectInvalid(() => DatValidation.Validate(missingVertex, mesh),
            "Polygon references to missing vertices are rejected");

        // IDs must be immutable inside a structured record document.
        var identityJson = JsonNode.Parse(RecordCodec.Export(image))!.AsObject();
        identityJson["$fields"]!["Id"] = JsonFiles.Hex(image.Id + 1);
        ExpectInvalid(() => RecordCodec.Apply(Clone<RenderSurface>(image), identityJson.ToJsonString()),
            "A structured document cannot overwrite its DAT record ID");

        // In this library, duplicate QualifiedDataId keys can recurse in Equals.
        // The codec must recognize aliases of the same numeric ID before Add.
        uint clothingId = engine.Dats.Portal.GetAllIdsOfType<ClothingTable>()
            .First(id => engine.Dats.Get<ClothingTable>(id)!.ClothingBaseEffects.Count > 0);
        var clothing = RecordCodec.Read(engine.Dats.Portal, clothingId);
        var duplicateJson = JsonNode.Parse(RecordCodec.Export(clothing))!;
        var entries = duplicateJson["$fields"]!["ClothingBaseEffects"]!["$entries"]!.AsArray();
        var duplicate = entries[0]!.DeepClone();
        duplicate["Key"] = duplicate["Key"]!.GetValue<string>().ToUpperInvariant();
        entries.Add(duplicate);
        ExpectInvalid(() => RecordCodec.Apply(clothing, duplicateJson.ToJsonString()),
            "Duplicate qualified dictionary keys with different hex casing are rejected");

        // An exported file's preserved binary is provenance for its specific ID.
        // Pointing that file at another existing palette must fail before staging.
        var paletteIds = engine.Dats.Portal.GetAllIdsOfType<Palette>().Take(2).ToArray();
        if (paletteIds.Length != 2) throw new InvalidDataException("Safety test requires two retail palette records.");
        var workspaceFolder = Path.Combine(folder, "workspace-id-binding");
        var workspace = RecordWorkspace.Export(engine, [paletteIds[0]], workspaceFolder,
            "client_portal.dat", _ => { });
        var record = workspace.Records.Single();
        if (record.RecordJson == null) throw new InvalidDataException("Palette record was not eligible for structured workspace editing.");
        var editedPalette = RecordCodec.Read(engine.Dats.Portal, paletteIds[0]);
        ((Palette)editedPalette).Colors[0].Red ^= 1;
        File.WriteAllText(Engine.SafePath(workspaceFolder, record.RecordJson), RecordCodec.Export(editedPalette));
        record.Id = JsonFiles.Hex(paletteIds[1]);
        var output = Path.Combine(folder, "mismatched-id-must-not-build");
        var messages = new List<string>();
        bool identityRejected = false;
        try
        {
            RecordWorkspace.Build(engine, workspace, workspaceFolder, output, true, messages.Add);
        }
        catch (InvalidDataException ex)
        {
            var message = ex.Message.ToLowerInvariant();
            identityRejected = message.Contains("source record") || message.Contains("source identity") || message.Contains("baseline") ||
                message.Contains("original record") || message.Contains("provenance") ||
                message.Contains("binding") || message.Contains("fingerprint");
        }
        Assert(identityRejected, "Record workspace rejects manifest ID/binary provenance mismatch");
        Assert(!Directory.Exists(output) && !messages.Any(m => m.StartsWith("Copying", StringComparison.OrdinalIgnoreCase)),
            "Manifest ID mismatch is rejected before copying DAT files");

        Assert(imageBefore.SequenceEqual(Engine.Pack(image)) && meshBefore.SequenceEqual(Engine.Pack(mesh)),
            "Semantic validation and failed edits leave source record objects unchanged");
        return results;

        void Pass(string message) => results.Add(message);
        void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException("Record safety test failed: " + message);
            Pass(message);
        }
        void ExpectInvalid(Action action, string message)
        {
            bool rejected = false;
            try { action(); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected, message);
        }
    }

    private static T Clone<T>(DBObj value) where T : DBObj, new()
    {
        var clone = new T();
        clone.Unpack(new DatBinReader(Engine.Pack(value)));
        clone.Id = value.Id;
        return clone;
    }
}
