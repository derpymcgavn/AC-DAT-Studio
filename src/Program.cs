using System.Windows;
namespace ACAssetTool;

public static class Program
{
    internal static string StudioVersion => typeof(Program).Assembly.GetName().Version!.ToString(3);

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if(args.Length==0) { new Application().Run(new MainWindow());return 0; }
            if(args[0] is "help" or "--help" or "-h") { Help();return 0; }
            if(args[0]=="keyframe-editor" && args.Length is >=2 and <=4)
            {
                uint? rig = args.Length >= 3 ? JsonFiles.Id(args[2]) : null;
                uint? clip = args.Length == 4 ? JsonFiles.Id(args[3]) : null;
                new Application().Run(new KeyframeWindow(args[1],rig,clip));return 0;
            }
            if(args[0]=="keyframe-check" && args.Length==3)
            {
                KeyframeCheck.Run(args[1],args[2]);return 0;
            }
            if(args[0]=="keyframe-build" && args.Length==4)
            {
                using var source=new Engine(args[1]);
                uint id=PartKeyframes.Open(source,args[2]).WriteDatCopies(source,args[3],Console.WriteLine);
                Console.WriteLine($"Animation written to {id:X8}.");return 0;
            }
            if(args[0]=="content-package")return ContentPackageAuthor.RunCommand(args);
            if(args[0]=="content-support-test"&&args.Length==3)
            {
                var checks=ContentSupportTests.Run(args[1],args[2]);Console.WriteLine($"CONTENT SUPPORT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="content-patcher"&&args.Length is >=1 and <=3)
            {
                new Application().Run(new ContentPatcherWindow(args.Length>1?args[1]:null,args.Length>2?args[2]:null));return 0;
            }
            if(args[0]=="content-plan"&&args.Length==5)
            {
                if(File.Exists(args[4])||Directory.Exists(args[4]))throw new IOException("Choose a new plan file; existing plans are never overwritten.");
                var plan=ContentPatcher.Plan(args[1],args[2],args[3].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries),Console.WriteLine);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[4]))!);JsonFiles.Write(args[4],plan);Console.WriteLine(plan.Summary);return 0;
            }
            if(args[0]=="content-build"&&args.Length==3)
            {
                var saved=JsonFiles.Read<ContentPatchPlan>(args[1]);
                var fresh=ContentPatcher.Plan(saved.SourceFolder,saved.CatalogPath,saved.SelectedItems,Console.WriteLine);
                if(System.Text.Json.JsonSerializer.Serialize(saved,JsonFiles.Options)!=System.Text.Json.JsonSerializer.Serialize(fresh,JsonFiles.Options))throw new InvalidDataException("The saved plan differs from a fresh review. Create and review a new plan before building.");
                var result=ContentPatcher.Build(fresh,args[2],Console.WriteLine);Console.WriteLine($"Verified DAT copies: {result.OutputFolder}");return result.Passed?0:1;
            }
            if(args[0]=="render-content-patcher"&&args.Length==4)
            {
                ContentPatcherWindow.CaptureForVerification(args[1],args[2],args[3]);return 0;
            }
            if(args[0]=="content-test"&&args.Length==3)
            {
                var checks=ContentPatcherTests.Run(args[1],args[2]);Console.WriteLine($"CONTENT PATCHER TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="content-ui-test"&&args.Length==4)
            {
                var checks=ContentPatcherWindow.VerifyInputWorkflow(args[1],args[2],args[3]);Console.WriteLine($"CONTENT PATCHER UI TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="armor-builder"&&args.Length is 2 or 3)
            {
                new Application().Run(new ArmorBuilderWindow(args[1],args.Length==3?args[2]:null));return 0;
            }
            if (args[0] == "armor-placement" && args.Length is 2 or 3)
            {
                new Application().Run(new ArmorPlacementWindow(args[1], args.Length == 3 ? args[2] : null));
                return 0;
            }
            if (args[0] == "armor-placement-build" && args.Length == 4)
            {
                using var placementSource = new Engine(args[1]);
                ArmorPlacementBuild.Build(placementSource, ArmorPlacementConfig.Load(args[2]), args[3], Console.WriteLine);
                return 0;
            }
            if(args[0]=="armor-world-catalog"&&args.Length==2)
            {
                using var catalogEngine=new Engine(args[1]);
                new Application().Run(new ArmorWorldCatalogWindow(catalogEngine));return 0;
            }
            if(args[0]=="armor-world-catalog-check"&&args.Length==3)
            {
                ArmorWorldCatalogWindow.Verify(args[1],args[2]);return 0;
            }
            if(args[0]=="armor-package-test"&&args.Length==2)
            {
                var checks=ArmorPackageTests.Run(args[1]);Console.WriteLine($"ARMOR PACKAGE TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="armor-ui-test"&&args.Length==3)
            {
                var checks=ArmorBuilderWindow.VerifyInputWorkflow(args[1],args[2]);JsonFiles.Write(Path.Combine(args[2],"armor-ui-tests.json"),new{Passed=true,Count=checks.Count,Checks=checks,ToolAssemblySHA256=Engine.Hash(typeof(ArmorBuilderWindow).Assembly.Location)});Console.WriteLine($"ARMOR UI INPUT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="render-armor"&&args.Length is 3 or 4)
            {
                ArmorBuilderWindow.CaptureForVerification(args[1],args[2],args.Length==4?args[3]:null);return 0;
            }
            if(args[0]=="armor-project-test"&&args.Length==3)
            {
                using var armorEngine=new Engine(args[1]);var report=ArmorProjectTests.CreateNativeIntegration(armorEngine,args[2]);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report,JsonFiles.Options));return 0;
            }
            if(args[0]=="armor-geometry-test"&&args.Length==3)
            {
                ArmorGeometryTests.Run(args[1],args[2]);return 0;
            }
            if(args[0]=="armor-build-verify"&&args.Length==5)
            {
                using var armorEngine=new Engine(args[1]);var report=ArmorProjectTests.VerifyBuiltProject(armorEngine,args[2],args[3]);JsonFiles.Write(args[4],report);Console.WriteLine("Armor project native build verification passed.");return 0;
            }
            if(args[0]=="mount-flight-enable"&&args.Length==4)
            {
                var report=MountFlightAssets.Enable(args[1],args[2],args[3]);
                Console.WriteLine($"Flight authoring {(report.Changed?"staged":"already enabled")}: {report.TableCount} alternate tables, {report.SetupCount} setup bindings. Normal tables retained. A matching experimental client/server is required.");return 0;
            }
            if(args[0]=="mount-flight-test"&&args.Length is 4 or 5)
            {
                var checks=MountFlightAssetTests.Run(args[1],args[2],args[3],args.Length==5?args[4]:null);Console.WriteLine($"FLIGHT ASSET TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="mount-body-test"&&args.Length==4)
            {
                var checks=MountBodyTests.Run(args[1],args[2],args[3]);Console.WriteLine($"NATIVE BODY INDEX TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0] is "mount-import-ui-test" or "mount-look-body-ui-test" && args.Length is 4 or 5)
            {
                int count=args.Length==5?int.Parse(args[4]):0;
                var checks=args[0]=="mount-import-ui-test"?MountImportWindow.VerifyRiderSelectors(args[1],args[2],count):MountLooksWindow.VerifyRiderPreview(args[1],args[2],count);
                JsonFiles.Write(args[3],new{Passed=true,Checks=checks});Console.WriteLine($"MOUNT BODY UI TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="animation-project-test"&&args.Length==5)
            {
                var checks=AnimationFrameDocumentTests.VerifyProject(args[1],args[2],args[3],args[4]);Console.WriteLine($"ANIMATION PROJECT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="rider-fx-test"&&args.Length==3)
            {
                var checks=RiderStartupEffectTests.Run(args[1],args[2]);Console.WriteLine($"NATIVE RIDER EFFECT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="animation-externalize"&&args.Length==2)
            {
                Console.WriteLine($"Externalized {AnimationFrameDocuments.ExternalizeProject(args[1])} animation tracks. The original project manifest backup is retained.");return 0;
            }
            if(args[0]=="animation-frame-test"&&args.Length==3)
            {
                var checks=AnimationFrameDocumentTests.Run(args[1],args[2]);Console.WriteLine($"ANIMATION FRAME DOCUMENT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="mount-seat-test"&&args.Length==4)
            {
                var checks=MountDirectSeatingTests.Run(args[1],args[2],args[3]);Console.WriteLine($"DIRECT SEAT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="render-mount-looks"&&args.Length is >=4 and <=9)
            {
                string? Optional(int i)=>args.Length>i&&args[i]!="-"?args[i]:null;
                Console.WriteLine(MountLooksWindow.CaptureForVerification(args[1],args[2],args[3],Optional(4),Optional(5),Optional(6) is { } setup?JsonFiles.Id(setup):null,Optional(7) is { } width?int.Parse(width):1320,Optional(8) is { } height?int.Parse(height):920));return 0;
            }
            if(args[0]=="mount-looks-ui-test")
            {
                var checks=MountLooksWindow.VerifySwatches();if(args.Length>1)JsonFiles.Write(args[1],new{Passed=true,Checks=checks});Console.WriteLine($"MOUNT LOOK UI TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="mount-look-test"&&args.Length==4)
            {
                var checks=MountPaletteVariantTests.Run(args[1],args[2],args[3]);Console.WriteLine($"MOUNT LOOK TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="mount-looks"&&args.Length==3)
            {
                foreach(var look in MountPaletteVariants.GetLooks(args[1],args[2]))Console.WriteLine($"{look.BaseProfileKey}/{look.Key}: {look.Name} ({look.NativeSource})");return 0;
            }
            if(args[0]=="mount-look-add"&&args.Length==5)
            {
                var result=MountPaletteVariants.Add(args[1],args[2],args[3],args[4]);Console.WriteLine($"Staged {result.AddedSetups} mount setups; selected {result.SelectedSetupId}.");foreach(var warning in result.Warnings)Console.WriteLine(warning);return 0;
            }
            if(args[0]=="mount-looks-recommended"&&args.Length==3)
            {
                var result=MountPaletteVariants.AddRecommended(args[1],args[2]);Console.WriteLine($"Staged {result.AddedSetups} recommended mount setups; selected {result.SelectedSetupId}.");foreach(var warning in result.Warnings)Console.WriteLine(warning);return 0;
            }
            if(args[0] is "riding-skill-create" or "riding-skill-enable" && args.Length==3)
            {
                if(args[0]=="riding-skill-create")RidingSkills.CreateProject(args[1],args[2],new());
                else RidingSkills.Enable(args[1],args[2],new());
                Console.WriteLine($"Riding skill55 staged in {Path.GetFullPath(args[2])}. Build a new DAT folder to apply it.");return 0;
            }
            if(args[0]=="riding-skill-test"&&args.Length==3)
            {
                var checks=RidingSkillTests.Run(args[1],args[2]);Console.WriteLine($"RIDING SKILL TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="mount-list"&&args.Length==2)
            {
                foreach(var profile in MountAssets.Profiles(args[1]))Console.WriteLine($"{profile.Key}: {profile.Name} ({profile.Parts.Count} parts, {profile.Clips.Count} clips)");return 0;
            }
            if(args[0]=="mount-import"&&args.Length==5)
            {
                var project=MountAssets.Import(args[1],args[2],args[3],args[4]);
                Console.WriteLine($"Mount project ready: {project.RootId} — {Path.GetFullPath(args[4])}");return 0;
            }
            if(args[0]=="mount-test"&&(args.Length==4||args.Length==5&&args[4]=="--no-build"))
            {
                var checks=MountAssetTests.Run(args[1],args[2],args[3],args.Length==4);
                Console.WriteLine($"MOUNT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="selftest") { SelfTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"selftest"));return 0; }
            if(args[0]=="collision-test"&&args.Length==3)
            {
                CollisionTests.Run(args[1],args[2]);Console.WriteLine("Native collision fitting and preservation checks passed.");return 0;
            }
            if(args[0]=="collision-editor"&&args.Length is 3 or 4)
            {
                new Application().Run(new CollisionWindow(args[1],args[2],args.Length==4?JsonFiles.Id(args[3]):null));return 0;
            }
            if(args[0]=="render-collision"&&args.Length==5)
            {
                CollisionWindow.CaptureForVerification(args[1],args[2],JsonFiles.Id(args[3]),args[4]);return 0;
            }
            if(args[0]=="collision-ui-test"&&args.Length==5)
            {
                var checks=CollisionWindow.VerifyGuidedFlow(args[1],args[2],JsonFiles.Id(args[3]));JsonFiles.Write(args[4],new{Passed=true,Checks=checks});Console.WriteLine($"COLLISION UI PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="collision-fx-integration-test"&&args.Length is 3 or 4)
            {
                var checks=StudioCollisionFxIntegrationTests.Run(args[1],args[2],args.Length==4?JsonFiles.Id(args[3]):0x0200FA0F);
                Console.WriteLine($"COLLISION + FX INTEGRATION PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="suite-test") { SuiteTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"suite-test"));return 0; }
            if(args[0]=="workflow-test") { WorkflowTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"workflow-test"));return 0; }
            if(args[0]=="workspace-test")
            {
                var checks=WorkspaceTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"workspace-test"));
                Console.WriteLine($"WORKSPACE TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="live-particle-test")
            {
                var checks=LiveParticleTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"live-particle-test"));
                Console.WriteLine($"LIVE PARTICLE TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="render-live-editor"&&args.Length==6)
            {
                uint setup=JsonFiles.Id(args[3]);ParticleEditorWindow.CaptureForVerification(args[1],args[2],setup==0?null:setup,JsonFiles.Id(args[4]),args[5]);return 0;
            }
            if(args[0]=="particle-attachment-test")
            {
                var checks=ParticleAttachmentTests.Run(args.Length>1?args[1]:Engine.DefaultDats,args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"particle-attachment-test"));
                Console.WriteLine($"PARTICLE ATTACHMENT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="guided-test")
            {
                string source=args.Length>1?args[1]:Engine.DefaultDats,folder=args.Length>2?args[2]:Path.Combine(Environment.CurrentDirectory,"guided-test");
                if(Directory.Exists(folder))throw new IOException("Choose a new guided-test folder.");
                var checks=GuidedAssetTests.Run(source,Path.Combine(folder,"imports"))
                    .Concat(AttachmentTests.Run(source,Path.Combine(folder,"attachments"),true))
                    .Concat(GuidedAssetTests.RunAliasRegression(source,Path.Combine(folder,"painted-aliases"))).ToArray();
                JsonFiles.Write(Path.Combine(folder,"guided-test-results.json"),new {Passed=true,Checks=checks});Console.WriteLine($"GUIDED TESTS PASSED: {checks.Length} checks.");return 0;
            }
            if(args[0]=="palette-adapter-ui-test"&&args.Length==3)
            {
                var checks=PaletteAdapterWindow.VerifyInputWorkflow(args[1]);JsonFiles.Write(args[2],new{Passed=true,Count=checks.Count,Checks=checks});Console.WriteLine($"PALETTE ADAPTER UI INPUT TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args[0]=="palette-adapter"&&args.Length is 2 or 3)
            {
                new Application().Run(new PaletteAdapterWindow(args[1],imageId:args.Length==3?JsonFiles.Id(args[2]):null));return 0;
            }
            if(args[0]=="render-ui"&&args.Length==4) { MainWindow.CaptureForVerification(args[1],JsonFiles.Id(args[2]),args[3]);return 0; }
            if(args[0]=="item-painter-test"&&args.Length is 4 or 5)
            {
                var checks=ItemPainterVerification.Run(args[1],JsonFiles.Id(args[2]),args[3],args.Length==5?JsonFiles.Id(args[4]):0);
                Console.WriteLine($"ITEM PAINTER TESTS PASSED: {checks.Count} checks.");return 0;
            }
            if(args.Length<2)throw new ArgumentException("Specify the source DAT folder.");
            using var engine=new Engine(args[1],Console.WriteLine);
            switch(args[0])
            {
                case "list":
                    foreach(var id in engine.List(args.Length>2?args[2]:"setup"))Console.WriteLine(JsonFiles.Hex(id));break;
                case "export" when args.Length==4:engine.Export(JsonFiles.Id(args[2]),args[3]);break;
                case "export-records" when args.Length==5:RecordWorkspace.Export(engine,new[]{JsonFiles.Id(args[3])},args[4],args[2],Console.WriteLine);break;
                case "build" when args.Length==4:engine.Build(args[2],args[3]);break;
                case "build-edit" when args.Length==4:engine.Build(args[2],args[3],true);break;
                default:throw new ArgumentException("Unknown command or argument count. Run --help.");
            }
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex.ToString());return 1; }
    }
    private static void Help()=>Console.WriteLine($"""
        AC DAT Studio {StudioVersion} — Original Windows client + ACE / end-of-retail DATs

        No arguments: open desktop interface.
        content-patcher ["DAT folder"] ["catalog.json"]
        content-plan "DAT folder" "catalog.json" "item-id,item-id" "new plan.json"
        content-build "reviewed plan.json" "new output folder"
        content-test "DAT folder" "new test folder"
        content-support-test "DAT folder" "new support-test folder"
        content-ui-test "DAT folder" "catalog.json" "report.json"
        render-content-patcher "DAT folder" "catalog.json" "output PNG"
        content-package "baseline DATs" "edited DATs" "root IDs,comma-separated" "new folder" "id" "display name"
          [--category value] [--preview image.png] [--server-template definition.json] [--replace-roots]
        armor-builder "DAT folder" ["armor session JSON"]
        armor-placement "DAT folder" ["armor placement JSON"]
        armor-placement-build "DAT folder" "armor placement JSON" "new DAT folder"
        armor-package-test "new test folder"
        armor-ui-test "DAT folder" "new test folder"
        render-armor "DAT folder" "output PNG" ["armor session JSON"]
        armor-project-test "DAT folder" "new test folder"
        armor-geometry-test "DAT folder" "new test folder"
        armor-build-verify "DAT folder" "project folder" "built DAT folder" "report JSON"
        palette-adapter "DAT folder" [0x06 image ID]
        list     "DAT folder" setup|clothing|mesh|texture|material|palette|paletteset|animation|motion|skill|particle|fx-script|fx-table|all|all-cell|all-local|all-highres
        export   "DAT folder" 0x02001234 "empty project folder"
        build    "DAT folder" "project folder" "new build folder"
        build-edit "DAT folder" "project folder" "new build folder"
        export-records "DAT folder" "client_cell_1.dat" 0x0001FFFF "empty record workspace"
        selftest "DAT folder" "new test folder"
        suite-test "DAT folder" "new suite-test folder"
        workflow-test "DAT folder" "new workflow-test folder"
        guided-test "DAT folder" "new guided-test folder"
        particle-attachment-test "DAT folder" "new particle-attachment-test folder"
        item-painter-test "DAT folder" "setup or mesh ID" "new test folder" [clothing table ID]
        live-particle-test "DAT folder" "new live-particle-test folder"
        workspace-test "DAT folder" "new workspace-test folder"
        collision-editor "DAT folder" "project folder" [setup ID]
        collision-test "DAT folder" "new report JSON"
        collision-fx-integration-test "DAT folder" "new test folder" [rigid setup ID]
        render-collision "DAT folder" "project folder" "setup ID" "output PNG"

        mount-list "bake.json or mount-index.json"
        mount-import "DAT folder" "bake.json or mount-index.json" "profile key, rider:body-key or all" "new project folder"
        mount-test "DAT folder" "bake.json" "new test folder"
        mount-body-test "DAT folder" "mount-index.json" "new test folder"
        mount-looks "DAT folder" "mount project folder"
        mount-look-add "DAT folder" "mount project folder" "base creature key" "look key"
        mount-looks-recommended "DAT folder" "mount project folder"
        mount-look-test "DAT folder" "mount project folder" "new test folder"
        mount-seat-test "DAT folder" "original bake.json" "fitted bake.json"
        mount-flight-enable "DAT folder" "project folder" zefir
        mount-flight-test "DAT folder" "enabled project folder" "new test folder"
        riding-skill-create "DAT folder" "new skill project folder"
        riding-skill-enable "DAT folder" "existing project folder"
        riding-skill-test "DAT folder" "new test folder"
        animation-externalize "project folder"
        animation-frame-test "DAT folder" "new test folder"
        rider-fx-test "DAT folder" "new test folder"

        IDs are hexadecimal. Build clones to unused IDs; build-edit edits existing IDs
        in DAT copies. Every build writes a NEW destination. Sources stay read-only.
        Edit project.json, linked animation documents, OBJ files and PNGs, then Build.
        Body bundles retain their per-body files beside the index. Olthoi riders are excluded.
        Riding edits the fixed master skill table in DAT copies; it requires matching ACE support.
        New geometry uses setup collision primitives. In-game validation is required.
        """);
}



