using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ParticleTests
{
    public static IReadOnlyList<string> Run(Engine engine,string folder)
    {
        Directory.CreateDirectory(folder);var passed=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Particle test failed: "+label);passed.Add(label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(InvalidDataException){rejected=true;}Check(rejected,label);}
        var ids=engine.Dats.Portal.GetAllIdsOfType<ParticleEmitter>().ToArray();
        Check(ids.Length>0,"Retail emitter catalog is available");
        int scanned=0;
        foreach(uint id in ids)
        {
            var original=engine.Dats.Get<ParticleEmitter>(id)!;var copy=ParticleEditing.Copy(original);var record=new AssetRecord();
            ParticleEditing.Export(copy,record);
            var json=System.Text.Json.JsonSerializer.Serialize(record,JsonFiles.Options);
            record=System.Text.Json.JsonSerializer.Deserialize<AssetRecord>(json,JsonFiles.Options)!;
            ParticleEditing.Apply(copy,record);ParticleEditing.Validate(copy,original);
            if(!Engine.Pack(copy).SequenceEqual(Engine.Pack(original)))throw new InvalidDataException($"Emitter {id:X8} JSON round trip changed its binary data.");
            scanned++;
        }
        passed.Add($"All {scanned:N0} retail emitters retain exact binary data through specialist JSON export/import");
        var source=engine.Dats.Get<ParticleEmitter>(ids[0])!;var edited=ParticleEditing.Copy(source);var editRecord=new AssetRecord();ParticleEditing.Export(edited,editRecord);
        var edit=editRecord.Particle!;edit.Birthrate=0.125;edit.MaxParticles=64;edit.InitialParticles=4;edit.TotalParticles=128;edit.TotalSeconds=8;
        edit.Lifespan=1.75;edit.LifespanRand=0.2;edit.StartScale=0.3f;edit.FinalScale=0.6f;edit.StartTrans=0.25f;edit.FinalTrans=0.9f;edit.IsParentLocal=!source.IsParentLocal;
        ParticleEditing.Apply(edited,editRecord);var reread=ParticleEditing.Copy(edited);
        Check(reread.Birthrate==0.125&&reread.MaxParticles==64&&reread.Lifespan==1.75&&reread.FinalTrans==0.9f,"Emitter timing/count/lifetime/scale/transparency edits survive binary serialization");
        Check(reread.Unknown==source.Unknown&&reread.IsParentLocal!=source.IsParentLocal,"Unknown data stays preserved and parent-local editing works");
        var invalid=new AssetRecord();ParticleEditing.Export(source,invalid);invalid.Particle!.Birthrate=double.NaN;
        Reject(()=>ParticleEditing.Apply(ParticleEditing.Copy(source),invalid),"Nonfinite emission intervals are rejected");
        invalid.Particle.Birthrate=source.Birthrate;invalid.Particle.MinA=5;invalid.Particle.MaxA=1;
        Reject(()=>ParticleEditing.Apply(ParticleEditing.Copy(source),invalid),"New reversed motion ranges are rejected");
        invalid.Particle.MinA=source.MinA;invalid.Particle.MaxA=source.MaxA;invalid.Particle.GfxObjId="0x02000001";
        Reject(()=>ParticleEditing.Apply(ParticleEditing.Copy(source),invalid),"Wrong-type emitter mesh references are rejected");
        var map=new Dictionary<uint,uint>();if(source.GfxObjId.DataId!=0)map[source.GfxObjId]=0x0100FFFE;
        if(source.HwGfxObjId.DataId!=0)map[source.HwGfxObjId]=0x0100FFFD;
        var remapped=ParticleEditing.Copy(source);ParticleEditing.Remap(remapped,map);
        Check(remapped.GfxObjId.DataId==map.GetValueOrDefault(source.GfxObjId,source.GfxObjId)&&remapped.HwGfxObjId.DataId==map.GetValueOrDefault(source.HwGfxObjId,source.HwGfxObjId),"Both particle mesh references remap with cloned dependencies");

        var scriptId=engine.Dats.Portal.GetAllIdsOfType<PhysicsScript>().First(id=>engine.Dats.Get<PhysicsScript>(id)!.ScriptData.Any(s=>s.Hook is CreateParticleHook));
        var script=engine.Dats.Get<PhysicsScript>(scriptId)!;var originalScript=Engine.Pack(script);var scriptRecord=new AssetRecord();ParticleEditing.Export(script,scriptRecord);
        var scriptCopy=new PhysicsScript();scriptCopy.Unpack(new DatBinReader(originalScript));ParticleEditing.Apply(scriptCopy,scriptRecord);
        Check(Engine.Pack(scriptCopy).SequenceEqual(originalScript),"Particle hook specialist edits preserve unrelated script hooks and exact source ordering");
        var first=scriptRecord.ParticleScript!.Events[0];first.StartTime+=0.125;first.EmitterInfoId=JsonFiles.Hex(source.Id);
        ParticleEditing.Apply(scriptCopy,scriptRecord);
        Check(((CreateParticleHook)scriptCopy.ScriptData[first.SourceEvent].Hook).EmitterInfoId.DataId==source.Id&&scriptCopy.ScriptData[first.SourceEvent].StartTime==first.StartTime,"Particle script timing and emitter assignments are editable");
        var emitterMap=new Dictionary<uint,uint>{{source.Id,0x3200FFFE}};ParticleEditing.Remap(scriptCopy,emitterMap);
        Check(((CreateParticleHook)scriptCopy.ScriptData[first.SourceEvent].Hook).EmitterInfoId.DataId==0x3200FFFE,"FX scripts remap emitter references");
        var appendedCount=scriptCopy.ScriptData.Count;
        scriptRecord.ParticleScript.Events=[new ParticleScriptEventEdit {SourceEvent=-1,StartTime=3,EmitterInfoId=JsonFiles.Hex(source.Id),Offset=new TransformEdit()}];
        ParticleEditing.Apply(scriptCopy,scriptRecord);Check(scriptCopy.ScriptData.Count==appendedCount+1&&scriptCopy.ScriptData.Last().Hook is CreateParticleHook,"New CreateParticle script hooks can be appended explicitly");
        var tableId=engine.Dats.Portal.GetAllIdsOfType<PhysicsScriptTable>().First();var table=engine.Dats.Get<PhysicsScriptTable>(tableId)!;
        var tableCopy=new PhysicsScriptTable();tableCopy.Unpack(new DatBinReader(Engine.Pack(table)));var tableRecord=new AssetRecord();ParticleEditing.Export(tableCopy,tableRecord);ParticleEditing.Apply(tableCopy,tableRecord);
        Check(Engine.Pack(tableCopy).SequenceEqual(Engine.Pack(table)),"FX script routing/modifier tables round trip without losing entries");
        Check(ParticleEditing.OwnedDependencies(script).Where(id=>id!=0).All(id=>(id>>24)==0x32),"Script export discovers its particle emitter dependencies");
        JsonFiles.Write(Path.Combine(folder,"particle-test-results.json"),new{Passed=true,Checks=passed,Limits="Preview is approximate, bounded to600 live sprites, and does not execute client physics hooks. No in-game rendering test is implied."});
        return passed;
    }
}

