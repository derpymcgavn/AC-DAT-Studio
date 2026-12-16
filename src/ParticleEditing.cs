using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public ParticleEdit? Particle { get; set; }
    public ParticleScriptEdit? ParticleScript { get; set; }
    public ParticleScriptTableEdit? ParticleScriptTable { get; set; }
    public string? ParticleDocumentHash { get; set; }
}

public sealed class ParticleEdit
{
    public int EmitterType { get; set; }
    public int ParticleType { get; set; }
    public string GfxObjId { get; set; } = "0x00000000";
    public string HwGfxObjId { get; set; } = "0x00000000";
    // AC stores a birth interval, despite its Birthrate field name.
    public double Birthrate { get; set; }
    public int MaxParticles { get; set; }
    public int InitialParticles { get; set; }
    public int TotalParticles { get; set; }
    public double TotalSeconds { get; set; }
    public double Lifespan { get; set; }
    public double LifespanRand { get; set; }
    public float[] OffsetDir { get; set; } = [0, 0, 1];
    public float MinOffset { get; set; }
    public float MaxOffset { get; set; }
    public float[] A { get; set; } = [0, 0, 0];
    public float MinA { get; set; }
    public float MaxA { get; set; }
    public float[] B { get; set; } = [0, 0, 0];
    public float MinB { get; set; }
    public float MaxB { get; set; }
    public float[] C { get; set; } = [0, 0, 0];
    public float MinC { get; set; }
    public float MaxC { get; set; }
    public float StartScale { get; set; }
    public float FinalScale { get; set; }
    public float ScaleRand { get; set; }
    public float StartTrans { get; set; }
    public float FinalTrans { get; set; }
    public float TransRand { get; set; }
    public bool IsParentLocal { get; set; }
}
public sealed class ParticleScriptEventEdit
{
    // Original event index. Existing non-particle hooks stay untouched.
    // -1 appends a new CreateParticle event without replacing an existing hook.
    public int SourceEvent { get; set; } = -1;
    public double StartTime { get; set; }
    public string EmitterInfoId { get; set; } = "0x32000000";
    public uint PartIndex { get; set; }
    public uint EmitterId { get; set; }
    public TransformEdit Offset { get; set; } = new();
}
public sealed class ParticleScriptEdit
{
    public List<ParticleScriptEventEdit> Events { get; set; } = [];
}
public sealed class ParticleScriptRouteEdit
{
    public uint PlayScript { get; set; }
    public List<ParticleScriptChoiceEdit> Scripts { get; set; } = [];
}
public sealed class ParticleScriptChoiceEdit
{
    public float Mod { get; set; }
    public string ScriptId { get; set; } = "0x33000000";
}
public sealed class ParticleScriptTableEdit
{
    public List<ParticleScriptRouteEdit> Routes { get; set; } = [];
}

public static class ParticleEditing
{
    public static void Export(DBObj obj, AssetRecord record)
    {
        if (obj is ParticleEmitter p)
            record.Particle = new ParticleEdit
            {
                EmitterType=(int)p.EmitterType,ParticleType=(int)p.ParticleType,GfxObjId=JsonFiles.Hex(p.GfxObjId),HwGfxObjId=JsonFiles.Hex(p.HwGfxObjId),
                Birthrate=p.Birthrate,MaxParticles=p.MaxParticles,InitialParticles=p.InitialParticles,TotalParticles=p.TotalParticles,TotalSeconds=p.TotalSeconds,
                Lifespan=p.Lifespan,LifespanRand=p.LifespanRand,OffsetDir=V(p.OffsetDir),MinOffset=p.MinOffset,MaxOffset=p.MaxOffset,
                A=V(p.A),MinA=p.MinA,MaxA=p.MaxA,B=V(p.B),MinB=p.MinB,MaxB=p.MaxB,C=V(p.C),MinC=p.MinC,MaxC=p.MaxC,
                StartScale=p.StartScale,FinalScale=p.FinalScale,ScaleRand=p.ScaleRand,StartTrans=p.StartTrans,FinalTrans=p.FinalTrans,TransRand=p.TransRand,IsParentLocal=p.IsParentLocal
            };
        if (obj is PhysicsScript script)
            record.ParticleScript = new ParticleScriptEdit { Events=script.ScriptData.Select((item,index)=>(item,index)).Where(pair=>pair.item.Hook is CreateParticleHook).Select(pair=>
            {
                var hook=(CreateParticleHook)pair.item.Hook;
                return new ParticleScriptEventEdit { SourceEvent=pair.index,StartTime=pair.item.StartTime,EmitterInfoId=JsonFiles.Hex(hook.EmitterInfoId),PartIndex=hook.PartIndex,EmitterId=hook.EmitterId,Offset=new TransformEdit { Position=V(hook.Offset.Origin),Rotation=[hook.Offset.Orientation.X,hook.Offset.Orientation.Y,hook.Offset.Orientation.Z,hook.Offset.Orientation.W] } };
            }).ToList() };
        if (obj is PhysicsScriptTable table)
            record.ParticleScriptTable = new ParticleScriptTableEdit { Routes=table.ScriptTable.Select(pair=>new ParticleScriptRouteEdit { PlayScript=(uint)pair.Key,Scripts=pair.Value.Scripts.Select(s=>new ParticleScriptChoiceEdit { Mod=s.Mod,ScriptId=JsonFiles.Hex(s.ScriptId) }).ToList() }).ToList() };
    }

