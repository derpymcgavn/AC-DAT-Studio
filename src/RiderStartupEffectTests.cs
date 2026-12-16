using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class RiderStartupEffectTests
{
    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("Choose a new native rider-effect test folder.");
        Directory.CreateDirectory(folder);var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidDataException(label);checks.Add(label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(InvalidDataException){rejected=true;}Check(rejected,label);}
        using var engine=new Engine(source);var hashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        var bodies=MountRiderBodies.Read(engine);var project=new AssetProject();var used=new HashSet<uint>();
        AssetRecord Template(uint id)
        {
            uint next=(id&0xff000000)|0xffff;while(used.Contains(next)||engine.Dats.Portal.Tree.HasFile(next))next--;used.Add(next);
            if(!engine.Dats.Portal.TryGetFileBytes(id,out var raw))throw new InvalidDataException("Missing native test source.");
            string relative=$"{next:X8}.bin",file=Path.Combine(folder,relative);File.WriteAllBytes(file,raw);
            var record=new AssetRecord{Id=JsonFiles.Hex(next),SourceId=JsonFiles.Hex(id),Kind=engine.Read(id).GetType().Name,Binary=relative,BinaryHash=Engine.Hash(file)};project.Records.Add(record);return record;
        }
        Dictionary<uint,DBObj> Materialize()
        {
            var result=new Dictionary<uint,DBObj>();
            foreach(var record in project.Records)
            {
                var value=engine.Read(JsonFiles.Id(record.SourceId!));var copy=(DBObj)Activator.CreateInstance(value.GetType())!;copy.Unpack(new DatBinReader(Engine.Pack(value)));copy.Id=JsonFiles.Id(record.Id);
                RiderStartupEffects.ApplyRecordEdits(copy,record,engine);result[copy.Id]=copy;
            }
            return result;
        }
        int nativeBodies=0,plainBodies=0;bool sawScaledLegacyRange=false,tamperChecked=false;
        foreach(var body in bodies)
        foreach(float scale in new[]{.75f,1.3f})
        {
            string? id=RiderStartupEffects.Prepare(engine,project,body.SetupId,body.PartCount,scale,Template);
            var root=new AssetRecord{Id="0x0200ABCD",Kind=nameof(Setup),GeneratedTopology=new(){RiderSetupId=body.SetupId,RiderPartCount=body.PartCount},Setup=new(){DefaultScales=Enumerable.Range(0,body.PartCount).Select(_=>new[]{scale,scale,scale}).ToList()},Rig=new(){DefaultScript=id??"0x00000000"}};
            if(body.DefaultScriptId==0)
            {
                plainBodies++;Check(id==null,body.Key+": a body with no native crown/flame gets no invented effect");continue;
            }
            nativeBodies++;Check(id!=null,body.Key+": its native body script is retained privately");
            int count=project.Records.Count;Check(RiderStartupEffects.Prepare(engine,project,body.SetupId,body.PartCount,scale,Template)==id&&project.Records.Count==count,body.Key+": repeated preparation reuses the same source body/scale graph");
            var objects=Materialize();RiderStartupEffects.ValidateSetup(root,project,objects,engine);
            Check(RiderStartupEffects.IsRiderStartupOnly(root,project),body.Key+": native-only effects remain eligible for color variants");
            var script=(PhysicsScript)objects[JsonFiles.Id(id!)];var original=(PhysicsScript)engine.Read(body.DefaultScriptId);
            Check(script.ScriptData.Count==original.ScriptData.Count&&script.ScriptData.Zip(original.ScriptData).All(p=>p.First.StartTime==p.Second.StartTime&&((CreateParticleHook)p.First.Hook).PartIndex==((CreateParticleHook)p.Second.Hook).PartIndex&&((CreateParticleHook)p.First.Hook).EmitterId==0&&((CreateParticleHook)p.First.Hook).Offset.Origin==((CreateParticleHook)p.Second.Hook).Offset.Origin*scale),body.Key+": native hook timing/body anchors/auto handles and scaled offsets are exact");
            var marker=project.Records.Single(r=>r.Id==id).RiderStartupScript!;
            if(!tamperChecked)
            {
                var emitter=(ParticleEmitter)objects[JsonFiles.Id(marker.Emitters.First().Value)];float oldScale=emitter.StartScale;emitter.StartScale+=.125f;
                Reject(()=>RiderStartupEffects.ValidateSetup(root,project,objects,engine),"Changing an actual source-proven native emitter cannot masquerade as a native-only color baseline");emitter.StartScale=oldScale;tamperChecked=true;
            }
            foreach(var map in marker.Emitters)
            {
                var emitter=(ParticleEmitter)objects[JsonFiles.Id(map.Value)];var baseline=(ParticleEmitter)engine.Read(JsonFiles.Id(map.Key));
                Check(emitter.StartScale==baseline.StartScale*scale&&emitter.FinalScale==baseline.FinalScale*scale&&emitter.ScaleRand==baseline.ScaleRand*scale&&emitter.MinOffset==baseline.MinOffset*scale&&emitter.MaxOffset==baseline.MaxOffset*scale,body.Key+": sprite sizes and spawn distances follow the actual rider scale");
                Check(emitter.Birthrate==baseline.Birthrate&&emitter.TotalParticles==baseline.TotalParticles&&emitter.Lifespan==baseline.Lifespan&&emitter.StartTrans==baseline.StartTrans&&emitter.FinalTrans==baseline.FinalTrans&&emitter.C==baseline.C,body.Key+": lifetime/rates/opacity and angular C stay native");
                Check(emitter.A==((int)baseline.ParticleType>=2?baseline.A*scale:baseline.A)&&emitter.B==((int)baseline.ParticleType>=3?baseline.B*scale:baseline.B),body.Key+": reviewed linear velocity/acceleration scale without scaling angular motion");
                if(baseline.MinOffset>baseline.MaxOffset)
                {
                    sawScaledLegacyRange=true;
                    ParticleEditing.Validate(emitter,RiderStartupEffects.ValidationBaseline(engine,project.Records.Single(r=>r.Id==map.Value),baseline));
                    Check(emitter.MinOffset>emitter.MaxOffset,body.Key+": historical native inverted offset range is preserved as a source-proven scaled range");
                }
            }
            string saved=root.Rig.DefaultScript;root.Rig.DefaultScript="0x00000000";Reject(()=>RiderStartupEffects.ValidateSetup(root,project,objects,engine),body.Key+": silently stripping a native crown/glow is rejected");root.Rig.DefaultScript=saved;
            root.Setup.DefaultScales[0][0]*=1.1f;Reject(()=>RiderStartupEffects.ValidateSetup(root,project,objects,engine),body.Key+": a mismatched rider/effect scale is rejected");root.Setup.DefaultScales[0][0]=scale;
        }
        var all=Materialize();var sourceIds=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id),r=>JsonFiles.Id(r.SourceId!));engine.ValidateRecords(all,sourceIds,project);
        Check(nativeBodies>0&&plainBodies>0&&sawScaledLegacyRange,"Actual28-body fixture exercises both native effects and no-effect styles, including the legacy native range");
        Check(hashes.All(p=>p.Value==Engine.Hash(Path.Combine(source,p.Key))),"All four original DATs remain unchanged by private rider effect preparation");
        JsonFiles.Write(Path.Combine(folder,"native-rider-effect-results.json"),new{Passed=true,Checks=checks,Bodies=bodies.Count,NativeBodyScaleCases=nativeBodies,NoEffectBodyScaleCases=plainBodies,PrivateRecords=project.Records.Count});return checks;
    }
}
