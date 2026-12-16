using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;

namespace ACAssetTool;

/// <summary>A draw-only snapshot in AC world coordinates. Scale multiplies the source particle mesh/sprite size.</summary>
public readonly record struct ParticleSnapshot(long Id,Vector3 Position,Quaternion Orientation,float Scale,float Opacity,double Age,double Lifespan);

/// <summary>
/// Bounded, deterministic preview of one particle-emitter activation. No client hooks, collision, lighting,
/// degradation, or DAT writes. Motion follows the local WorldBuilder renderer and ACViewer's reconstructed
/// Particle implementation; their incomplete/contradictory cases are approximations, not client emulation.
/// Anchor includes the hook offset and animated setup part transform. IsParentLocal follows current anchor
/// translation; motion-vector rotation is baked at birth, matching the reconstructed particle update path.
/// </summary>
public sealed class ParticleSimulation
{
    public const int HardLimit=600;
    public const int BirthOpportunityBudget=1024;
    public const double FixedStep=1.0/120;
    public const double MaxAdvanceSeconds=600;
    private const double Epsilon=1e-9;
    private readonly int seed,limit;
    private ParticleEmitter emitter;
    private Random random;
    private readonly List<Particle> live=[];
    private IReadOnlyList<ParticleSnapshot> snapshots=Array.Empty<ParticleSnapshot>();
    private Matrix4x4 currentAnchor=Matrix4x4.Identity,fixedAnchor=Matrix4x4.Identity;
    private double elapsed,processed,debt,delay,nextExpiry=double.PositiveInfinity;
    private bool initialized,activated;
    private long nextParticleId,totalEmitted;

    private sealed class Particle
    {
        public long Id;
        public double Birth,Lifespan;
        public ParticleType Type;
        public bool ParentLocal,PersistentStill;
        public Vector3 BirthOrigin,Offset,A,B,C;
        public Quaternion BirthRotation;
        public float StartScale,FinalScale,StartTrans,FinalTrans;
    }

    public ParticleSimulation(ParticleEmitter emitter,int seed=2417,int limit=600)
    {
        ArgumentNullException.ThrowIfNull(emitter);
        if(limit<0)throw new ArgumentOutOfRangeException(nameof(limit));
        this.seed=seed;this.limit=Math.Min(limit,HardLimit);random=new(seed);this.emitter=CopySettings(emitter);
    }
    public IReadOnlyList<ParticleSnapshot> Particles=>snapshots;
    public double Elapsed=>elapsed;
    public long TotalEmitted=>totalEmitted;
    public int Capacity=>Math.Min(limit,Math.Max(0,emitter.MaxParticles));
    public uint EmitterRecordId=>emitter.Id;
    /// <summary>Extreme rates required bounded preview sampling. This does not alter the emitter record.</summary>
    public bool IsRateLimited { get; private set; }
    public bool IsEmitting=>activated&&Capacity>0&&CanEmitAt(elapsed);
    public bool IsComplete=>initialized&&elapsed>=delay&&snapshots.Count==0&&(Capacity==0||!CanEmitAt(elapsed));
    public double Delay
    {
        get=>delay;
        set
        {
            if(!double.IsFinite(value)||value<0||value>86400)throw new ArgumentOutOfRangeException(nameof(value),"Delay must be finite and between 0 and 86,400 seconds.");
            if(delay==value)return;delay=value;if(initialized)Reset(currentAnchor);
        }
    }

    /// <summary>Copies all simulated fields. Existing particles retain their birth parameters when restart is false.</summary>
    public void SetEmitter(ParticleEmitter value,bool restart=true)
    {
        ArgumentNullException.ThrowIfNull(value);var copy=CopySettings(value);emitter=copy;
        if(restart)
        {
            if(initialized)Reset(currentAnchor);else Clear();
        }
        else
        {
            if(live.Count>Capacity)live.RemoveRange(Capacity,live.Count-Capacity);
            FindNextExpiry();
            Refresh();
        }
    }
    public void Reset(Matrix4x4 anchor)
    {
        ValidateAnchor(anchor);Clear();currentAnchor=fixedAnchor=anchor;initialized=true;
        if(delay==0)Activate(0,anchor);Refresh();
    }
    private void Clear()
    {
        live.Clear();snapshots=Array.Empty<ParticleSnapshot>();random=new(seed);elapsed=processed=debt=0;
        totalEmitted=nextParticleId=0;activated=false;
        nextExpiry=double.PositiveInfinity;IsRateLimited=false;
    }

