using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DBObj=DatReaderWriter.Types.DBObj;

namespace ACAssetTool;

/// <summary>Cross-tool project transactions only. Uses the existing no-LOD V1g sword fixture; never builds DATs.</summary>
public static class StudioCollisionFxIntegrationTests
{
    public static IReadOnlyList<string> Run(string source,string folder,uint rigidSetupId=0x0200FA0F)
    {
        if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("Choose a new collision/FX integration folder.");
        using var engine=new Engine(source);const uint emitterId=0x320009D0,stockId=0x02000065;
        var rigid=engine.Read(rigidSetupId) as Setup??throw new InvalidDataException("Supply the V1g no-LOD rigid sword fixture (0200FA0F), or an explicit equivalent setup ID.");
        if(rigid.Parts.Count!=1)throw new InvalidDataException("Integration fixture must be a rigid single-part setup.");
        Directory.CreateDirectory(folder);var results=new List<string>();
        void Check(bool ok,string message){if(!ok)throw new InvalidDataException("Collision/FX integration: "+message);results.Add(message);Console.WriteLine("PASS "+message);}
        void Reject(Action action,string message){bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or FileNotFoundException or DirectoryNotFoundException){rejected=true;}Check(rejected,message);}
        var template=Path.Combine(folder,"template");engine.Export([rigidSetupId,emitterId,stockId],template);
        var templateState=engine.PreviewObjects(template);var original=(Setup)templateState[rigidSetupId];var originalCollision=SetupCollisionEditing.Capture(original);
        var originalEmitter=Engine.Pack(templateState[emitterId]);string templateManifest=Manifest(template);
        var snapshot=SetupCollisionEditing.Get(source,template,rigidSetupId);
        var fitted=SetupCollisionEditing.FitToModel(snapshot.ModelPoints,CollisionFitKind.Capsule,.025f).Collision;
        var target=SetupCollisionEditing.Copy(originalCollision);target.Cylinders=[];
        target.Spheres=[new(){Origin=[snapshot.NativePivot.X,snapshot.NativePivot.Y,snapshot.NativePivot.Z],Radius=.55f}];
        var filesBefore=FileInventory(template);
        _=SetupCollisionEditing.PreviewModelFit(engine,templateState,rigidSetupId,target,.005f);
        ParticleAttachments.Preview(source,template,rigidSetupId,Options(emitterId));
        Check(Manifest(template)==templateManifest&&filesBefore.SequenceEqual(FileInventory(template)),"Collision/FX draft previews do not write project files or Undo state");

        var forward=Path.Combine(folder,"fx-then-collision");CopyTree(template,forward);
        ParticleAttachments.Attach(source,forward,rigidSetupId,Options(emitterId));
        var attached=ParticleAttachments.GetAttachments(source,forward,rigidSetupId).Single();
        var fxState=engine.PreviewObjects(forward);var fxSetup=(Setup)fxState[rigidSetupId];var beforeCollision=Manifest(forward);
        Check(attached.EmitterRecordId!=emitterId&&Engine.Pack(fxState[emitterId]).SequenceEqual(originalEmitter),"Attachment makes a private emitter and retains its original source bytes");
        SetupCollisionEditing.Save(source,forward,rigidSetupId,fitted);
        Check(JsonFiles.Read<AssetProject>(Path.Combine(forward,"project.json")).Version==2,"Collision Save marks the project as version2 for compatibility safety");
        var afterCollision=engine.PreviewObjects(forward);var changed=(Setup)afterCollision[rigidSetupId];
        Check(CollisionEqual(SetupCollisionEditing.Capture(changed),fitted),"Saved collision reaches the actual staged Setup");
        Check(CollisionEqual(SetupCollisionEditing.Get(source,forward,rigidSetupId).Collision,fitted),"Guided collision inspection reads the saved staged edit");
        Check(SameApartFromCollision(fxSetup,changed),"Collision save preserves every other native Setup field including private FX and grip frames");
        Check(UnrelatedEqual(fxState,afterCollision,rigidSetupId),"Collision save leaves every mesh/material/image/script/emitter payload unchanged");
        GuidedAssets.UndoLastChange(forward);
        Check(Manifest(forward)==beforeCollision&&StateEqual(fxState,engine.PreviewObjects(forward)),"Undo collision restores the exact prior FX project and native preview state");
        Check(JsonFiles.Read<AssetProject>(Path.Combine(forward,"project.json")).Version==1,"Undo collision restores the previous version1 project marker exactly");
        SetupCollisionEditing.Save(source,forward,rigidSetupId,fitted);string beforeReset=Manifest(forward);
        SetupCollisionEditing.Reset(source,forward,rigidSetupId);var reset=(Setup)engine.PreviewObjects(forward)[rigidSetupId];
        Check(CollisionEqual(SetupCollisionEditing.Capture(reset),originalCollision)&&reset.DefaultScript.DataId==fxSetup.DefaultScript.DataId,"Reset restores native collision without removing the owned FX binding");
        GuidedAssets.UndoLastChange(forward);
        Check(Manifest(forward)==beforeReset&&CollisionEqual(SetupCollisionEditing.Get(source,forward,rigidSetupId).Collision,fitted),"Undo Reset reinstates the exact fitted-collision manifest");

