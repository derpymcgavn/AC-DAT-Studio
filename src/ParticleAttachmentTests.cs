using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ParticleAttachmentTests
{
    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new particle attachment test folder.");Directory.CreateDirectory(folder);
        var results=new List<string>();using var engine=new Engine(source);
        var sourceHashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        const uint setupId=0x0200017B,otherId=0x02000065,emitterId=0x32000004;
        var originalSetup=(Setup)engine.Read(setupId);var originalScript=(PhysicsScript)engine.Read(originalSetup.DefaultScript);
        Check(originalScript.ScriptData.Any(d=>d.Hook is not CreateParticleHook),"Fixture contains non-particle default-script hooks");
        var originalScriptBytes=Engine.Pack(originalScript);var originalEmitterBytes=Engine.Pack(engine.Read(emitterId));
        var projectFolder=Path.Combine(folder,"shared-script-project");var exported=engine.Export([setupId,otherId],projectFolder);
        exported.Records.Single(r=>JsonFiles.Id(r.Id)==otherId).Rig!.DefaultScript=JsonFiles.Hex(originalScript.Id);
        JsonFiles.Write(Path.Combine(projectFolder,"project.json"),exported);
        var baseline=engine.PreviewObjects(projectFolder);var setupBefore=(Setup)baseline[setupId];var otherBefore=(Setup)baseline[otherId];
        var options=new ParticleAttachmentOptions {PartIndex=0,EmitterId=emitterId,Delay=0,Position=[0.1f,0.2f,0.3f],RotationDegrees=[0,45,0]};
        string manifest=Path.Combine(projectFolder,"project.json");var beforePreview=Engine.Hash(manifest);
        ParticleAttachments.Preview(source,projectFolder,setupId,options);
        Check(beforePreview==Engine.Hash(manifest),"Particle attachment preview leaves the manifest unchanged");
        ParticleAttachments.Attach(source,projectFolder,setupId,options);
        var first=ParticleAttachments.GetAttachments(source,projectFolder,setupId).Single();
        var after=engine.PreviewObjects(projectFolder);var setupAfter=(Setup)after[setupId];var privateScript=(PhysicsScript)after[setupAfter.DefaultScript];
        Check(setupAfter.DefaultScript.DataId!=originalScript.Id,"Target setup links a private particle script");
        Check(Engine.Pack((Setup)after[otherId]).SequenceEqual(Engine.Pack(otherBefore)),"Another setup sharing the base script remains unchanged");
        Check(SameSetupApartFromScript(setupBefore,setupAfter),"All target setup data apart from DefaultScript stays unchanged");
        Check(Engine.Pack((PhysicsScript)after[originalScript.Id]).SequenceEqual(originalScriptBytes),"Shared base script bytes stay unchanged");
        Check(privateScript.ScriptData.Count==originalScript.ScriptData.Count+1,"One guided particle creates exactly one additional script hook");
        Check(RemoveOwned(privateScript,[first.EmitterId]).SequenceEqual(originalScript.ScriptData.Select(PackEvent),ByteArrays.Instance),"Original hooks retain exact payload, time, and relative ordering");
        Check(privateScript.ScriptData.Zip(privateScript.ScriptData.Skip(1)).All(p=>p.First.StartTime<=p.Second.StartTime),"New particle hooks are inserted in chronological order");
        Check(PackEvent(privateScript.ScriptData[0]).SequenceEqual(PackEvent(originalScript.ScriptData[0])),"Existing equal-time hooks remain ahead of newly attached effects");
        var privateEmitter=(ParticleEmitter)after[first.EmitterRecordId];
        Check(first.EmitterRecordId!=emitterId&&first.EmitterId!=0,"Emitter definition is isolated and its runtime handle is nonzero");
        Check(first.EmitterId>=0x70000000&&first.EmitterId<0x80000000,"Managed runtime handles stay in the high signed-positive range outside auto-allocation");
        Check(privateEmitter.GfxObjId.DataId==0||after.ContainsKey(privateEmitter.GfxObjId),"Software particle mesh dependency is present");
        Check(privateEmitter.HwGfxObjId.DataId==0||after.ContainsKey(privateEmitter.HwGfxObjId),"Hardware particle mesh dependency is present");
        Check(originalEmitterBytes.SequenceEqual(Engine.Pack(engine.Read(emitterId))),"Source emitter bytes remain unchanged");

        options.AttachmentId=first.Id;
        ParticleAttachments.Attach(source,projectFolder,setupId,options);
        var repeated=ParticleAttachments.GetAttachments(source,projectFolder,setupId).Single();
        var repeatObjects=engine.PreviewObjects(projectFolder);var repeatScript=(PhysicsScript)repeatObjects[((Setup)repeatObjects[setupId]).DefaultScript];
        Check(repeatScript.ScriptData.Count==originalScript.ScriptData.Count+1,"Repeated Apply does not append duplicate emission hooks");
        Check(repeated.EmitterId==first.EmitterId&&repeated.EmitterRecordId==first.EmitterRecordId,"Same-template updates reuse the private emitter and runtime handle");

        ParticleAttachments.Attach(source,projectFolder,setupId,new ParticleAttachmentOptions {PartIndex=-1,EmitterId=0x3200000C,Delay=1});
        var two=ParticleAttachments.GetAttachments(source,projectFolder,setupId);var second=two.Single(a=>a.Id!=first.Id);
        var twoObjects=engine.PreviewObjects(projectFolder);var secondBefore=OwnedEvent((PhysicsScript)twoObjects[((Setup)twoObjects[setupId]).DefaultScript],second.EmitterId);
        Check(two.Count==2&&two.Select(a=>a.EmitterId).Distinct().Count()==2,"Multiple effects have separate ownership and runtime handles");
        Check(two.All(attachment=>attachment.EmitterId>=0x70000000&&attachment.EmitterId<0x80000000),"Repeated attachments allocate distinct managed handles in the safe high range");
        Check(secondBefore.Hook is CreateParticleHook whole&&whole.PartIndex==uint.MaxValue,"Whole-object attachment encodes the native -1 part sentinel");
        options.EmitterId=0x3200000B;options.Delay=0.25;options.Position=[0.4f,0.5f,0.6f];
        ParticleAttachments.Attach(source,projectFolder,setupId,options);
        var updated=ParticleAttachments.GetAttachments(source,projectFolder,setupId);var current=updated.Single(a=>a.Id==first.Id);
        var currentObjects=engine.PreviewObjects(projectFolder);var currentScript=(PhysicsScript)currentObjects[((Setup)currentObjects[setupId]).DefaultScript];
        Check(current.EmitterId==first.EmitterId&&current.Delay==0.25&&current.EmitterRecordId!=first.EmitterRecordId,"Updating one owned effect changes its emitter/timing while retaining its runtime identity");
        Check(PackEvent(OwnedEvent(currentScript,second.EmitterId)).SequenceEqual(PackEvent(secondBefore)),"Updating one attachment leaves another owned hook unchanged");
        Check(RemoveOwned(currentScript,updated.Select(a=>a.EmitterId)).SequenceEqual(originalScript.ScriptData.Select(PackEvent),ByteArrays.Instance),"Updates leave every original script hook untouched");

        string beforeInvalid=Engine.Hash(manifest);bool rejected=false;
        try{ParticleAttachments.Attach(source,projectFolder,setupId,new ParticleAttachmentOptions {PartIndex=originalSetup.Parts.Count,EmitterId=emitterId});}catch(InvalidDataException){rejected=true;}
        Check(rejected&&beforeInvalid==Engine.Hash(manifest),"Invalid target part is rejected without changing the manifest");
        var finalAttachments=ParticleAttachments.GetAttachments(source,projectFolder,setupId);
        var cloneMap=engine.Build(projectFolder,Path.Combine(folder,"clone-build"));
        using(var cloned=new Engine(Path.Combine(folder,"clone-build")))
        {
            var builtSetup=(Setup)cloned.Read(JsonFiles.Id(cloneMap[JsonFiles.Hex(setupId)]));var script=(PhysicsScript)cloned.Read(builtSetup.DefaultScript);
            Check(script.ScriptData.Count==originalScript.ScriptData.Count+finalAttachments.Count,"Clone DAT readback retains original and owned script events");
            Check(script.ScriptData.Where(d=>d.Hook is not CreateParticleHook).Select(PackEvent).SequenceEqual(originalScript.ScriptData.Where(d=>d.Hook is not CreateParticleHook).Select(PackEvent),ByteArrays.Instance),"Clone publishing preserves non-particle hooks and raw CallPES targets");
            foreach(var attachment in finalAttachments)
                Check(((CreateParticleHook)OwnedEvent(script,attachment.EmitterId).Hook).EmitterInfoId.DataId==JsonFiles.Id(cloneMap[JsonFiles.Hex(attachment.EmitterRecordId)]),"Clone publishing remaps the owned emitter definition");
        }
        engine.Build(projectFolder,Path.Combine(folder,"preserve-build"),true);
        using(var preserved=new Engine(Path.Combine(folder,"preserve-build")))
        {
            var built=(Setup)preserved.Read(setupId);var script=(PhysicsScript)preserved.Read(built.DefaultScript);
            Check(SameSetupApartFromScript(originalSetup,built),"Preserve-ID DAT changes only the target setup's DefaultScript bytes");
            Check(Engine.Pack((PhysicsScript)preserved.Read(originalScript.Id)).SequenceEqual(originalScriptBytes),"Preserve-ID DAT leaves the shared original script byte-identical");
            Check(script.ScriptData.Count==originalScript.ScriptData.Count+2,"Preserve-ID DAT can resolve the staged private script and emitter records");
        }
        ParticleAttachments.Remove(source,projectFolder,setupId,first.Id);
        var one=ParticleAttachments.GetAttachments(source,projectFolder,setupId);var oneObjects=engine.PreviewObjects(projectFolder);var oneScript=(PhysicsScript)oneObjects[((Setup)oneObjects[setupId]).DefaultScript];
        Check(one.Count==1&&one[0].Id==second.Id&&oneScript.ScriptData.Count==originalScript.ScriptData.Count+1,"Removing one effect removes only its owned emission hook");
        Check(PackEvent(OwnedEvent(oneScript,second.EmitterId)).SequenceEqual(PackEvent(secondBefore)),"Removing another effect preserves the remaining owned hook");
        ParticleAttachments.Remove(source,projectFolder,setupId,second.Id);
        var removed=engine.PreviewObjects(projectFolder);
        Check(ParticleAttachments.GetAttachments(source,projectFolder,setupId).Count==0&&((Setup)removed[setupId]).DefaultScript.DataId==originalScript.Id,"Removing the last effect restores the original default-script link");

        // A setup with no default script must not inherit arbitrary template hooks.
        var cleanFolder=Path.Combine(folder,"no-script-project");engine.Export(otherId,cleanFolder);
        ParticleAttachments.Attach(source,cleanFolder,otherId,new ParticleAttachmentOptions {PartIndex=-1,EmitterId=emitterId});
        var clean=engine.PreviewObjects(cleanFolder);var cleanScript=(PhysicsScript)clean[((Setup)clean[otherId]).DefaultScript];
        Check(cleanScript.ScriptData.Count==1&&cleanScript.ScriptData[0].Hook is CreateParticleHook,"No-script setup starts with only its owned particle hook");
        var cleanAttachment=ParticleAttachments.GetAttachments(source,cleanFolder,otherId).Single();ParticleAttachments.Remove(source,cleanFolder,otherId,cleanAttachment.Id);
        Check(((Setup)engine.PreviewObjects(cleanFolder)[otherId]).DefaultScript.DataId==0,"Removing the effect restores a no-script setup to zero");

        // Existing particle hooks also remain outside the guide's ownership.
        const uint particleSetupId=0x020001B3;var existingFolder=Path.Combine(folder,"existing-particles-project");engine.Export(particleSetupId,existingFolder);
        var existingBefore=engine.PreviewObjects(existingFolder);var old=(PhysicsScript)existingBefore[((Setup)existingBefore[particleSetupId]).DefaultScript];
        Check(old.Id==0x3300067A&&old.ScriptData.Select(d=>d.Hook).OfType<CreateParticleHook>().Count(h=>h.EmitterId==0)>=2,"Retail auto-allocation fixture has two zero-ID particle hooks");
        ParticleAttachments.Attach(source,existingFolder,particleSetupId,new ParticleAttachmentOptions {PartIndex=0,EmitterId=emitterId});
        var attached=ParticleAttachments.GetAttachments(source,existingFolder,particleSetupId).Single();
        var existingAfter=engine.PreviewObjects(existingFolder);var oldPlusNew=(PhysicsScript)existingAfter[((Setup)existingAfter[particleSetupId]).DefaultScript];
        Check(RemoveOwned(oldPlusNew,[attached.EmitterId]).SequenceEqual(old.ScriptData.Select(PackEvent),ByteArrays.Instance),"Existing particle and non-particle hooks remain byte-exact alongside the new effect");
        Check(attached.EmitterId>=0x70000000&&attached.EmitterId<0x80000000&&oldPlusNew.ScriptData.Select(d=>d.Hook).OfType<CreateParticleHook>().Count(h=>h.EmitterId==0)==old.ScriptData.Select(d=>d.Hook).OfType<CreateParticleHook>().Count(h=>h.EmitterId==0),"Owned handles avoid retail auto-allocated slots while original zero-ID hooks remain unchanged");
        Check(old.ScriptData.Select(d=>d.Hook).OfType<CreateParticleHook>().All(h=>h.EmitterId!=attached.EmitterId),"Owned runtime handle avoids existing particle handles");
        ParticleAttachments.Remove(source,existingFolder,particleSetupId,attached.Id);
        var restored=engine.PreviewObjects(existingFolder);var restoredScript=(PhysicsScript)restored[((Setup)restored[particleSetupId]).DefaultScript];
        Check(Engine.Pack(restoredScript).SequenceEqual(Engine.Pack(old)),"Removing a managed effect preserves all pre-existing particle hooks");
        var linkedProject=JsonFiles.Read<AssetProject>(Path.Combine(cleanFolder,"project.json"));
        linkedProject.Records.Single(rec=>JsonFiles.Id(rec.Id)==otherId).Rig!.DefaultScript="0x33000451";
        JsonFiles.Write(Path.Combine(cleanFolder,"project.json"),linkedProject);
        Check(!linkedProject.Records.Any(rec=>JsonFiles.Id(rec.Id)==0x33000453),"Linked handle-collision fixture is outside the exported project");
        ParticleAttachments.Attach(source,cleanFolder,otherId,new ParticleAttachmentOptions {PartIndex=0,EmitterId=emitterId});
        var linked=ParticleAttachments.GetAttachments(source,cleanFolder,otherId).Single();
        Check(linked.EmitterId!=1,"Runtime emitter handles avoid an unexported CallPES script's occupied handle");
        engine.PreviewObjects(cleanFolder);

        var collisionBase=new PhysicsScript {Id=0x3300FFFD,ScriptData=[new PhysicsScriptData {StartTime=0,Hook=new CreateParticleHook {EmitterId=1,EmitterInfoId=emitterId,PartIndex=0,Direction=AnimationHookDir.Forward,Offset=new Frame {Origin=System.Numerics.Vector3.Zero,Orientation=System.Numerics.Quaternion.Identity}}}]};
        var collisionRecord=new AssetRecord {GuidedParticleScript=new GuidedParticleScriptEdit {OwnerSetupId=otherId,Attachments=[new GuidedParticleAttachment {Id="collision",SetupId=otherId,PartIndex=0,EmitterId=1,EmitterRecordId=emitterId}]}};
        bool directCollisionRejected=false;try{ParticleAttachments.ApplyScript(collisionBase,collisionRecord);}catch(InvalidDataException){directCollisionRejected=true;}
        Check(directCollisionRejected,"Edited metadata cannot reuse a direct base-script emitter handle");
        foreach(var name in Engine.DatNames)Check(sourceHashes[name]==Engine.Hash(Path.Combine(source,name)),"Read-only source DAT unchanged: "+name);
        JsonFiles.Write(Path.Combine(folder,"particle-attachment-test-results.json"),new {Passed=true,Checks=results});return results;

        void Check(bool passed,string message){if(!passed)throw new InvalidDataException("Particle attachment test failed: "+message);results.Add(message);Console.WriteLine("PASS: "+message);}
    }
    private static bool SameSetupApartFromScript(Setup before,Setup after)
    {var copy=new Setup();copy.Unpack(new DatBinReader(Engine.Pack(after)));copy.DefaultScript=before.DefaultScript;return Engine.Pack(copy).SequenceEqual(Engine.Pack(before));}
    private static PhysicsScriptData OwnedEvent(PhysicsScript script,uint emitter)=>script.ScriptData.Single(d=>d.Hook is CreateParticleHook p&&p.EmitterId==emitter);
    private static IEnumerable<byte[]> RemoveOwned(PhysicsScript script,IEnumerable<uint> emitters)
    {var ids=emitters.ToHashSet();return script.ScriptData.Where(d=>d.Hook is not CreateParticleHook hook||!ids.Contains(hook.EmitterId)).Select(PackEvent);}
    private static byte[] PackEvent(PhysicsScriptData data)
    {var buffer=new byte[1024*1024];var writer=new DatBinWriter(buffer);data.Pack(writer);return buffer[..writer.Offset];}
    private sealed class ByteArrays:IEqualityComparer<byte[]>
    {public static readonly ByteArrays Instance=new();public bool Equals(byte[]? x,byte[]? y)=>x!=null&&y!=null&&x.SequenceEqual(y);public int GetHashCode(byte[] obj)=>0;}
}