    /// <summary>Advances along the interpolated anchor path between calls. Use the callback overload for curved animation.</summary>
    public void Step(double dt,Matrix4x4 anchor)
    {
        ValidateDelta(dt);ValidateAnchor(anchor);
        if(!initialized)Reset(anchor);
        var from=currentAnchor;double begin=elapsed;
        Step(dt,t=>Interpolate(from,anchor,dt==0?1:(float)Math.Clamp((t-begin)/dt,0,1)));
    }
    /// <summary>The callback receives absolute simulation seconds, including Delay, at fixed substeps.</summary>
    public void Step(double dt,Func<double,Matrix4x4> anchorAtElapsed)
    {
        ArgumentNullException.ThrowIfNull(anchorAtElapsed);ValidateDelta(dt);
        if(!initialized)Reset(anchorAtElapsed(0));
        double target=elapsed+dt;
        if(!double.IsFinite(target)||target>1e12)throw new ArgumentOutOfRangeException(nameof(dt),"Preview time is too large.");
        var targetAnchor=anchorAtElapsed(target);ValidateAnchor(targetAnchor);
        // A common global tick grid makes the result independent of rendering frame rate.
        long lastTick=(long)Math.Floor((target+Epsilon)/FixedStep);
        long tick=(long)Math.Round(processed/FixedStep);
        for(;tick<lastTick;tick++)
        {
            double end=(tick+1)*FixedStep;var next=anchorAtElapsed(end);ValidateAnchor(next);
            AdvanceSlice(processed,end,fixedAnchor,next);processed=end;fixedAnchor=next;
        }
        elapsed=target;currentAnchor=targetAnchor;Refresh();
    }
    /// <summary>Deterministically replays one activation. The caller supplies the same animated anchor path used for playback.</summary>
    public void Seek(double time,Func<double,Matrix4x4> anchorAtElapsed)
    {
        ArgumentNullException.ThrowIfNull(anchorAtElapsed);ValidateDelta(time);Reset(anchorAtElapsed(0));Step(time,anchorAtElapsed);
    }

