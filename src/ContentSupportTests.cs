using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ContentSupportTests
{
    public static IReadOnlyList<string> Run(string dats, string folder)
    {
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("Choose a new support-test folder.");
        Directory.CreateDirectory(folder);
        var checks = new List<string>();
        var sourceHashes = Engine.DatNames.ToDictionary(n => n, n => Engine.Hash(Path.Combine(dats, n)));
        using var engine = new Engine(dats);

        var body = (Setup)engine.Read(0x02000001);
        byte[] originalBody = Engine.Pack(body);
        var patch = (Setup)ContentPatcher.Parse(body.Id, originalBody);
        uint socketKey = 16384;
        while (body.HoldingLocations.ContainsKey((ParentLocation)socketKey)) socketKey++;
        patch.HoldingLocations[(ParentLocation)socketKey] = new LocationType { PartId = 16, Frame = new Frame { Origin = Vector3.Zero, Orientation = Quaternion.Identity } };
        patch.Height += 11;
        var oldKey = body.HoldingLocations.Keys.FirstOrDefault();
        if (body.HoldingLocations.ContainsKey(oldKey)) patch.HoldingLocations[oldKey] = new LocationType { PartId = 0, Frame = new Frame { Origin = new Vector3(9, 8, 7), Orientation = Quaternion.Identity } };
        var merged = (Setup)ContentMerges.Apply(body, patch, "merge-holding-locations", [socketKey]);
        Check(merged.HoldingLocations.Count == body.HoldingLocations.Count + 1 && merged.HoldingLocations[(ParentLocation)socketKey].PartId == 16, "A body merge adds the declared head socket only");
        var expectedBody = (Setup)ContentPatcher.Parse(body.Id, originalBody);
        expectedBody.HoldingLocations[(ParentLocation)socketKey] = patch.HoldingLocations[(ParentLocation)socketKey];
        Check(Engine.Pack(expectedBody).SequenceEqual(Engine.Pack(merged)), "Every unselected body field, old holding entry, placement and scale is preserved");
        Check(Engine.Pack(body).SequenceEqual(originalBody), "Merging never mutates the input native body object");
        var repeated = ContentMerges.Apply(merged, patch, "merge-holding-locations", [socketKey]);
        Check(Engine.Pack(repeated).SequenceEqual(Engine.Pack(merged)), "An identical socket merge is idempotent");
        var conflict = (Setup)ContentPatcher.Parse(body.Id, Engine.Pack(patch));
        conflict.HoldingLocations[(ParentLocation)socketKey].PartId = 15;
        Reject(() => ContentMerges.Apply(merged, conflict, "merge-holding-locations", [socketKey]), "A different attachment at an occupied holding key is rejected");
        Reject(() => ContentMerges.Apply(body, patch, "merge-holding-locations", [socketKey, socketKey]), "Duplicate declared native merge keys are rejected");
        Reject(() => ContentMerges.Apply(body, patch, "merge-holding-locations", [socketKey + 100]), "A missing declared socket is rejected");
        Reject(() => ContentMerges.Apply(body, patch, "merge-script-table", [socketKey]), "The merge mode must match its typed DAT record");

        var script = new PhysicsScriptTable { Id = 0x34000004 };
        script.ScriptTable[(PlayScript)1] = Script(0x33000001, 1);
        script.ScriptTable[(PlayScript)2] = Script(0x33000002, .25f);
        var scriptPatch = (PhysicsScriptTable)ContentPatcher.Parse(script.Id, Engine.Pack(script));
        scriptPatch.ScriptTable[(PlayScript)1] = Script(0x33000009, .75f);
        scriptPatch.ScriptTable[(PlayScript)240] = Script(0x33000003, .5f);
        var mergedScript = (PhysicsScriptTable)ContentMerges.Apply(script, scriptPatch, "merge-script-table", [240]);
        var expectedScript = (PhysicsScriptTable)ContentPatcher.Parse(script.Id, Engine.Pack(script));
        expectedScript.ScriptTable[(PlayScript)240] = scriptPatch.ScriptTable[(PlayScript)240];
        Check(Engine.Pack(expectedScript).SequenceEqual(Engine.Pack(mergedScript)), "A script-table merge preserves every unselected native selector and effect");
        Check(mergedScript.ScriptTable[(PlayScript)1].Scripts[0].ScriptId.DataId == 0x33000001, "An unselected changed script route in the patch cannot overwrite a native route");
        scriptPatch.ScriptTable[(PlayScript)240] = Script(0x33000008, .5f);
        Reject(() => ContentMerges.Apply(mergedScript, scriptPatch, "merge-script-table", [240]), "A conflicting script at a selected occupied selector is rejected");

        const uint oldId = 0x0200F001, newId = 0x02008001, nativeId = 0x02000001;
        var map = new Dictionary<uint, uint> { [oldId] = newId };
        var externalSeen = new List<uint>();
        var support = new ContentPackage { Id = "support-fixture" };
        var json = new JsonObject
        {
            ["Bindings"] = new JsonArray(new JsonObject { ["Setup"] = oldId, ["Surface"] = "0x0200F001", ["Native"] = nativeId, ["Selector"] = oldId, ["Handle"] = oldId }),
            ["Escaped/Key"] = new JsonObject { ["A~B"] = oldId }
        };
        string jsonFile = "profile.json";
        Write(jsonFile, json.ToJsonString(JsonFiles.Options));
        support.CompanionFiles.Add(Spec(jsonFile, "runtime/profile.json", "json", ["/Bindings/0/Setup", "/Bindings/0/Surface", "/Bindings/0/Native", "/Escaped~1Key/A~0B"]));
        var prepared = ContentCompanions.Prepare(support, folder, map, externalSeen.Add);
        var changed = JsonNode.Parse(prepared.Single().Bytes)!;
        Check(changed["Bindings"]![0]!["Setup"]!.GetValue<uint>() == newId && changed["Bindings"]![0]!["Surface"]!.GetValue<string>() == "0x02008001", "Declared JSON pointers remap numeric and hexadecimal-string DAT IDs");
        Check(changed["Bindings"]![0]!["Selector"]!.GetValue<uint>() == oldId && changed["Bindings"]![0]!["Handle"]!.GetValue<uint>() == oldId, "Undeclared selector and handle fields stay literal even when their value equals an authored DAT ID");
        Check(changed["Escaped/Key"]!["A~B"]!.GetValue<uint>() == newId, "Literal JSON-pointer escapes address slash and tilde property names correctly");
        Check(externalSeen.SequenceEqual([nativeId]), "Unmapped declared DAT references require their native prerequisite");
        Reject(() => ContentCompanions.Prepare(support, folder, map, id => throw new InvalidDataException("Unpinned native prerequisite")), "A missing native prerequisite fails companion preparation");

        Write("mapped.txt", "Setup={{DATHEX:0x0200F001}};Decimal={{DATDEC:0x0200F001}};Selector=27;Handle=33554944");
        Write("pins.json", "{\"ModuleSHA256\":\"{{SHA256:runtime/mapped.txt}}\"}");
        var textSupport = new ContentPackage { Id = "text-fixture", CompanionFiles = [Spec("mapped.txt", "runtime/mapped.txt", "text"), Spec("pins.json", "runtime/pins.json", "text")] };
        var mappedFiles = ContentCompanions.Prepare(textSupport, folder, map, _ => { });
        var mappedText = mappedFiles.Single(f => f.OutputPath == "runtime/mapped.txt");
        string mappedString = Encoding.UTF8.GetString(mappedText.Bytes);
        Check(mappedString.Contains("Setup=0x02008001") && mappedString.Contains("Decimal=" + newId) && mappedString.Contains("Selector=27;Handle=33554944"), "Text substitutes explicit DAT tokens while preserving numeric selectors and handles");
        var pinJson = JsonNode.Parse(mappedFiles.Single(f => f.OutputPath == "runtime/pins.json").Bytes)!;
        Check(pinJson["ModuleSHA256"]!.GetValue<string>() == Convert.ToHexString(SHA256.HashData(mappedText.Bytes)), "A hash placeholder binds the remapped output bytes rather than the original source bytes");
        string sourceHash = Engine.Hash(Path.Combine(folder, "mapped.txt"));
        File.AppendAllText(Path.Combine(folder, "mapped.txt"), "tampered");
        Reject(() => ContentCompanions.Prepare(textSupport, folder, map, _ => { }), "Changed companion source bytes are rejected by their declared SHA256");
        Write("mapped.txt", "Setup={{DATHEX:0x0200F001}};Decimal={{DATDEC:0x0200F001}};Selector=27;Handle=33554944");
        Check(Engine.Hash(Path.Combine(folder, "mapped.txt")) == sourceHash, "Preparing companions leaves the original support file bytes untouched");
        var traversal = new ContentPackage { CompanionFiles = [new ContentCompanionFile { File = "../outside.json", Sha256 = sourceHash, OutputPath = "runtime/safe.txt", Format = "text" }] };
        Reject(() => ContentCompanions.Prepare(traversal, folder, map, _ => { }), "Companion input paths cannot escape the package root");
        traversal.CompanionFiles[0] = Spec("mapped.txt", "../outside.txt", "text");
        Reject(() => ContentCompanions.Prepare(traversal, folder, map, _ => { }), "Companion output paths cannot escape their output root");
        var badPointer = new ContentPackage { CompanionFiles = [Spec(jsonFile, "runtime/bad.json", "json", ["/Bindings/*/Setup"])] };
        Reject(() => ContentCompanions.Prepare(badPointer, folder, map, _ => { }), "Wildcard pointer paths cannot select unintended JSON fields");
        Write("cycle.txt", "{{SHA256:runtime/cycle.txt}}");
        var cycle = new ContentPackage { CompanionFiles = [Spec("cycle.txt", "runtime/cycle.txt", "text")] };
        Reject(() => ContentCompanions.Prepare(cycle, folder, map, _ => { }), "Cyclic output-hash references are rejected");

        Check(ContentServerData.IsDatReference(1, oldId) && ContentServerData.IsDatReference(22, 0x34000004) && ContentServerData.IsDatReference(9070, 0x0200F001) && ContentServerData.IsDatReference(9071, 0x1000FFFB), "Setup, script table and custom appearance/attachment properties are DAT references");
        Check(!ContentServerData.IsDatReference(27, oldId) && !ContentServerData.IsDatReference(30, oldId) && !ContentServerData.IsDatReference(36, oldId) && !ContentServerData.IsDatReference(46, oldId) && !ContentServerData.IsDatReference(19, oldId) && !ContentServerData.IsDatReference(1, 0), "Animation commands27, PlayScript selectors30, mutation-filter handles36/46, unknown properties and null values are not mistaken for relocatable asset IDs");
        const string nativeDefinition = """
        {"Wcid":12345,"ClassName":"native-appearance-fixture","WeenieType":1,"DID":{"1":33615873,"27":27,"30":240},"Int":{"3":0,"44":75},"Float":{"12":0.5,"29":1.2},"Bool":{"22":1},"String":{"1":"Native item"},"SpellBook":[{"Spell":1,"Probability":2}]}
        """;
        var nativeAfter = JsonNode.Parse(nativeDefinition)!;
        nativeAfter["DID"]!["1"] = newId; nativeAfter["Int"]!["3"] = 420; nativeAfter["Float"]!["12"] = .8;
        string appearanceSql = ContentAppearanceSql.Render(nativeDefinition, nativeAfter.ToJsonString());
        Check(appearanceSql.Contains("ac_appearance_guard") && appearanceSql.Contains("UPDATE `weenie_properties_d_i_d`") && appearanceSql.Contains("UPDATE `weenie_properties_int`") && appearanceSql.Contains("UPDATE `weenie_properties_float`") && !appearanceSql.Contains("INSERT INTO `weenie`") && !appearanceSql.Contains("weenie_properties_spell_book"), "Native appearance SQL guards original values and updates appearance fields without creating an item or changing spells");
        var changedDamage = nativeAfter.DeepClone(); changedDamage["Int"]!["44"] = 99;
        Reject(() => ContentAppearanceSql.Render(nativeDefinition, changedDamage.ToJsonString()), "Native appearance export rejects damage and other nonappearance property changes");
        var changedSpell = nativeAfter.DeepClone(); changedSpell["SpellBook"]![0]!["Probability"] = 3;
        Reject(() => ContentAppearanceSql.Render(nativeDefinition, changedSpell.ToJsonString()), "Native appearance export rejects modified spell-book values");
        var changedCommand = nativeAfter.DeepClone(); changedCommand["DID"]!["27"] = newId;
        Reject(() => ContentAppearanceSql.Render(nativeDefinition, changedCommand.ToJsonString()), "Native appearance export does not reinterpret an animation command as a DAT reference");

        string dualRoot = Path.Combine(folder, "dual-image-fixture"); Directory.CreateDirectory(dualRoot);
        var dualPackage = new ContentPackage { Id = "dual-image", Roots = ["0x0600F001"] };
        foreach (var (database, edge) in new[] { ("client_portal.dat", 2), ("client_highres.dat", 4) })
        {
            var image = new RenderSurface { Id = 0x0600F001, Width = edge, Height = edge, Format = PixelFormat.PFID_A8R8G8B8, SourceData = Enumerable.Range(0, edge * edge * 4).Select(i => (byte)(i + edge)).ToArray() };
            string imageFile = database + ".bin"; File.WriteAllBytes(Path.Combine(dualRoot, imageFile), Engine.Pack(image));
            dualPackage.Records.Add(new ContentPackageRecord { Id = "0x0600F001", Database = database, File = imageFile, Sha256 = Engine.Hash(Path.Combine(dualRoot, imageFile)) });
        }
        JsonFiles.Write(Path.Combine(dualRoot, "package.json"), dualPackage);
        var dualCatalog = new ContentCatalog { Items = [new ContentCatalogItem { Id = "dual-image", Name = "Dual image fixture", Package = "package.json" }] };
        string dualCatalogPath = Path.Combine(dualRoot, "catalog.json"); JsonFiles.Write(dualCatalogPath, dualCatalog);
        var dualPlan = ContentPatcher.Plan(dats, dualCatalogPath, ["dual-image"]);
        Check(dualPlan.Entries.Count == 2 && dualPlan.Entries.Select(e => e.TargetId).Distinct().Count() == 1 && dualPlan.Entries.Select(e => e.Database).Distinct().Count() == 2, "Portal and highres variants of one image allocate one logical ID with two physical writes");
        uint dualTarget = JsonFiles.Id(dualPlan.Entries[0].TargetId);
        foreach (var (database, edge) in new[] { ("client_portal.dat", 2), ("client_highres.dat", 4) })
        {
            var image = (RenderSurface)ContentPatcher.Parse(dualTarget, ContentPatcher.PlannedBytesForTests(dualPlan, "dual-image", "0x0600F001", database));
            Check(image.Id == dualTarget && image.Width == edge && image.Height == edge && image.SourceData.SequenceEqual(Enumerable.Range(0, edge * edge * 4).Select(i => (byte)(i + edge))), $"{database}: physical image dimensions and distinct pixel payload survive shared-ID relocation");
        }
        string highresFixture = Path.Combine(dualRoot, "client_highres.dat.bin");
        byte[] highresOriginal = File.ReadAllBytes(highresFixture), changedHighres = highresOriginal.ToArray(); changedHighres[^1] ^= 1; File.WriteAllBytes(highresFixture, changedHighres);
        string badImageOutput = Path.Combine(folder, "changed-dual-image-must-not-build");
        Reject(() => ContentPatcher.Build(dualPlan, badImageOutput), "Changing the protected highres image payload after review is rejected");
        Check(!Directory.Exists(badImageOutput), "A changed second physical image variant is refused before any DAT output is created");
        File.WriteAllBytes(highresFixture, highresOriginal);
        Check(Engine.DatNames.All(n => Engine.Hash(Path.Combine(dats, n)) == sourceHashes[n]), "Support preparation and merge checks preserve all four source DAT fingerprints");

        JsonFiles.Write(Path.Combine(folder, "content-support-tests.json"), new { Passed = true, Count = checks.Count, Checks = checks, SourceHashes = sourceHashes, NoFullDatCopies = true, NoDatabaseOrClientActions = true, ToolAssemblySHA256 = Engine.Hash(typeof(ContentSupportTests).Assembly.Location) });
        return checks;

        void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); checks.Add(message); }
        void Reject(Action action, string message)
        {
            try { action(); } catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { checks.Add(message); return; }
            throw new InvalidDataException("Expected rejection: " + message);
        }
        void Write(string name, string text) => File.WriteAllText(Path.Combine(folder, name), text, new UTF8Encoding(false));
        ContentCompanionFile Spec(string file, string output, string format, List<string>? paths = null) => new() { File = file, Sha256 = Engine.Hash(Path.Combine(folder, file)), OutputPath = output, Format = format, RemapPaths = paths ?? [] };
        static PhysicsScriptTableData Script(uint id, float mod) => new() { Scripts = [new ScriptAndModData { ScriptId = id, Mod = mod }] };
    }
}
