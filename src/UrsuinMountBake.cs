using System.Numerics;
using System.Security.Cryptography;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

/// <summary>
/// Genuine native Ursuin geometry and gait poses. Only the seated rider articulation
/// is adapted from the supplied body-specific reference; no other creature is resized.
/// </summary>
public static class UrsuinMountBake
{
    public const uint NativeSetupId=0x02000925;
    public const uint NativeMotionTableId=0x0900009C;
    public const uint NativeIdleId=0x030007FC;
    public const uint NativeWalkId=0x030007FB;
    public const uint NativeRunId=0x030007F3;
    public const uint NativeTurnId=0x030007FA;
    public const int NativeSeatPartIndex=0;
    // Exact drawn body-part0 triangle16 contact, not a bounding-box estimate.
    public static float[] NativeSeatLocalPosition=>[0,.16614002f,.7327746f];
    public const int NativeSeatPolygon=16;
    public const int NativeSeatTriangle=0;
    public sealed record Gait(string Name,uint Command,uint AnimationId,float FramesPerSecond);
    public static IReadOnlyList<Gait> NativeGaits {get;}=Array.AsReadOnly(new[]
    {
        new Gait("idle",MountAssets.Ready,NativeIdleId,30),
        new Gait("walk",MountAssets.Walk,NativeWalkId,30),
        new Gait("run",MountAssets.Run,NativeRunId,30)
    });

    /// <summary>
    /// Creates an in-memory profile. The caller supplies its body's own seated
    /// reference and performs the final explicit back-contact fit/metadata labeling.
    /// Rider meshes/scales and their articulation are retained in their original slots.
    /// </summary>
    public static MountBakeProfile CreateProfile(Engine engine,MountBakeProfile riderReference)
    {
        ArgumentNullException.ThrowIfNull(engine);ArgumentNullException.ThrowIfNull(riderReference);
        int riderCount=riderReference.RiderPartCount;
        if(riderCount<=0||riderReference.Parts.Count<riderCount)throw new InvalidDataException("The Ursuin adapter needs a nonempty native rider prefix.");
        var body=engine.Read(riderReference.RiderSetupId) as Setup??throw new InvalidDataException("The referenced native rider setup is missing.");
        if(body.Parts.Count!=riderCount)throw new InvalidDataException("The rider reference does not match its actual source body part count.");
        var native=engine.Read(NativeSetupId) as Setup??throw new InvalidDataException("Native Ursuin setup02000925 is missing.");
        if(native.Parts.Count!=15||riderCount+native.Parts.Count>256)throw new InvalidDataException("Unexpected Ursuin topology or combined part count.");
        var motion=engine.Read(NativeMotionTableId) as MotionTable??throw new InvalidDataException("Native Ursuin motion table is missing.");
        foreach(var gait in NativeGaits)
        {
            uint key=(((uint)motion.DefaultStyle&0xffff)<<16)|(gait.Command&0xffff);
            if(!motion.Cycles.TryGetValue((int)key,out var cycle)||cycle.Anims.Count!=1||cycle.Anims[0].AnimId!=gait.AnimationId||cycle.Anims[0].LowFrame!=0||cycle.Anims[0].HighFrame!=-1||cycle.Anims[0].Framerate!=gait.FramesPerSecond)throw new InvalidDataException("The source Ursuin native motion table differs from the supported adult gait recipe.");
        }
        var idle=ReadGait(engine,NativeGaits[0],native.Parts.Count);
        var anchorAtRest=FrameMatrix(idle.PartFrames[0].Frames[NativeSeatPartIndex]);anchorAtRest.Translation=Vector3.Zero;
        if(!Matrix4x4.Invert(anchorAtRest,out var inverseRestRotation))throw new InvalidDataException("The native Ursuin back frame is singular.");
        var profile=new MountBakeProfile
        {
            Key=$"ursuin-{riderReference.RiderSetupId:x8}",Name=$"Ursuin ({riderReference.RiderSetupId:X8} rider)",BaseProfileKey="ursuin",VariantName="Native",
            RiderSetupId=riderReference.RiderSetupId,MountSetupId=NativeSetupId,MountScale=1,RiderPartCount=riderCount,
            Parts=riderReference.Parts.Take(riderCount).Select(ClonePart).ToList()
        };
        for(int i=0;i<native.Parts.Count;i++)
        {
            var scale=native.DefaultScale.Count==0?Vector3.One:native.DefaultScale[i];
            profile.Parts.Add(new MountBakePart{MeshId=native.Parts[i],Scale=[scale.X,scale.Y,scale.Z]});
        }
        foreach(var gait in NativeGaits)
        {
            var source=ReadGait(engine,gait,native.Parts.Count);
            var reference=riderReference.Clips.SingleOrDefault(c=>c.Command==gait.Command)??throw new InvalidDataException($"The rider reference has no {gait.Name} seated articulation.");
            ValidateReference(reference,riderCount);
            var riderRest=PoseMatrix(reference.Frames[0][0]);riderRest.Translation=Vector3.Zero;
            var riderToAnchor=riderRest*inverseRestRotation;
            var clip=new MountBakeClip{Name=gait.Name,Command=gait.Command,Fps=gait.FramesPerSecond,FrameCount=source.PartFrames.Count,Velocity=RootVelocity(source,gait.FramesPerSecond)};
            for(int frameIndex=0;frameIndex<source.PartFrames.Count;frameIndex++)
            {
                var nativeFrame=source.PartFrames[frameIndex];
                var rider=SampleRider(reference,riderCount,(double)frameIndex/source.PartFrames.Count);
                var hip=PoseMatrix(rider[0]);if(!Matrix4x4.Invert(hip,out var inverseHip))throw new InvalidDataException("The rider hip frame is singular.");
                var anchor=FrameMatrix(nativeFrame.Frames[NativeSeatPartIndex]);anchor.Translation=Vector3.Transform(V(NativeSeatLocalPosition),anchor);
                var targetHip=riderToAnchor*anchor;
                var poses=new List<TransformEdit>(riderCount+native.Parts.Count);
                for(int part=0;part<riderCount;part++)poses.Add(MatrixPose(PoseMatrix(rider[part])*inverseHip*targetHip));
                // Do not normalize, rescale, parent-chain or apply PosFrames to the
                // native suffix: retain its original AC setup-space part poses exactly.
                foreach(var part in nativeFrame.Frames)poses.Add(new TransformEdit{Position=[part.Origin.X,part.Origin.Y,part.Origin.Z],Rotation=[part.Orientation.X,part.Orientation.Y,part.Orientation.Z,part.Orientation.W]});
                clip.Frames.Add(poses);
            }
            profile.Clips.Add(clip);
        }
        return profile;
    }