    private void AdvanceSlice(double begin,double end,Matrix4x4 from,Matrix4x4 to)
    {
        Matrix4x4 At(double t)=>Interpolate(from,to,(float)Math.Clamp((t-begin)/(end-begin),0,1));
        if(!activated&&end+Epsilon>=delay)Activate(delay,At(delay));
        if(!activated)return;
        double start=Math.Max(begin,delay),finish=end;
        if(emitter.TotalSeconds>0)finish=Math.Min(finish,delay+emitter.TotalSeconds);
        if(finish<=start+Epsilon||!CanEmitAt(start))return;
        var startAnchor=At(start);var endAnchor=At(finish);
        double amount=emitter.EmitterType==EmitterType.BirthratePerMeter?Distance(startAnchor.Translation,endAnchor.Translation):finish-start;
        if(amount<=Epsilon)return;
        double interval=emitter.Birthrate;
        // A zero/tiny interval can request unbounded work. Fill only the current bounded preview capacity.
        if(interval<=1e-7)
        {
            // Sample a near-now population rather than birthing only at the beginning of the slice:
            // particles shorter-lived than a fixed step would otherwise all be invisible at draw time.
            IsRateLimited=true;RemoveExpired(finish);
            for(int i=0;i<Capacity;i++)if(!Spawn(finish,endAnchor))break;
            debt=0;return;
        }
        double before=Math.Min(debt,interval),available=before+amount;
        double due=Math.Floor((available+Epsilon*interval)/interval);
        if(due<1){debt=available;return;}
        int attempts=(int)Math.Min(due,BirthOpportunityBudget);
        bool sampled=due>BirthOpportunityBudget,lastBlocked=false;
        if(sampled)IsRateLimited=true;
        for(int i=0;i<attempts;i++)
        {
            if(emitter.TotalParticles>0&&totalEmitted>=emitter.TotalParticles)break;
            // Keep the first opportunities for the initial population and the final opportunities for
            // short-lived particles. Ordinary rates process every opportunity, including blocked ones.
            double index=sampled&&i>=attempts/2?due-(attempts-i):i;
            double fraction=Math.Clamp((interval-before+index*interval)/amount,0,1);
            double birth=start+(finish-start)*fraction;RemoveExpired(birth);
            lastBlocked=!Spawn(birth,At(birth));
        }
        // Do not accumulate a large emission backlog while the preview capacity is full.
        debt=lastBlocked?interval:Math.Clamp(available-due*interval,0,interval);
    }
    private void Activate(double time,Matrix4x4 anchor)
    {
        activated=true;
        for(int i=0;i<Math.Min(Capacity,Math.Max(0,emitter.InitialParticles));i++)if(!Spawn(time,anchor))break;
    }
    private bool CanEmitAt(double time)=>(emitter.TotalParticles<=0||totalEmitted<emitter.TotalParticles)&&(emitter.TotalSeconds<=0||time<delay+emitter.TotalSeconds-Epsilon);
    private void RemoveExpired(double time)
    {
        if(time<nextExpiry-Epsilon)return;
        live.RemoveAll(p=>!p.PersistentStill&&time-p.Birth>=p.Lifespan-Epsilon);FindNextExpiry();
    }
    private void FindNextExpiry()
    {
        nextExpiry=double.PositiveInfinity;
        foreach(var p in live)if(!p.PersistentStill)nextExpiry=Math.Min(nextExpiry,p.Birth+p.Lifespan);
    }
    private bool Spawn(double time,Matrix4x4 anchor)
    {
        if(live.Count>=Capacity||(emitter.TotalParticles>0&&totalEmitted>=emitter.TotalParticles))return false;
        Vector3 a=emitter.A*Range(emitter.MinA,emitter.MaxA),b=emitter.B*Range(emitter.MinB,emitter.MaxB),c=emitter.C*Range(emitter.MinC,emitter.MaxC);
        var offset=Vector3.TransformNormal(RandomOffset(),anchor);
        var type=emitter.ParticleType;
        switch(type)
        {
            case ParticleType.LocalVelocity:case ParticleType.ParabolicLVGA:case ParticleType.ParabolicLVGAGR:case ParticleType.Swarm:
                a=Vector3.TransformNormal(a,anchor);break;
            case ParticleType.ParabolicLVLA:
                a=Vector3.TransformNormal(a,anchor);b=Vector3.TransformNormal(b,anchor);break;
            case ParticleType.ParabolicLVLALR:
                a=Vector3.TransformNormal(a,anchor);b=Vector3.TransformNormal(b,anchor);c=Vector3.TransformNormal(c,anchor);break;
            case ParticleType.Explode:
                float azimuth=Range(-MathF.PI,MathF.PI),elevation=Range(-MathF.PI,MathF.PI),cos=MathF.Cos(elevation);
                c=Unit(new(MathF.Cos(azimuth)*c.X*cos,MathF.Sin(azimuth)*c.Y*cos,MathF.Sin(elevation)*c.Z),Vector3.Zero);break;
            case ParticleType.Implode:offset*=c;c=offset;break;
        }
        var particle=new Particle
        {
            Id=nextParticleId++,Birth=time,Lifespan=Math.Clamp(emitter.Lifespan+Signed()*emitter.LifespanRand,0.001,86400),
            Type=type,ParentLocal=emitter.IsParentLocal,PersistentStill=type==ParticleType.Still&&emitter.TotalParticles==0&&emitter.TotalSeconds==0,
            BirthOrigin=anchor.Translation,BirthRotation=Rotation(anchor),Offset=offset,A=a,B=b,C=c,
            StartScale=Math.Clamp(emitter.StartScale+Signed()*emitter.ScaleRand,0,1000000),FinalScale=Math.Clamp(emitter.FinalScale+Signed()*emitter.ScaleRand,0,1000000),
            StartTrans=Math.Clamp(emitter.StartTrans+Signed()*emitter.TransRand,0,1),FinalTrans=Math.Clamp(emitter.FinalTrans+Signed()*emitter.TransRand,0,1)
        };
        live.Add(particle);
        if(!particle.PersistentStill)nextExpiry=Math.Min(nextExpiry,particle.Birth+particle.Lifespan);
        totalEmitted++;return true;
    }
    private void Refresh()
    {
        var result=new List<ParticleSnapshot>(live.Count);
        foreach(var p in live)
        {
            double age=p.PersistentStill?0:Math.Max(0,elapsed-p.Birth);if(!p.PersistentStill&&age>=p.Lifespan-Epsilon)continue;
            float t=(float)age,progress=(float)Math.Clamp(age/p.Lifespan,0,1);
            Vector3 origin=p.ParentLocal?currentAnchor.Translation:p.BirthOrigin,position=origin+p.Offset;
            switch(p.Type)
            {
                case ParticleType.Still:break;
                case ParticleType.ParabolicLVGA:case ParticleType.ParabolicLVGAGR:case ParticleType.ParabolicLVLA:case ParticleType.ParabolicLVLALR:case ParticleType.ParabolicGVGA:case ParticleType.ParabolicGVGAGR:
                    position+=p.A*t+p.B*(0.5f*t*t);break;
                case ParticleType.Swarm:
                    position+=p.A*t+new Vector3(MathF.Cos(t*p.B.X)*p.C.X,MathF.Sin(t*p.B.Y)*p.C.Y,MathF.Cos(t*p.B.Z)*p.C.Z);break;
                case ParticleType.Explode:
                    // WorldBuilder adds A.Z as a vertical launch component; the older reconstruction omits it.
                    position+=(p.B*t+p.C*p.A.X)*t+new Vector3(0,0,p.A.Z*t);break;
                case ParticleType.Implode:position+=p.C*MathF.Cos(p.A.X*t)+p.B*(t*t);break;
                default:position+=p.A*t;break;
            }
            var orientation=p.ParentLocal?Rotation(currentAnchor):p.BirthRotation;
            if(p.Type is ParticleType.ParabolicLVGAGR or ParticleType.ParabolicLVLALR or ParticleType.ParabolicGVGAGR)
            {
                var angular=p.C*t;float length=angular.Length();
                if(float.IsFinite(length)&&length>1e-7f)orientation=Quaternion.Normalize(orientation*Quaternion.CreateFromAxisAngle(angular/length,length));
            }
            result.Add(new(p.Id,Bound(position),orientation,p.StartScale+(p.FinalScale-p.StartScale)*progress,Math.Clamp(1-(p.StartTrans+(p.FinalTrans-p.StartTrans)*progress),0,1),age,p.Lifespan));
        }
        snapshots=result.ToArray();
    }
    private Vector3 RandomOffset()
    {
        var value=new Vector3(Signed(),Signed(),Signed());var axis=Unit(emitter.OffsetDir,Vector3.Zero);
        if(axis!=Vector3.Zero)value-=axis*Vector3.Dot(axis,value);
        var fallback=axis==Vector3.Zero?Vector3.UnitZ:Unit(Vector3.Cross(axis,Math.Abs(axis.Z)<0.9f?Vector3.UnitZ:Vector3.UnitX),Vector3.UnitY);
        return Unit(value,fallback)*Range(emitter.MinOffset,emitter.MaxOffset);
    }
    private float Range(float a,float b)=>a+(b-a)*(float)random.NextDouble();
    private float Signed()=>(float)(random.NextDouble()*2-1);
    private static Vector3 Unit(Vector3 value,Vector3 fallback)
    {
        double length=Math.Sqrt((double)value.X*value.X+(double)value.Y*value.Y+(double)value.Z*value.Z);
        return length<0.0002||!double.IsFinite(length)?fallback:value/(float)length;
    }
    private static Vector3 Bound(Vector3 value)=>new(Math.Clamp(value.X,-1e12f,1e12f),Math.Clamp(value.Y,-1e12f,1e12f),Math.Clamp(value.Z,-1e12f,1e12f));
    private static double Distance(Vector3 a,Vector3 b)
    {double x=(double)a.X-b.X,y=(double)a.Y-b.Y,z=(double)a.Z-b.Z;return Math.Sqrt(x*x+y*y+z*z);}
    private static Quaternion Rotation(Matrix4x4 value)=>Matrix4x4.Decompose(value,out _,out var rotation,out _)&&rotation.LengthSquared()>1e-12f?Quaternion.Normalize(rotation):Quaternion.Identity;
    private static Matrix4x4 Interpolate(Matrix4x4 from,Matrix4x4 to,float amount)
    {
        if(amount<=0)return from;if(amount>=1)return to;
        if(Matrix4x4.Decompose(from,out var scale0,out var rotation0,out var position0)&&Matrix4x4.Decompose(to,out var scale1,out var rotation1,out var position1))
            return Matrix4x4.CreateScale(Vector3.Lerp(scale0,scale1,amount))*Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(rotation0,rotation1,amount))*Matrix4x4.CreateTranslation(Vector3.Lerp(position0,position1,amount));
        return Matrix4x4.Lerp(from,to,amount);
    }
    private static void ValidateDelta(double dt)
    {
        if(!double.IsFinite(dt)||dt<0||dt>MaxAdvanceSeconds)throw new ArgumentOutOfRangeException(nameof(dt),$"Advance time must be finite and between 0 and {MaxAdvanceSeconds} seconds.");
    }
    private static void ValidateAnchor(Matrix4x4 anchor)
    {
        float[] values=[anchor.M11,anchor.M12,anchor.M13,anchor.M14,anchor.M21,anchor.M22,anchor.M23,anchor.M24,anchor.M31,anchor.M32,anchor.M33,anchor.M34,anchor.M41,anchor.M42,anchor.M43,anchor.M44];
        if(values.Any(v=>!float.IsFinite(v)||Math.Abs(v)>1e12f))throw new ArgumentException("The particle anchor must contain finite coordinates within ±1e12.",nameof(anchor));
    }
    private static ParticleEmitter CopySettings(ParticleEmitter source)
    {
        double D(double value,string name){if(!double.IsFinite(value))throw new ArgumentException($"Emitter {name} must be finite.",nameof(source));return Math.Clamp(value,-1000000,1000000);}
        float F(float value,string name)=>(float)D(value,name);
        Vector3 V(Vector3 v,string name)=>new(F(v.X,name),F(v.Y,name),F(v.Z,name));
        var copy=new ParticleEmitter
        {
            Id=source.Id,EmitterType=source.EmitterType,ParticleType=source.ParticleType,MaxParticles=Math.Max(0,source.MaxParticles),InitialParticles=Math.Max(0,source.InitialParticles),TotalParticles=Math.Max(0,source.TotalParticles),
            Birthrate=Math.Max(0,D(source.Birthrate,nameof(source.Birthrate))),TotalSeconds=Math.Max(0,D(source.TotalSeconds,nameof(source.TotalSeconds))),Lifespan=Math.Max(0,D(source.Lifespan,nameof(source.Lifespan))),LifespanRand=Math.Abs(D(source.LifespanRand,nameof(source.LifespanRand))),
            OffsetDir=V(source.OffsetDir,nameof(source.OffsetDir)),MinOffset=F(source.MinOffset,nameof(source.MinOffset)),MaxOffset=F(source.MaxOffset,nameof(source.MaxOffset)),
            A=V(source.A,nameof(source.A)),MinA=F(source.MinA,nameof(source.MinA)),MaxA=F(source.MaxA,nameof(source.MaxA)),B=V(source.B,nameof(source.B)),MinB=F(source.MinB,nameof(source.MinB)),MaxB=F(source.MaxB,nameof(source.MaxB)),C=V(source.C,nameof(source.C)),MinC=F(source.MinC,nameof(source.MinC)),MaxC=F(source.MaxC,nameof(source.MaxC)),
            StartScale=F(source.StartScale,nameof(source.StartScale)),FinalScale=F(source.FinalScale,nameof(source.FinalScale)),ScaleRand=Math.Abs(F(source.ScaleRand,nameof(source.ScaleRand))),StartTrans=F(source.StartTrans,nameof(source.StartTrans)),FinalTrans=F(source.FinalTrans,nameof(source.FinalTrans)),TransRand=Math.Abs(F(source.TransRand,nameof(source.TransRand))),IsParentLocal=source.IsParentLocal
        };
        if(copy.MinOffset>copy.MaxOffset)(copy.MinOffset,copy.MaxOffset)=(copy.MaxOffset,copy.MinOffset);
        if(copy.MinA>copy.MaxA)(copy.MinA,copy.MaxA)=(copy.MaxA,copy.MinA);if(copy.MinB>copy.MaxB)(copy.MinB,copy.MaxB)=(copy.MaxB,copy.MinB);if(copy.MinC>copy.MaxC)(copy.MinC,copy.MaxC)=(copy.MaxC,copy.MinC);
        return copy;
    }
}
