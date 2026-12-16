using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static class AnimationFrameDocumentTests
{
    public static IReadOnlyList<string> VerifyProject(string source,string originalFolder,string externalFolder,string reportFolder)
    {
        if(Directory.Exists(reportFolder)||File.Exists(reportFolder))throw new IOException("Choose a new frame-project report folder.");
        Directory.CreateDirectory(reportFolder);using var engine=new Engine(source);var checks=new List<string>();
        var before=engine.PreviewObjects(originalFolder);var after=engine.PreviewObjects(externalFolder);
        if(!before.Keys.Order().SequenceEqual(after.Keys.Order()))throw new InvalidDataException("Animation migration changed the project record set.");
        checks.Add("Full project record IDs are retained during external frame migration");
        foreach(var pair in before)
        {
            if(!Engine.Pack(pair.Value).SequenceEqual(Engine.Pack(after[pair.Key])))throw new InvalidDataException($"Animation migration changed actual record {pair.Key:X8}.");
            checks.Add($"Actual staged record {pair.Key:X8} retains identical serialized bytes after external frame migration");
        }
        var project=JsonFiles.Read<AssetProject>(Path.Combine(externalFolder,"project.json"));var clips=project.Records.Where(r=>r.Animation!=null).ToArray();
        if(clips.Any(r=>r.Animation!.FrameDocument==null||r.Animation.Frames.Count!=0||r.Animation.FrameCount<1))throw new InvalidDataException("A migrated clip retains inline frames or lacks its count/document.");
        checks.Add("Every migrated clip has a compact descriptor and an individually editable frame document");
        long oldSize=new FileInfo(Path.Combine(originalFolder,"project.json")).Length,newSize=new FileInfo(Path.Combine(externalFolder,"project.json")).Length;
        if(newSize>=oldSize/10)throw new InvalidDataException("External animation migration did not reduce the large manifest sufficiently.");
        checks.Add("The full project manifest shrinks by more than90percent without changing a DAT record");
        JsonFiles.Write(Path.Combine(reportFolder,"frame-project-results.json"),new{Passed=true,Checks=checks,AnimationClips=clips.Length,Records=before.Count,OriginalManifestBytes=oldSize,ExternalManifestBytes=newSize});return checks;
    }
    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("Choose a new frame-document test folder.");
        Directory.CreateDirectory(folder);var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidDataException(label);checks.Add(label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(Exception e)when(e is IOException or InvalidDataException){rejected=true;}Check(rejected,label);}
        var hashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        using var engine=new Engine(source);
        var native=(Animation)engine.Read(engine.List("animation").First());
        Animation Copy(){var result=new Animation();result.Unpack(new DatBinReader(Engine.Pack(native)));return result;}
        var record=new AssetRecord{Id=JsonFiles.Hex(native.Id),Kind=nameof(Animation)};RigAnimationEditing.Export(native,record);
        var inline=Copy();RigAnimationEditing.Apply(inline,record);
        string inlineJson=System.Text.Json.JsonSerializer.Serialize(record,JsonFiles.Options);
        AnimationFrameDocuments.Externalize(folder,record);
        Check(record.Animation!.Frames.Count==0&&record.Animation.FrameCount==native.PartFrames.Count,"External storage keeps only count/path metadata in the project manifest");
        string path=Engine.SafePath(Path.GetFullPath(folder),record.Animation.FrameDocument!);
        Check(File.Exists(path)&&Engine.Hash(path)==record.Animation.FrameDocumentHash,"The per-clip frame document has its own saved SHA baseline");
        var external=Copy();RigAnimationEditing.Apply(external,record,folder);
        Check(Engine.Pack(inline).SequenceEqual(Engine.Pack(external)),"Actual native animation including hook/root fields has identical bytes with inline and external edits");
        Check(System.Text.Json.JsonSerializer.Serialize(record,JsonFiles.Options).Length<inlineJson.Length,"The project descriptor no longer duplicates the clip frame payload");
        string saved=File.ReadAllText(path),before=Engine.Hash(path);
        var edit=JsonNode.Parse(saved)!;float x=edit["Frames"]![0]!["Parts"]![0]!["Position"]![0]!.GetValue<float>();
        edit["Frames"]![0]!["Parts"]![0]!["Position"]![0]=x+.125f;File.WriteAllText(path,edit.ToJsonString(JsonFiles.Options));
        var changed=Copy();RigAnimationEditing.Apply(changed,record,folder);
        Check(Math.Abs(changed.PartFrames[0].Frames[0].Origin.X-native.PartFrames[0].Frames[0].Origin.X-.125f)<.00001f,"Editing the linked JSON changes the actual serialized animation transform");
        Check(Engine.Hash(path)!=before,"The baseline hash does not silently block intentional frame edits");
        File.WriteAllText(path,saved);
        record.Animation.Frames.Add(new());Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation),"Mixed inline and external frame representations are rejected");record.Animation.Frames=[];
        record.Animation.FrameCount++;Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation),"A changed frame count requires an explicit matching project declaration");record.Animation.FrameCount--;
        record.Animation.PartCount++;Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation),"An external track cannot silently change its declared rig topology");record.Animation.PartCount--;
        string relative=record.Animation.FrameDocument!;record.Animation.FrameDocument="../outside.animation.json";Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation),"Linked frame documents cannot escape the project directory");record.Animation.FrameDocument=relative;
        var version=JsonNode.Parse(saved)!;version["Version"]=9;File.WriteAllText(path,version.ToJsonString());Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation),"Unsupported external frame document versions are rejected");File.WriteAllText(path,saved);
        Reject(()=>AnimationFrameDocuments.Read(folder,record.Animation,true),"Generated mount frames cannot inherit source hooks through an external document");
        var persisted=Path.Combine(folder,"descriptor.json");JsonFiles.Write(persisted,record);var reread=JsonFiles.Read<AssetRecord>(persisted);
        var roundtrip=Copy();RigAnimationEditing.Apply(roundtrip,reread,folder);Check(Engine.Pack(roundtrip).SequenceEqual(Engine.Pack(inline)),"Streamed project JSON preserves the external frame document linkage and native bytes");
        Check(hashes.All(p=>p.Value==Engine.Hash(Path.Combine(source,p.Key))),"All four original DATs remain unchanged");
        checks.AddRange(GuidedAssets.VerifyExternalAnimationClone(source,Path.Combine(folder,"clone-project"),native.Id));
        JsonFiles.Write(Path.Combine(folder,"frame-document-test-results.json"),new{Passed=true,Checks=checks,NativeAnimation=JsonFiles.Hex(native.Id),Frames=native.PartFrames.Count,Parts=native.NumParts});return checks;
    }
}