    /// <summary>Hashes actual source record bytes for portable pack provenance.</summary>
    public static IReadOnlyDictionary<string,string> SourceAssetHashes(Engine engine)
        =>new[]{NativeSetupId,NativeMotionTableId,NativeIdleId,NativeWalkId,NativeRunId,NativeTurnId}.ToDictionary(id=>$"native-ursuin/{id:X8}",id=>engine.Dats.Portal.TryGetFileBytes(id,out var bytes)?Convert.ToHexString(SHA256.HashData(bytes)):throw new InvalidDataException($"Missing native Ursuin source record{id:X8}."));

    private static Animation ReadGait(Engine engine,Gait gait,int parts)
    {
        var animation=engine.Read(gait.AnimationId) as Animation??throw new InvalidDataException($"Native Ursuin animation{gait.AnimationId:X8} is missing.");
        if(animation.NumParts!=parts||animation.PartFrames.Count==0||animation.PartFrames.Any(f=>f.Frames.Count!=parts))throw new InvalidDataException("Native Ursuin gait and setup topology differ.");
        if(animation.PosFrames.Count!=0&&animation.PosFrames.Count!=animation.PartFrames.Count)throw new InvalidDataException("Native Ursuin root and part tracks have different frame counts.");
        if(animation.PosFrames.Any(f=>Math.Abs(Quaternion.Dot(Quaternion.Normalize(f.Orientation),Quaternion.Identity))<.999999f))throw new InvalidDataException("An angular Ursuin root track requires an explicit adapter.");
        return animation;
    }
    private static float[] RootVelocity(Animation clip,float fps)
    {
        var displacement=Vector3.Zero;foreach(var frame in clip.PosFrames)displacement+=frame.Origin;
        var velocity=displacement/(clip.PartFrames.Count/fps);
        if(!float.IsFinite(velocity.X)||!float.IsFinite(velocity.Y)||!float.IsFinite(velocity.Z))throw new InvalidDataException("Native Ursuin displacement is not finite.");
        return [velocity.X,velocity.Y,velocity.Z];
    }
    private static MountBakePart ClonePart(MountBakePart p)=>new(){MeshId=p.MeshId,Scale=[..p.Scale],ObjFile=p.ObjFile,Color=p.Color};
    private static void ValidateReference(MountBakeClip clip,int count)
    {
        if(clip.Frames.Count==0||clip.Frames.Any(f=>f.Count<count))throw new InvalidDataException("The native seated rider reference is incomplete.");
        foreach(var pose in clip.Frames.SelectMany(f=>f.Take(count)))
            if(pose.Position.Length!=3||pose.Rotation.Length!=4||pose.Position.Any(v=>!float.IsFinite(v))||pose.Rotation.Any(v=>!float.IsFinite(v))||Q(pose.Rotation).LengthSquared()<.001f)throw new InvalidDataException("The native seated rider reference contains an invalid transform.");
    }
    private static List<TransformEdit> SampleRider(MountBakeClip source,int count,double phase)
    {
        double value=phase*source.Frames.Count;int first=(int)Math.Floor(value)%source.Frames.Count,next=(first+1)%source.Frames.Count;float blend=(float)(value-Math.Floor(value));var result=new List<TransformEdit>(count);
        for(int i=0;i<count;i++)
        {
            var a=source.Frames[first][i];var b=source.Frames[next][i];var p=Vector3.Lerp(V(a.Position),V(b.Position),blend);var q=Quaternion.Normalize(Quaternion.Slerp(Quaternion.Normalize(Q(a.Rotation)),Quaternion.Normalize(Q(b.Rotation)),blend));result.Add(new TransformEdit{Position=[p.X,p.Y,p.Z],Rotation=[q.X,q.Y,q.Z,q.W]});
        }
        return result;
    }
    private static Matrix4x4 FrameMatrix(DatReaderWriter.Types.Frame frame)
    {
        var result=Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(frame.Orientation));result.Translation=frame.Origin;return result;
    }
    private static Matrix4x4 PoseMatrix(TransformEdit pose){var m=Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Q(pose.Rotation)));m.Translation=V(pose.Position);return m;}
    private static TransformEdit MatrixPose(Matrix4x4 matrix)
    {
        if(!Matrix4x4.Decompose(matrix,out var scale,out var q,out var p)||Vector3.DistanceSquared(scale,Vector3.One)>.00001f)throw new InvalidDataException("The adapted rider transform contains unsupported scale or shear.");q=Quaternion.Normalize(q);
        return new TransformEdit{Position=[p.X,p.Y,p.Z],Rotation=[q.X,q.Y,q.Z,q.W]};
    }
    private static Vector3 V(float[] v)=>new(v[0],v[1],v[2]);
    private static Quaternion Q(float[] q)=>new(q[0],q[1],q[2],q[3]);
}