    public static void Apply(DBObj obj, AssetRecord record)
    {
        if (obj is ParticleEmitter p && record.Particle is { } edit)
        {
            var candidate=Copy(p);
            candidate.EmitterType=(EmitterType)edit.EmitterType;candidate.ParticleType=(ParticleType)edit.ParticleType;
            candidate.GfxObjId=Id(edit.GfxObjId,1,true);candidate.HwGfxObjId=Id(edit.HwGfxObjId,1,true);
            candidate.Birthrate=edit.Birthrate;candidate.MaxParticles=edit.MaxParticles;candidate.InitialParticles=edit.InitialParticles;candidate.TotalParticles=edit.TotalParticles;candidate.TotalSeconds=edit.TotalSeconds;
            candidate.Lifespan=edit.Lifespan;candidate.LifespanRand=edit.LifespanRand;candidate.OffsetDir=Vector(edit.OffsetDir);candidate.MinOffset=edit.MinOffset;candidate.MaxOffset=edit.MaxOffset;
            candidate.A=Vector(edit.A);candidate.MinA=edit.MinA;candidate.MaxA=edit.MaxA;candidate.B=Vector(edit.B);candidate.MinB=edit.MinB;candidate.MaxB=edit.MaxB;candidate.C=Vector(edit.C);candidate.MinC=edit.MinC;candidate.MaxC=edit.MaxC;
            candidate.StartScale=edit.StartScale;candidate.FinalScale=edit.FinalScale;candidate.ScaleRand=edit.ScaleRand;candidate.StartTrans=edit.StartTrans;candidate.FinalTrans=edit.FinalTrans;candidate.TransRand=edit.TransRand;candidate.IsParentLocal=edit.IsParentLocal;
            Validate(candidate,p);
            // Retain unknown header/data fields verbatim. Commit only after every edit validates.
            p.EmitterType=candidate.EmitterType;p.ParticleType=candidate.ParticleType;p.GfxObjId=candidate.GfxObjId;p.HwGfxObjId=candidate.HwGfxObjId;
            p.Birthrate=candidate.Birthrate;p.MaxParticles=candidate.MaxParticles;p.InitialParticles=candidate.InitialParticles;p.TotalParticles=candidate.TotalParticles;p.TotalSeconds=candidate.TotalSeconds;
            p.Lifespan=candidate.Lifespan;p.LifespanRand=candidate.LifespanRand;p.OffsetDir=candidate.OffsetDir;p.MinOffset=candidate.MinOffset;p.MaxOffset=candidate.MaxOffset;
            p.A=candidate.A;p.MinA=candidate.MinA;p.MaxA=candidate.MaxA;p.B=candidate.B;p.MinB=candidate.MinB;p.MaxB=candidate.MaxB;p.C=candidate.C;p.MinC=candidate.MinC;p.MaxC=candidate.MaxC;
            p.StartScale=candidate.StartScale;p.FinalScale=candidate.FinalScale;p.ScaleRand=candidate.ScaleRand;p.StartTrans=candidate.StartTrans;p.FinalTrans=candidate.FinalTrans;p.TransRand=candidate.TransRand;p.IsParentLocal=candidate.IsParentLocal;
        }
        if (obj is PhysicsScript script && record.ParticleScript is { } scriptEdit)
        {
            var used=new HashSet<int>();
            foreach(var item in scriptEdit.Events)
            {
                if(!double.IsFinite(item.StartTime)||item.StartTime<0)throw new InvalidDataException("Particle script start times must be finite and nonnegative.");
                if(item.SourceEvent< -1||item.SourceEvent>=script.ScriptData.Count)throw new InvalidDataException("Invalid particle script SourceEvent.");
                if(item.SourceEvent>=0&&!used.Add(item.SourceEvent))throw new InvalidDataException("Duplicate particle script SourceEvent.");
                var offset=Transform(item.Offset);
                var emitter=Id(item.EmitterInfoId,0x32,false);
                if(item.SourceEvent== -1)
                    script.ScriptData.Add(new PhysicsScriptData {StartTime=item.StartTime,Hook=new CreateParticleHook {EmitterInfoId=emitter,PartIndex=item.PartIndex,EmitterId=item.EmitterId,Offset=offset,Direction=AnimationHookDir.Forward}});
                else
                {
                    if(script.ScriptData[item.SourceEvent].Hook is not CreateParticleHook hook)throw new InvalidDataException("SourceEvent must identify an existing CreateParticle hook.");
                    script.ScriptData[item.SourceEvent].StartTime=item.StartTime;hook.EmitterInfoId=emitter;hook.PartIndex=item.PartIndex;hook.EmitterId=item.EmitterId;hook.Offset=offset;
                }
            }
            // Events are deliberately not sorted: source ordering of same-time hooks matters.
        }
        if(obj is PhysicsScriptTable table && record.ParticleScriptTable is { } routing)
        {
            var replacement=new Dictionary<PlayScript,PhysicsScriptTableData>();
            foreach(var row in routing.Routes)
            {
                var scripts=new List<ScriptAndModData>();
                foreach(var choice in row.Scripts)
                {
                    if(!float.IsFinite(choice.Mod))throw new InvalidDataException("Script modifiers must be finite.");
                    scripts.Add(new ScriptAndModData {Mod=choice.Mod,ScriptId=Id(choice.ScriptId,0x33,false)});
                }
                if(!replacement.TryAdd((PlayScript)row.PlayScript,new PhysicsScriptTableData {Scripts=scripts}))throw new InvalidDataException("Duplicate PlayScript route.");
            }
            table.ScriptTable=replacement;
        }
    }