        var reverse=Path.Combine(folder,"collision-then-fx");CopyTree(template,reverse);
        SetupCollisionEditing.Save(source,reverse,rigidSetupId,fitted);string collisionManifest=Manifest(reverse);
        ParticleAttachments.Attach(source,reverse,rigidSetupId,Options(emitterId));
        var owned=ParticleAttachments.GetAttachments(source,reverse,rigidSetupId).Single();
        string beforeUpdate=Manifest(reverse);var update=Options(owned.EmitterRecordId);update.AttachmentId=owned.Id;update.Delay=.25;update.Position=[0,0,.2f];
        ParticleAttachments.Attach(source,reverse,rigidSetupId,update);
        Check(ParticleAttachments.GetAttachments(source,reverse,rigidSetupId).Single().Id==owned.Id,"Updating an owned attachment does not add a second binding");
        Check(CollisionEqual(SetupCollisionEditing.Capture((Setup)engine.PreviewObjects(reverse)[rigidSetupId]),fitted),"FX Apply/update leaves fitted collision exact");
        var updatedState=engine.PreviewObjects(reverse);string beforeRemove=Manifest(reverse);
        ParticleAttachments.Remove(source,reverse,rigidSetupId,owned.Id);var removed=(Setup)engine.PreviewObjects(reverse)[rigidSetupId];
        Check(CollisionEqual(SetupCollisionEditing.Capture(removed),fitted)&&removed.DefaultScript.DataId==original.DefaultScript.DataId,"Removing owned FX retains collision and restores the original native script link");
        GuidedAssets.UndoLastChange(reverse);
        Check(Manifest(reverse)==beforeRemove&&StateEqual(updatedState,engine.PreviewObjects(reverse)),"Undo FX removal restores exact fitted collision and updated script/emitter state");
        GuidedAssets.UndoLastChange(reverse);Check(Manifest(reverse)==beforeUpdate,"Undo FX update restores its exact prior project checkpoint");
        GuidedAssets.UndoLastChange(reverse);Check(Manifest(reverse)==collisionManifest,"Undo FX Apply preserves the earlier collision checkpoint");

