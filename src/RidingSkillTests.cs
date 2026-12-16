using System.Text.Json;
using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;
using NativeSkillId = DatReaderWriter.Enums.SkillId;

namespace ACAssetTool;

/// <summary>Real skill-table and editable-workspace checks, without publishing DAT copies.</summary>
public static class RidingSkillTests
{
    public static IReadOnlyList<string> Run(string source, string newFolder)
    {
        if (Directory.Exists(newFolder) || File.Exists(newFolder)) throw new IOException("Choose a new Riding test folder.");
        Directory.CreateDirectory(newFolder);
        var checks = new List<string>();
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("Riding skill test failed: " + label);
            checks.Add(label);
        }
        void Reject(Action action, string label)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, label);
        }

        var sourceHashes = Engine.DatNames.ToDictionary(name => name, name => Engine.Hash(Path.Combine(source, name)));
        using var engine = new Engine(source);
        if (!engine.Dats.Portal.TryGetFileBytes(RidingSkills.TableId, out var sourceBytes)) throw new InvalidDataException("The original skill table is missing.");
        var original = Read(sourceBytes);
        var sourceRows = original.Skills.ToDictionary(pair => pair.Key, pair => PackRow(pair.Value));
        Check(original.Skills.Count == 38 && original.Skills.Keys.Max(id => (uint)id) == 54 && !original.Skills.ContainsKey((NativeSkillId)55), "The actual retail source has 38 skills through Summoning54, leaving new ID55 unused");
        Check(Engine.Pack(original).SequenceEqual(sourceBytes), "The original fixed skill-table record round-trips without losing source data");

        var defaults = new RidingSkillEdit();
        byte[] prepared = RidingSkills.PrepareOverride(engine, defaults) ?? throw new InvalidDataException("No Riding override was prepared.");
        var added = Read(prepared);
        var riding = added.Skills[(NativeSkillId)55];
        Check(added.Id == 0x0E000004 && added.Skills.Count == 39 && added.Skills.Keys.Count(id => (uint)id == 55) == 1, "The new skill is inserted once into the fixed 0E000004 table, retaining its required DAT ID");
        Check(added.Skills[(NativeSkillId)24].Name.ToString() == "Run" && sourceRows.All(pair => added.Skills.TryGetValue(pair.Key, out var row) && PackRow(row).SequenceEqual(pair.Value)), "All 38 pre-existing SkillBase records, including Run, retain identical serialized bytes");
        Check(riding.Name.ToString() == "Riding" && riding.TrainedCost == 4 && riding.SpecializedCost == 8 && riding.SpecializedCost - riding.TrainedCost == 4, "Default Riding training costs4 and specialization costs8 total, requiring4 additional credits");
        Check(riding.Formula.AdditiveBonus == 0 && riding.Formula.Attribute1Multiplier == 1 && riding.Formula.Attribute2Multiplier == 1 && riding.Formula.Divisor == 3 && (uint)riding.Formula.Attribute1 == 1 && (uint)riding.Formula.Attribute2 == 4, "The actual DAT formula is (Strength + Coordination) / 3 with both attribute multipliers enabled");
        Check(riding.IconId.DataId == 0x06000173 && (uint)riding.Category == 2 && riding.ChargenUse && riding.MinLevel == 1, "Riding has the retail Run icon, Other category, chargen visibility and usable-untrained baseline");
        var run = original.Skills[(NativeSkillId)24];
        Check(riding.UpperBound == run.UpperBound && riding.LowerBound == run.LowerBound && riding.LearnMod == run.LearnMod, "Riding retains the normal source Run learning bounds and modifier");
        RidingSkills.ValidateDefinition(engine, prepared, defaults);
        Check(Read(Engine.Pack(added)).Skills[(NativeSkillId)55].Name.ToString() == "Riding", "The edited skill table reparses and validates its complete Riding definition");

        string projectFolder = Path.Combine(newFolder, "project");
        var project = RidingSkills.CreateProject(source, projectFolder, defaults);
        var record = project.Records.Single(row => JsonFiles.Id(row.Id) == RidingSkills.TableId);
        string manifest = Path.Combine(projectFolder, "project.json");
        string document = Engine.SafePath(projectFolder, record.RecordJson ?? throw new InvalidDataException("No structured skill-table document was exported."));
        string binary = Engine.SafePath(projectFolder, record.Binary);
        string binaryHash = Engine.Hash(binary);
        Check(project.RecordWorkspace && project.Database == "client_portal.dat" && project.RootId == "0x0E000004" && record.Kind == nameof(SkillTable), "Creating a Riding project produces an actual structured portal skill-table workspace at the fixed ID");
        Check(binaryHash == record.BinaryHash && File.ReadAllBytes(binary).SequenceEqual(sourceBytes), "The workspace preserves the original skill-table binary and its SHA identity");
        var settings = RidingSkills.GetSettings(projectFolder);
        Check(settings.Enabled && settings.Divisor == 3 && settings.TrainedCost == 4 && settings.SpecializedCost == 8, "Saved project settings retain the documented Riding defaults");

        var current = JsonNode.Parse(File.ReadAllText(document))!;
        const string unrelatedDescription = "Read-only Riding regression fixture: preserve this independent Run description edit.";
        Fields(Entry(current, 24))["Description"]!["$fields"]!["Value"] = unrelatedDescription;
        File.WriteAllText(document, current.ToJsonString(JsonFiles.Options));
        var custom = new RidingSkillEdit { Divisor = 5, TrainedCost = 6, SpecializedCost = 10 };
        RidingSkills.Enable(source, projectFolder, custom);
        var editedNode = JsonNode.Parse(File.ReadAllText(document))!;
        Check(Fields(Entry(editedNode, 24))["Description"]!["$fields"]!["Value"]!.GetValue<string>() == unrelatedDescription, "Saving Riding preserves a prior independent structured edit to the Run skill description");
        var edited = ReadDocument(document);
        Check(edited.Skills[(NativeSkillId)55].Formula.Divisor == 5 && edited.Skills[(NativeSkillId)55].TrainedCost == 6 && edited.Skills[(NativeSkillId)55].SpecializedCost == 10 && edited.Skills.Count == 39, "Updating Riding changes its real formula/cost fields without duplicating skill55");
        Check(sourceRows.Where(pair => (uint)pair.Key != 24).All(pair => PackRow(edited.Skills[pair.Key]).SequenceEqual(pair.Value)), "All other 37 original skills remain byte-identical after the combined structured edits");
        settings = RidingSkills.GetSettings(projectFolder);
        Check(settings.Enabled && settings.Divisor == 5 && settings.TrainedCost == 6 && settings.SpecializedCost == 10, "Project metadata and the updated native Riding row stay synchronized");
        RidingSkills.ValidateDefinition(engine, Engine.Pack(edited), custom);
        RidingSkills.WriteDefinition(newFolder, custom);
        using (var sidecar = JsonDocument.Parse(File.ReadAllText(Path.Combine(newFolder, "riding-skill.json"))))
            Check(sidecar.RootElement.GetProperty("SkillId").GetUInt32() == 55 && sidecar.RootElement.GetProperty("MasterRecord").GetString() == "0x0E000004" && sidecar.RootElement.GetProperty("SpecializedTotalCost").GetInt32() == 10 && sidecar.RootElement.GetProperty("AdditionalSpecializationCost").GetInt32() == 4, "The readable definition sidecar identifies the fixed skill/table IDs and total versus additional specialization credits");

        string savedManifest = File.ReadAllText(manifest), savedDocument = File.ReadAllText(document);
        var invalid = new (string Name, RidingSkillEdit Edit)[]
        {
            ("zero divisor", new() { Divisor = 0 }),
            ("excessive divisor", new() { Divisor = 101 }),
            ("negative training credits", new() { TrainedCost = -1 }),
            ("excessive training credits", new() { TrainedCost = 101, SpecializedCost = 101 }),
            ("specialization below training", new() { TrainedCost = 8, SpecializedCost = 4 }),
            ("excessive specialization credits", new() { SpecializedCost = 101 }),
            ("disabled add/update request", new() { Enabled = false })
        };
        foreach (var sample in invalid)
        {
            string manifestBefore = Engine.Hash(manifest), documentBefore = Engine.Hash(document);
            Reject(() => RidingSkills.Enable(source, projectFolder, sample.Edit), "Rejects " + sample.Name);
            Check(Engine.Hash(manifest) == manifestBefore && Engine.Hash(document) == documentBefore && Engine.Hash(binary) == binaryHash, "Rejecting " + sample.Name + " leaves manifest, structured document and preserved binary unchanged");
        }
        string invalidDestination = Path.Combine(newFolder, "invalid-new-project");
        Reject(() => RidingSkills.CreateProject(source, invalidDestination, new() { Divisor = 0 }), "A new project rejects invalid settings before creation");
        Check(!Directory.Exists(invalidDestination) && !File.Exists(invalidDestination), "Invalid new-project settings publish no project folder");

        void BadDocument(Action<JsonNode> change, string label)
        {
            var altered = JsonNode.Parse(savedDocument)!; change(altered);
            File.WriteAllText(document, altered.ToJsonString(JsonFiles.Options));
            string before = Engine.Hash(document), beforeManifest = Engine.Hash(manifest);
            try
            {
                Reject(() => RidingSkills.Enable(source, projectFolder, custom), label);
                Check(Engine.Hash(document) == before && Engine.Hash(manifest) == beforeManifest && Engine.Hash(binary) == binaryHash, label + " without rewriting any project representation");
            }
            finally { File.WriteAllText(manifest, savedManifest); File.WriteAllText(document, savedDocument); }
        }
        BadDocument(node => Fields(Entry(node, 55))["Name"]!["$fields"]!["Value"] = "Another shard skill", "A conflicting non-Riding skill55 is refused");
        BadDocument(node => Rows(node).Add(Entry(node, 55).DeepClone()), "Duplicate structured skill55 entries are refused");
        var desynchronized = JsonNode.Parse(savedDocument)!;
        Fields(Entry(desynchronized, 55))["Formula"]!["$fields"]!["Divisor"] = 7;
        var changed = RecordCodec.Read(engine.Dats.Portal, RidingSkills.TableId);
        RecordCodec.Apply(changed, desynchronized.ToJsonString(JsonFiles.Options));
        Reject(() => RidingSkills.ValidateDefinition(engine, Engine.Pack(changed), custom), "Build validation refuses a Riding row changed after its project settings were saved");
        Check(Engine.Hash(binary) == binaryHash && engine.Dats.Portal.TryGetFileBytes(RidingSkills.TableId, out var finalSource) && finalSource.SequenceEqual(sourceBytes), "Every guide operation keeps the original source skill table and preserved workspace binary intact");
        Check(Engine.DatNames.All(name => Engine.Hash(Path.Combine(source, name)) == sourceHashes[name]), "All four original DAT file hashes remain unchanged");
        JsonFiles.Write(Path.Combine(newFolder, "riding-skill-test-results.json"), new { Passed = true, DatBuilds = 0, Checks = checks });
        return checks;

        SkillTable Read(byte[] bytes)
        {
            var table = new SkillTable();
            if (!table.Unpack(new DatBinReader(bytes, engine.Dats.Portal))) throw new InvalidDataException("Skill-table readback failed.");
            return table;
        }
        SkillTable ReadDocument(string path)
        {
            var model = RecordCodec.Read(engine.Dats.Portal, RidingSkills.TableId);
            RecordCodec.Apply(model, File.ReadAllText(path));
            return Read(Engine.Pack(model));
        }
    }

    private static JsonArray Rows(JsonNode table) => table["$fields"]!["Skills"]!["$entries"]!.AsArray();
    private static JsonNode Entry(JsonNode table, uint id) => Rows(table).Single(row => row?["Key"]?.GetValue<uint>() == id)!;
    private static JsonNode Fields(JsonNode entry) => entry["Value"]!["$fields"]!;
    private static byte[] PackRow(SkillBase row)
    {
        var buffer = new byte[32768]; var writer = new DatBinWriter(buffer);
        if (!row.Pack(writer)) throw new InvalidDataException("A skill row failed to serialize.");
        return buffer[..writer.Offset];
    }
}