    public static void Validate(DBObj obj, DBObj? original=null)
    {
        if(obj is not ParticleEmitter p)return;
        var old=original as ParticleEmitter;
        void Number(string name,double value,double? baseline,bool invalid)
        {
            if(!double.IsFinite(value))throw new InvalidDataException($"Particle {name} must be finite.");
            if(invalid&&(!baseline.HasValue||value!=baseline.Value))throw new InvalidDataException($"Particle {name} is outside its supported range. Existing retail values may remain unchanged.");
        }
        Number("birth interval",p.Birthrate,old?.Birthrate,p.Birthrate<0||p.Birthrate>86400);
        Number("maximum particles",p.MaxParticles,old?.MaxParticles,p.MaxParticles<0||p.MaxParticles>1000000);
        Number("initial particles",p.InitialParticles,old?.InitialParticles,p.InitialParticles<0||p.InitialParticles>1000000);
        Number("total particles",p.TotalParticles,old?.TotalParticles,p.TotalParticles<0||p.TotalParticles>100000000);
        Number("duration",p.TotalSeconds,old?.TotalSeconds,p.TotalSeconds<0||p.TotalSeconds>86400);
        Number("lifespan",p.Lifespan,old?.Lifespan,p.Lifespan<0||p.Lifespan>86400);
        Number("lifespan randomness",p.LifespanRand,old?.LifespanRand,p.LifespanRand<0||p.LifespanRand>86400);
        Number("start scale",p.StartScale,old?.StartScale,p.StartScale<0||p.StartScale>100000);
        Number("final scale",p.FinalScale,old?.FinalScale,p.FinalScale<0||p.FinalScale>100000);
        Number("scale randomness",p.ScaleRand,old?.ScaleRand,p.ScaleRand<0||p.ScaleRand>100000);
        Number("start transparency",p.StartTrans,old?.StartTrans,p.StartTrans<0||p.StartTrans>1);
        Number("final transparency",p.FinalTrans,old?.FinalTrans,p.FinalTrans<0||p.FinalTrans>1);
        Number("transparency randomness",p.TransRand,old?.TransRand,p.TransRand<0||p.TransRand>1);
        Number("emitter type",(int)p.EmitterType,old==null?null:(int)old.EmitterType,(int)p.EmitterType is <0 or >2);
        Number("particle type",(int)p.ParticleType,old==null?null:(int)old.ParticleType,(int)p.ParticleType is <0 or >12);
        Id(JsonFiles.Hex(p.GfxObjId),1,true);Id(JsonFiles.Hex(p.HwGfxObjId),1,true);
        foreach(var vector in new[]{p.OffsetDir,p.A,p.B,p.C})Vector(V(vector));
        void Range(string name,float min,float max,float? oldMin,float? oldMax)
        {
            if(!float.IsFinite(min)||!float.IsFinite(max)||Math.Abs(min)>1000000||Math.Abs(max)>1000000)throw new InvalidDataException($"Particle {name} range must be finite and within ±1,000,000.");
            if(min>max&&(oldMin!=min||oldMax!=max))throw new InvalidDataException($"Particle {name} minimum must not exceed its maximum.");
        }
        Range("offset",p.MinOffset,p.MaxOffset,old?.MinOffset,old?.MaxOffset);Range("A",p.MinA,p.MaxA,old?.MinA,old?.MaxA);
        Range("B",p.MinB,p.MaxB,old?.MinB,old?.MaxB);Range("C",p.MinC,p.MaxC,old?.MinC,old?.MaxC);
    }

