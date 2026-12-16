using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public RiderStartupScriptEdit? RiderStartupScript {get;set;}
    public RiderStartupEmitterEdit? RiderStartupEmitter {get;set;}
}
public sealed class RiderStartupScriptEdit
{
    public uint RiderSetupId {get;set;}
    public uint SourceScriptId {get;set;}
    public int RiderPartCount {get;set;}
    public float SpatialScale {get;set;}=1;
    public Dictionary<string,string> Emitters {get;set;}=[];
}
public sealed class RiderStartupEmitterEdit
{
    public uint RiderSetupId {get;set;}
    public uint SourceEmitterId {get;set;}
    public int RiderPartCount {get;set;}
    public float SpatialScale {get;set;}=1;
}

/// <summary>Source-proven native rider crowns/glows, separate from user-authored setup effects.</summary>
public static class RiderStartupEffects
{
    public static string? Prepare(Engine engine,AssetProject project,uint riderSetupId,int riderPartCount,float spatialScale,Func<uint,AssetRecord> template)
    {
        CheckScale(spatialScale);var rider=(Setup)engine.Read(riderSetupId);
        if(rider.Parts.Count!=riderPartCount||rider.DefaultScriptTable.DataId!=0)throw new InvalidDataException("A native rider startup script needs its exact body prefix and no inherited script-table routing.");
        uint sourceId=rider.DefaultScript;if(sourceId==0)return null;
        var old=project.Records.FirstOrDefault(r=>r.RiderStartupScript is { } m&&m.RiderSetupId==riderSetupId&&m.SourceScriptId==sourceId&&m.RiderPartCount==riderPartCount&&m.SpatialScale==spatialScale&&r.GuidedParticleScript==null);
        if(old!=null)return old.Id;
        var source=(PhysicsScript)engine.Read(sourceId);CheckNativeScript(source,riderPartCount);
        var marker=new RiderStartupScriptEdit{RiderSetupId=riderSetupId,SourceScriptId=sourceId,RiderPartCount=riderPartCount,SpatialScale=spatialScale};
        foreach(var id in source.ScriptData.Select(d=>((CreateParticleHook)d.Hook).EmitterInfoId.DataId).Distinct())
        {
            var existing=project.Records.FirstOrDefault(r=>r.RiderStartupEmitter is { } m&&m.RiderSetupId==riderSetupId&&m.SourceEmitterId==id&&m.SpatialScale==spatialScale&&m.RiderPartCount==riderPartCount);
            if(existing==null){existing=template(id);existing.RiderStartupEmitter=new(){RiderSetupId=riderSetupId,SourceEmitterId=id,RiderPartCount=riderPartCount,SpatialScale=spatialScale};}
            marker.Emitters[JsonFiles.Hex(id)]=existing.Id;
        }
        var record=template(sourceId);record.RiderStartupScript=marker;return record.Id;
    }
    public static bool IsRiderStartupOnly(AssetRecord root,AssetProject project)
    {
        if(root.SetupParticles!=null||root.GeneratedTopology==null||root.Rig==null)return false;
        uint id=JsonFiles.Id(root.Rig.DefaultScript);if(id==0)return true;
        var script=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==id);
        return script?.RiderStartupScript is { } marker&&script.GuidedParticleScript==null&&marker.RiderSetupId==root.GeneratedTopology.RiderSetupId;
    }
    public static void ApplyRecordEdits(DBObj obj,AssetRecord record,Engine engine)
    {
        if(record.RiderStartupEmitter is { } emitter)
        {
            if(obj is not ParticleEmitter particle||record.SourceId!=JsonFiles.Hex(emitter.SourceEmitterId))throw new InvalidDataException("Native rider emitter metadata has the wrong source record.");
            var expected=ExpectedEmitter(engine,emitter);expected.Id=particle.Id;particle.Unpack(new DatBinReader(Engine.Pack(expected)));
        }
        if(record.RiderStartupScript is { } script)
        {
            if(obj is not PhysicsScript actual||record.SourceId!=JsonFiles.Hex(script.SourceScriptId))throw new InvalidDataException("Native rider script metadata has the wrong source record.");
            var expected=ExpectedScript(engine,script);expected.Id=actual.Id;actual.ScriptData.Clear();actual.Unpack(new DatBinReader(Engine.Pack(expected)));
        }
    }
    public static DBObj? ValidationBaseline(Engine engine,AssetRecord? record,DBObj? original)
        =>record?.RiderStartupEmitter is { } marker?ExpectedEmitter(engine,marker):original;

    public static void ValidateSetup(AssetRecord root,AssetProject project,IReadOnlyDictionary<uint,DBObj> objects,Engine engine)
    {
        var topology=root.GeneratedTopology??throw new InvalidDataException("Missing native rider topology.");
        var source=(Setup)engine.Read(topology.RiderSetupId);int prefix=MountAssets.RiderPartCount(topology);
        uint scriptId=JsonFiles.Id(root.Rig!.DefaultScript);
        if(scriptId==0){if(source.DefaultScript.DataId!=0)throw new InvalidDataException("A mounted body lost its native startup appearance effects.");return;}
        var record=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==scriptId)??throw new InvalidDataException("A mount startup script must be a private project record.");
        if(record.RiderStartupScript is not { } marker)
        {
            if(source.DefaultScript.DataId!=0||root.SetupParticles?.ScriptId!=record.Id||JsonFiles.Id(root.SetupParticles.OriginalScriptId)!=0||record.GuidedParticleScript?.OwnerSetupId!=JsonFiles.Id(root.Id)||!record.GuidedParticleScript.ClearTemplate)
                throw new InvalidDataException("The mount startup script is neither its source-proven body effects nor its owned guided effect.");
            return;
        }
        if(marker.RiderSetupId!=topology.RiderSetupId||marker.RiderPartCount!=prefix||marker.SourceScriptId!=source.DefaultScript.DataId||source.Parts.Count!=prefix)
            throw new InvalidDataException("Native startup effects must belong to this exact rider body and prefix.");
        float ratio=root.Setup!.DefaultScales[0][0]/(source.DefaultScale.Count>0?source.DefaultScale[0].X:1);
        if(Math.Abs(ratio-marker.SpatialScale)>.00001f)throw new InvalidDataException("Native rider effect scale differs from the rider's actual uniform scale.");
        if(!objects.TryGetValue(scriptId,out var obj)||obj is not PhysicsScript actual)throw new InvalidDataException("The native rider startup script is missing.");
        var expected=ExpectedScript(engine,marker);expected.Id=actual.Id;
        if(record.GuidedParticleScript!=null)
        {
            if(record.GuidedParticleScript.OwnerSetupId!=JsonFiles.Id(root.Id)||record.GuidedParticleScript.ClearTemplate||root.SetupParticles?.ScriptId!=record.Id)
                throw new InvalidDataException("Additional rider effects must retain their native startup baseline and owned setup binding.");
            var prefixScript=Copy(actual);prefixScript.ScriptData=prefixScript.ScriptData.Take(expected.ScriptData.Count).ToList();
            if(!Engine.Pack(prefixScript).SequenceEqual(Engine.Pack(expected)))throw new InvalidDataException("Managed effects changed a native rider startup hook.");
        }
        else if(!Engine.Pack(actual).SequenceEqual(Engine.Pack(expected)))throw new InvalidDataException("Native rider startup hooks differ from their source-proven scaled copy.");
        foreach(var mapping in marker.Emitters)
        {
            uint id=JsonFiles.Id(mapping.Value);var emitterRecord=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==id);
            if(emitterRecord?.RiderStartupEmitter is not { } em||em.RiderSetupId!=marker.RiderSetupId||em.SourceEmitterId!=JsonFiles.Id(mapping.Key)||em.RiderPartCount!=prefix||em.SpatialScale!=marker.SpatialScale||!objects.ContainsKey(id))
                throw new InvalidDataException("A native body effect lost its source-proven private emitter.");
            if(objects[id] is not ParticleEmitter actualEmitter)throw new InvalidDataException("A native body effect references the wrong record type.");
            var expectedEmitter=ExpectedEmitter(engine,em);expectedEmitter.Id=actualEmitter.Id;
            if(!Engine.Pack(actualEmitter).SequenceEqual(Engine.Pack(expectedEmitter)))throw new InvalidDataException("A source-proven native rider emitter was changed. Attach a separate custom effect to customize the mounted setup while retaining its native body effects.");
        }
    }
    private static PhysicsScript ExpectedScript(Engine engine,RiderStartupScriptEdit marker)
    {
        CheckScale(marker.SpatialScale);var body=(Setup)engine.Read(marker.RiderSetupId);
        if(body.Parts.Count!=marker.RiderPartCount||body.DefaultScript.DataId!=marker.SourceScriptId)throw new InvalidDataException("Native body script provenance does not match the original DAT.");
        var result=Copy((PhysicsScript)engine.Read(marker.SourceScriptId));CheckNativeScript(result,marker.RiderPartCount);
        foreach(var item in result.ScriptData)
        {
            var hook=(CreateParticleHook)item.Hook;string source=JsonFiles.Hex(hook.EmitterInfoId);
            if(!marker.Emitters.TryGetValue(source,out var target)||JsonFiles.Id(target)>>24!=0x32)throw new InvalidDataException("A native startup hook has no private emitter mapping.");
            hook.EmitterInfoId=JsonFiles.Id(target);hook.Offset.Origin*=marker.SpatialScale;
        }
        return result;
    }
    private static ParticleEmitter ExpectedEmitter(Engine engine,RiderStartupEmitterEdit marker)
    {
        CheckScale(marker.SpatialScale);var body=(Setup)engine.Read(marker.RiderSetupId);
        if(body.Parts.Count!=marker.RiderPartCount||body.DefaultScript.DataId==0)throw new InvalidDataException("Native emitter provenance does not match a rider body.");
        var script=(PhysicsScript)engine.Read(body.DefaultScript);CheckNativeScript(script,marker.RiderPartCount);
        if(!script.ScriptData.Any(d=>((CreateParticleHook)d.Hook).EmitterInfoId.DataId==marker.SourceEmitterId))throw new InvalidDataException("This emitter is not referenced by the native rider body script.");
        var p=ParticleEditing.Copy((ParticleEmitter)engine.Read(marker.SourceEmitterId));float scale=marker.SpatialScale;
        if((int)p.ParticleType is <1 or >4)throw new InvalidDataException("This native body emitter has an unreviewed spatial motion mode.");
        p.MinOffset*=scale;p.MaxOffset*=scale;p.StartScale*=scale;p.FinalScale*=scale;p.ScaleRand*=scale;
        if((int)p.ParticleType>=2)p.A*=scale;
        if((int)p.ParticleType>=3)p.B*=scale;
        // Type4 C is angular rotation; lifetime, rates, opacity and angular quantities retain native values.
        ParticleEditing.Validate(p,p);return p;
    }
    private static void CheckNativeScript(PhysicsScript script,int count)
    {
        if(script.ScriptData.Count is <1 or >128||script.ScriptData.Any(d=>d.StartTime!=0||d.Hook is not CreateParticleHook h||h.PartIndex>=count||h.EmitterId!=0))
            throw new InvalidDataException("The native rider startup script contains an unreviewed hook, part binding, time or shared runtime handle.");
    }
    private static void CheckScale(float scale){if(!float.IsFinite(scale)||scale<=0||scale>100)throw new InvalidDataException("Invalid native rider effect scale.");}
    private static PhysicsScript Copy(PhysicsScript source){var copy=new PhysicsScript();copy.Unpack(new DatBinReader(Engine.Pack(source)));return copy;}
}