        var fitFolder=Path.Combine(folder,"rigid-fit");CopyTree(template,fitFolder);string beforeFit=Manifest(fitFolder);
        var fitResult=SetupCollisionEditing.FitModel(source,fitFolder,rigidSetupId,target,.005f);var fitState=engine.PreviewObjects(fitFolder);var fittedSetup=(Setup)fitState[rigidSetupId];
        Check(JsonFiles.Read<AssetProject>(Path.Combine(fitFolder,"project.json")).Version==2,"FitModel commits version2 alongside its private mesh and collision edit");
        Check(fittedSetup.Parts[0].DataId!=original.Parts[0].DataId&&fitResult.NewModelId!=null,"Fit model isolates the visual mesh instead of changing the shared native mesh");
        Check(Engine.Pack(fitState[original.Parts[0]]).SequenceEqual(Engine.Pack(templateState[original.Parts[0]])),"The original rigid mesh remains byte-identical after fitting its private copy");
        var normalized=Copy(fittedSetup);normalized.Parts=original.Parts;
        Check(SameApartFromCollision(original,normalized),"Rigid fitting preserves native placement/holding/default-script fields around the grip pivot");
        Check(SetupCollisionEditing.Get(source,fitFolder,rigidSetupId).ModelPoints.All(p=>SetupCollisionEditing.Contains(target,p,.0001f)),"The actual fitted private model lies inside the requested collision");
        GuidedAssets.UndoLastChange(fitFolder);
        Check(Manifest(fitFolder)==beforeFit&&StateEqual(templateState,engine.PreviewObjects(fitFolder)),"Undo rigid fit restores exact model links, native payloads and manifest");
        string negativeBefore=Manifest(fitFolder);var invalid=SetupCollisionEditing.Copy(target);invalid.Spheres[0].Radius=float.NaN;var dirs=GuidedDirectories(fitFolder);
        Reject(()=>SetupCollisionEditing.Save(source,fitFolder,rigidSetupId,invalid),"Nonfinite collision edit is rejected before commit");
        bool lodRejected=false;
        try{SetupCollisionEditing.FitModel(source,fitFolder,stockId,target,.005f);}
        catch(InvalidDataException e)when(e.Message.Contains("LOD",StringComparison.OrdinalIgnoreCase)){lodRejected=true;}
        Check(lodRejected,"Native weapon with active LODs is specifically rejected for single-level resizing");
        Check(Manifest(fitFolder)==negativeBefore&&dirs.SequenceEqual(GuidedDirectories(fitFolder)),"Rejected edits leave manifest/Undo and operation directories unchanged");
        var empty=Path.Combine(folder,"empty");Directory.CreateDirectory(empty);
        Reject(()=>SetupCollisionEditing.Get(source,empty,rigidSetupId),"Empty project workspace is rejected without creating a manifest");
        Check(!File.Exists(Path.Combine(empty,"project.json")),"Empty workspace failure leaves no project manifest");
        var raw=Path.Combine(folder,"raw-workspace");Directory.CreateDirectory(raw);JsonFiles.Write(Path.Combine(raw,"project.json"),new AssetProject{RecordWorkspace=true});string rawBefore=Manifest(raw);
        Reject(()=>SetupCollisionEditing.Save(source,raw,rigidSetupId,target),"Raw record workspace cannot be modified by guided collision Save");
        Check(Manifest(raw)==rawBefore&&!Directory.Exists(Path.Combine(raw,"guided")),"Wrong workspace failure leaves its manifest and files intact");
        SetupCollisionEditing.Save(source,fitFolder,rigidSetupId,target);var external=JsonFiles.Read<AssetProject>(Path.Combine(fitFolder,"project.json"));external.Notes.Add("Independent concurrent edit");JsonFiles.Write(Path.Combine(fitFolder,"project.json"),external);string edited=Manifest(fitFolder);
        Reject(()=>GuidedAssets.UndoLastChange(fitFolder),"Undo refuses to overwrite an intervening unrelated project edit");
        Check(Manifest(fitFolder)==edited,"Rejected conflict leaves the later project edit intact");
        Check(Manifest(template)==templateManifest&&StateEqual(templateState,engine.PreviewObjects(template)),"The common project baseline was never mutated by integration scenarios");
        JsonFiles.Write(Path.Combine(folder,"collision-fx-integration.json"),new{Passed=true,Count=results.Count,Checks=results,Source=Path.GetFullPath(source),RigidSetup=JsonFiles.Hex(rigidSetupId),Scope="Project/preview/undo integration only; no DAT publication, source write or native-client claim."});return results;
    }
    private static ParticleAttachmentOptions Options(uint emitter)=>new(){PartIndex=0,EmitterId=emitter,Position=[0,0,.2f],RotationDegrees=[0,0,0],Delay=0};
    private static string Manifest(string folder)=>Engine.Hash(Path.Combine(folder,"project.json"));
    private static string[] FileInventory(string folder)=>Directory.GetFiles(folder,"*",SearchOption.AllDirectories).Order().Select(p=>Path.GetRelativePath(folder,p)+":"+Engine.Hash(p)).ToArray();
    private static string[] GuidedDirectories(string folder)=>Directory.Exists(Path.Combine(folder,"guided"))?Directory.GetDirectories(Path.Combine(folder,"guided")).Order().ToArray():[];
    private static bool CollisionEqual(SetupCollisionEdit a,SetupCollisionEdit b)=>JsonSerializer.Serialize(a,JsonFiles.Options)==JsonSerializer.Serialize(b,JsonFiles.Options);
    private static Setup Copy(Setup value){var copy=new Setup();copy.Unpack(new DatBinReader(Engine.Pack(value)));return copy;}
    private static bool SameApartFromCollision(Setup before,Setup after){var copy=Copy(after);copy.Spheres=before.Spheres;copy.CylSpheres=before.CylSpheres;copy.SelectionSphere=before.SelectionSphere;copy.SortingSphere=before.SortingSphere;return Engine.Pack(copy).SequenceEqual(Engine.Pack(before));}
    private static bool UnrelatedEqual(IReadOnlyDictionary<uint,DBObj> before,IReadOnlyDictionary<uint,DBObj> after,uint ignored)=>before.Count==after.Count&&before.All(p=>p.Key==ignored||after.TryGetValue(p.Key,out var value)&&Engine.Pack(p.Value).SequenceEqual(Engine.Pack(value)));
    private static bool StateEqual(IReadOnlyDictionary<uint,DBObj> before,IReadOnlyDictionary<uint,DBObj> after)=>before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&Engine.Pack(p.Value).SequenceEqual(Engine.Pack(value)));
    private static void CopyTree(string source,string output){if(Directory.Exists(output))throw new IOException("New fixture folder required.");Directory.CreateDirectory(output);foreach(var file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){var target=Path.Combine(output,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}}
}