public static partial class GuidedAssets
{
    internal static IReadOnlyList<string> VerifyExternalAnimationClone(string source,string folder,uint animationId)
    {
        using(var reader=new Engine(source))reader.Export(animationId,folder);
        AnimationFrameDocuments.ExternalizeProject(folder);
        using var context=new Context(source,folder);var original=context.Require(animationId,nameof(Animation));
        string originalFile=Engine.SafePath(context.Folder,original.Animation!.FrameDocument!),before=Engine.Hash(originalFile);
        var clone=context.Duplicate(original);
        if(clone.Animation?.FrameDocument==original.Animation.FrameDocument)throw new InvalidDataException("A cloned animation track still aliases its source frame document.");
        string cloneFile=Engine.SafePath(context.Folder,clone.Animation!.FrameDocument!);var node=JsonNode.Parse(File.ReadAllText(cloneFile))!;
        node["Frames"]![0]!["Parts"]![0]!["Position"]![0]=node["Frames"]![0]!["Parts"]![0]!["Position"]![0]!.GetValue<float>()+.25f;
        File.WriteAllText(cloneFile,node.ToJsonString(JsonFiles.Options));
        if(Engine.Hash(originalFile)!=before)throw new InvalidDataException("Editing a cloned animation changed its original track document.");
        var originalModel=(Animation)context.Read(original);var cloneModel=(Animation)context.Read(clone);
        if(Math.Abs(cloneModel.PartFrames[0].Frames[0].Origin.X-originalModel.PartFrames[0].Frames[0].Origin.X-.25f)>.00001f)throw new InvalidDataException("The cloned frame edit did not apply independently.");
        return ["Cloned animations receive distinct private frame documents","Editing the cloned external track preserves its source document and actual original animation"];
    }
}