    public static IEnumerable<uint> OwnedDependencies(DBObj obj)
    {
        switch(obj)
        {
            case ParticleEmitter p:yield return p.GfxObjId;yield return p.HwGfxObjId;break;
            case PhysicsScript script:foreach(var hook in script.ScriptData.Select(s=>s.Hook).OfType<CreateParticleHook>())yield return hook.EmitterInfoId;break;
            case PhysicsScriptTable table:foreach(var script in table.ScriptTable.Values.SelectMany(s=>s.Scripts))yield return script.ScriptId;break;
            case Animation animation:foreach(var hook in animation.PartFrames.SelectMany(f=>f.Hooks).OfType<CreateParticleHook>())yield return hook.EmitterInfoId;break;
            case Setup setup:yield return setup.DefaultScript;yield return setup.DefaultScriptTable;break;
        }
    }
    public static void Remap(DBObj obj,Dictionary<uint,uint> map)
    {
        uint M(uint id)=>map.GetValueOrDefault(id,id);
        switch(obj)
        {
            case ParticleEmitter p:p.GfxObjId=M(p.GfxObjId);p.HwGfxObjId=M(p.HwGfxObjId);break;
            case PhysicsScript script:foreach(var hook in script.ScriptData.Select(s=>s.Hook).OfType<CreateParticleHook>())hook.EmitterInfoId=M(hook.EmitterInfoId);break;
            case PhysicsScriptTable table:foreach(var script in table.ScriptTable.Values.SelectMany(s=>s.Scripts))script.ScriptId=M(script.ScriptId);break;
            case Animation animation:foreach(var hook in animation.PartFrames.SelectMany(f=>f.Hooks).OfType<CreateParticleHook>())hook.EmitterInfoId=M(hook.EmitterInfoId);break;
        }
    }
    public static ParticleEmitter Copy(ParticleEmitter source)
    {var copy=new ParticleEmitter();copy.Unpack(new DatReaderWriter.Lib.IO.DatBinReader(Engine.Pack(source)));return copy;}
    private static float[] V(Vector3 value)=>[value.X,value.Y,value.Z];
    private static Vector3 Vector(float[] values)
    {
        if(values==null||values.Length!=3||values.Any(v=>!float.IsFinite(v)||Math.Abs(v)>1000000))throw new InvalidDataException("Particle vectors must contain three finite XYZ values within ±1,000,000.");
        return new(values[0],values[1],values[2]);
    }
    private static uint Id(string value,uint type,bool zero)
    {uint id=JsonFiles.Id(value);if(id==0&&zero)return 0;if(id>>24!=type)throw new InvalidDataException($"Particle reference {value} must have record type {type:X2}.");return id;}
    private static Frame Transform(TransformEdit edit)
    {
        var origin=Vector(edit.Position);var q=edit.Rotation;
        if(q==null||q.Length!=4||q.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("Particle hook rotation must be a quaternion XYZW.");
        var orientation=new Quaternion(q[0],q[1],q[2],q[3]);if(Math.Abs(orientation.LengthSquared()-1)>0.02)throw new InvalidDataException("Particle hook rotation must be normalized.");
        return new Frame {Origin=origin,Orientation=orientation};
    }
}

