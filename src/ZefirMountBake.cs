using System.Numerics;
using System.Security.Cryptography;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;
using Animation=DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed class ZefirBakeOptions
{
    public float MountScale {get;set;}=2;
    public float MinimumGroundClearance {get;set;}=.2f;
}
public sealed record ZefirFootAnchor(int Part,uint MeshId,int Polygon,int[] Vertices,float[] Barycentric,float[] LocalPoint);
public sealed record ZefirGripBinding(int HandHoldingKey,int HandPart,int ShoulderPart,int ElbowPart,float[] NativeHandLocalPoint,ZefirFootAnchor Foot);
public sealed record ZefirCollisionSphere(float[] NativeCenter,float NativeRadius,float[] ScaledCenter,float ScaledRadius);
public sealed record ZefirNativeBone(int ParentPart,int ChildPart,float SourceLength,float ExpectedNativeScaledLength);
public sealed record ZefirClipProof(string Name,uint Command,uint SourceAnimationId,int Frames,float Fps,float[] SourceRootDisplacement,float[] Velocity,float MaximumHandAnchorError,float MaximumBoneLengthError,float MinimumRiderZ,float MaximumRiderFrameStep,float RiderLoopStep,double MaximumRiderAngularStep,double RiderLoopAngularStep);
public sealed record ZefirHangingReport(string ProfileKey,uint RiderSetupId,int RiderPartCount,float NativeRiderScale,uint SourceSetupId,uint SourceMotionTableId,uint RiderReadyAnimationId,int RiderReadyFrame,float MountScale,float HoverLift,float MinimumGroundClearance,string CollisionPolicy,bool RequiresNormalPlayerGravity,List<ZefirCollisionSphere> GroundedSpheres,ZefirGripBinding LeftGrip,ZefirGripBinding RightGrip,Dictionary<int,int> NativeHelperPrimaryParents,List<ZefirNativeBone> NativeBones,float MaximumInitialElbowBend,List<ZefirClipProof> Clips);
public sealed record ZefirBakeResult(MountBakeProfile Profile,ZefirHangingReport Report);

/// <summary>Classic native Zefir flight plus an exact-CG native rider suspended from its real feet.</summary>
public static class ZefirMountBake
{
    public const uint NativeSetupId=0x0200049A,NativeMotionTableId=0x09000069,NativeIdleId=0x03000184,NativeFlightId=0x03000183;
    public const int FootPartIndex=1;
    private sealed record Gait(string Name,uint Command,uint Animation,float Fps);
    private static readonly Gait[] Gaits=[new("idle",MountAssets.Ready,NativeIdleId,9),new("walk",MountAssets.Walk,NativeFlightId,15),new("run",MountAssets.Run,NativeFlightId,30)];

    public static ZefirBakeResult CreateProfile(Engine engine,MountBakeProfile riderReference,ZefirBakeOptions? options=null)
    {
        ArgumentNullException.ThrowIfNull(engine);ArgumentNullException.ThrowIfNull(riderReference);
        options??=new();float scale=options.MountScale,clearance=options.MinimumGroundClearance;
        if(!float.IsFinite(scale)||scale<=0||scale>8||!float.IsFinite(clearance)||clearance<.1f||clearance>2)throw new InvalidDataException("Use a finite native carrier scale and at least10cm hanging clearance.");
        var rider=(Setup)engine.Read(riderReference.RiderSetupId);var body=MountRiderBodies.Read(engine).SingleOrDefault(b=>b.SetupId==riderReference.RiderSetupId)??throw new InvalidDataException("The hanging rider is not a reviewed playable body.");
        int count=body.PartCount;
        if(riderReference.Parts==null||riderReference.RiderPartCount!=count||riderReference.Parts.Count<count||!float.IsFinite(riderReference.NativeRiderScale)||Math.Abs(riderReference.NativeRiderScale-body.NativeScale)>.0001f||!string.IsNullOrWhiteSpace(riderReference.RiderKey)&&riderReference.RiderKey!=body.Key)throw new InvalidDataException("The hanging reference differs from its actual native body/CharGen scale.");
        for(int part=0;part<count;part++)
        {
            var source=rider.DefaultScale.Count>part?rider.DefaultScale[part]:Vector3.One;
            if(riderReference.Parts[part].Scale is not {Length:3} dimensions||dimensions.Any(v=>!float.IsFinite(v)||v<=0)||riderReference.Parts[part].ObjFile!=null)throw new InvalidDataException("A native hanging rider requires finite source mesh scales, not generated body geometry.");
            if(Vector3.Distance(V(riderReference.Parts[part].Scale),source*body.NativeScale)>.00035f)throw new InvalidDataException("The hanging body must retain exact native per-part CharGen size.");
        }
        var carrier=(Setup)engine.Read(NativeSetupId);var motion=(MotionTable)engine.Read(NativeMotionTableId);
        if(carrier.Parts.Count!=9||carrier.Parts[FootPartIndex].DataId!=0x01001446||carrier.Spheres.Count!=2||carrier.CylSpheres.Count!=0)throw new InvalidDataException("The source classic Zefir geometry/grounded hull differs from the reviewed recipe.");
        foreach(var gait in Gaits)
        {
            int cycleKey=unchecked((int)((((uint)motion.DefaultStyle&0xffff)<<16)|(gait.Command&0xffff)));
            if(!motion.Cycles.TryGetValue(cycleKey,out var cycle)||cycle.Anims.Count!=1||cycle.Anims[0].AnimId!=gait.Animation||cycle.Anims[0].Framerate!=gait.Fps||cycle.Anims[0].LowFrame!=0||cycle.Anims[0].HighFrame!=-1)throw new InvalidDataException("Native Zefir motion timing differs from the supported source cycles.");
        }
        var feetMesh=(GfxObj)engine.Read(carrier.Parts[FootPartIndex]);
        ZefirFootAnchor Foot(int polygon,int[] vertices)
        {
            if(!feetMesh.Polygons.TryGetValue((ushort)polygon,out var triangle)||!triangle.VertexIds.Select(i=>(int)i).SequenceEqual(vertices))throw new InvalidDataException("A source-proven Zefir foot triangle changed.");
            var point=vertices.Select(i=>feetMesh.VertexArray.Vertices[(ushort)i].Origin).Aggregate(Vector3.Zero,(a,b)=>a+b)/3;
            return new(FootPartIndex,feetMesh.Id,polygon,vertices,[1f/3,1f/3,1f/3],A(point));
        }
        ZefirFootAnchor[] anchors=[Foot(0,[0,1,2]),Foot(16,[8,19,10])];
        var sourceReady=ReadRiderReady(engine,body);
        var readyPose=sourceReady.Clip.PartFrames[sourceReady.Frame].Frames.Select(f=>new TransformEdit{Position=A(f.Origin*body.NativeScale),Rotation=A(f.Orientation)}).ToList();
        var idle=(Animation)engine.Read(NativeIdleId);ValidateNativeClip(idle,carrier.Parts.Count);
        var restFoot=NativeMatrix(idle.PartFrames[0].Frames[FootPartIndex],scale);
        var footTargets=anchors.Select(a=>Vector3.Transform(V(a.LocalPoint)*scale,restFoot)).ToArray();
        var fit=ZefirHangingPose.Fit(rider,readyPose,body.NativeScale,footTargets[0],footTargets[1]);
        var nativeBones=new List<ZefirNativeBone>();
        foreach(var (a,b) in new[]{(1,2),(2,3),(3,4),(5,6),(6,7),(7,8),(fit.Left.Shoulder,fit.Left.Elbow),(fit.Left.Elbow,fit.Left.Hand),(fit.Right.Shoulder,fit.Right.Elbow),(fit.Right.Elbow,fit.Right.Hand)})
        {
            float length=Vector3.Distance(sourceReady.Clip.PartFrames[sourceReady.Frame].Frames[a].Origin,sourceReady.Clip.PartFrames[sourceReady.Frame].Frames[b].Origin),expected=length*body.NativeScale;
            if(Math.Abs(Vector3.Distance(V(readyPose[a].Position),V(readyPose[b].Position))-expected)>.000002f)throw new InvalidDataException("The hanging Ready pose does not retain native source bone length times CharGen scale.");
            nativeBones.Add(new(a,b,length,expected));
        }
        if(!Matrix4x4.Invert(restFoot,out var inverseRest))throw new InvalidDataException("The source foot rest frame is singular.");
        var localRider=fit.Parts.Select(p=>ZefirHangingPose.Matrix(p)*inverseRest).ToArray();
        string key=body.Key=="human-male"?"zefir":body.Key=="human-female"?"zefir-female":"zefir--"+body.Key;
        var profile=new MountBakeProfile{Key=key,Name="Zefir ("+body.Name+")",BaseProfileKey="zefir",VariantName="Native",RiderKey=body.Key,RiderName=body.Name,NativeRiderScale=body.NativeScale,CommandKey="zefir",RiderSetupId=body.SetupId,RiderPartCount=count,MountSetupId=NativeSetupId,MountScale=scale,Parts=riderReference.Parts.Take(count).Select(ClonePart).ToList()};
        for(int part=0;part<carrier.Parts.Count;part++)
        {
            var native=carrier.DefaultScale.Count>part?carrier.DefaultScale[part]:Vector3.One;native*=scale;
            profile.Parts.Add(new(){MeshId=carrier.Parts[part],Scale=A(native)});
        }
        foreach(var gait in Gaits)
        {
            var source=(Animation)engine.Read(gait.Animation);ValidateNativeClip(source,carrier.Parts.Count);
            var clip=new MountBakeClip{Name=gait.Name,Command=gait.Command,Fps=gait.Fps,FrameCount=source.PartFrames.Count,Velocity=Velocity(source,gait.Fps,scale)};
            foreach(var frame in source.PartFrames)
            {
                var foot=NativeMatrix(frame.Frames[FootPartIndex],scale);var poses=localRider.Select(p=>ZefirHangingPose.Pose(p*foot)).ToList();
                poses.AddRange(frame.Frames.Select(p=>new TransformEdit{Position=A(p.Origin*scale),Rotation=A(p.Orientation)}));clip.Frames.Add(poses);
            }
            profile.Clips.Add(clip);
        }
        var meshVertices=new Dictionary<uint,Vector3[]>();
        Vector3[] Vertices(uint id)=>id==0?[]:meshVertices.TryGetValue(id,out var value)?value:meshVertices[id]=((GfxObj)engine.Read(id)).VertexArray.Vertices.Values.Select(v=>v.Origin).ToArray();
        float Minimum(List<TransformEdit> frame,int from,int to)
        {
            float minimum=float.PositiveInfinity;
            for(int part=from;part<to;part++)
            {
                var transform=ZefirHangingPose.Matrix(frame[part]);minimum=Math.Min(minimum,transform.Translation.Z);
                // A live outfit can expose the native setup part instead of the
                // neutral CharGen-composed reference. Bound both complete sets,
                // including helper slots, without changing body size or poses.
                uint referenceMesh=profile.Parts[part].MeshId,nativeMesh=part<count?rider.Parts[part].DataId:referenceMesh;
                foreach(uint meshId in referenceMesh==nativeMesh?new[]{referenceMesh}:new[]{referenceMesh,nativeMesh})
                foreach(var vertex in Vertices(meshId))minimum=Math.Min(minimum,Vector3.Transform(vertex*V(profile.Parts[part].Scale),transform).Z);
            }
            return minimum;
        }
        float minimum=profile.Clips.SelectMany(c=>c.Frames).Min(f=>Minimum(f,0,f.Count));float lift=Math.Max(0,clearance-minimum);
        if(!float.IsFinite(lift)||lift>6)throw new InvalidDataException("The native hanging body requires an excessive hover lift.");
        foreach(var pose in profile.Clips.SelectMany(c=>c.Frames).SelectMany(f=>f))pose.Position[2]+=lift;
        ZefirGripBinding Bind(ZefirHangingPose.Arm arm,int target)=>new(arm.HoldingKey,arm.Hand,arm.Shoulder,arm.Elbow,A(arm.NativeGripPoint),anchors[target]);
        var left=Bind(fit.Left,fit.LeftTarget);var right=Bind(fit.Right,fit.RightTarget);var proof=new List<ZefirClipProof>();
        foreach(var clip in profile.Clips)
        {
            var source=(Animation)engine.Read(Gaits.Single(g=>g.Command==clip.Command).Animation);float handError=0,boneError=0,minRider=float.PositiveInfinity,step=0,loop=0;double angular=0,loopAngular=0;
            foreach(var frame in clip.Frames)
            {
                foreach(var binding in new[]{left,right})
                {
                    var palm=Vector3.Transform(V(binding.NativeHandLocalPoint)*body.NativeScale,ZefirHangingPose.Matrix(frame[binding.HandPart]));var target=Vector3.Transform(V(binding.Foot.LocalPoint)*scale,ZefirHangingPose.Matrix(frame[count+binding.Foot.Part]));handError=Math.Max(handError,Vector3.Distance(palm,target));
                }
                foreach(var bone in nativeBones)boneError=Math.Max(boneError,Math.Abs(Vector3.Distance(V(frame[bone.ParentPart].Position),V(frame[bone.ChildPart].Position))-bone.ExpectedNativeScaledLength));
                minRider=Math.Min(minRider,Minimum(frame,0,count));
            }
            for(int part=0;part<count;part++)
            {
                for(int frame=1;frame<clip.Frames.Count;frame++){step=Math.Max(step,Vector3.Distance(V(clip.Frames[frame][part].Position),V(clip.Frames[frame-1][part].Position)));angular=Math.Max(angular,Angle(clip.Frames[frame][part].Rotation,clip.Frames[frame-1][part].Rotation));}
                loop=Math.Max(loop,Vector3.Distance(V(clip.Frames[^1][part].Position),V(clip.Frames[0][part].Position)));loopAngular=Math.Max(loopAngular,Angle(clip.Frames[^1][part].Rotation,clip.Frames[0][part].Rotation));
            }
            if(handError>.00005f||boneError>.00002f||minRider<clearance-.00005f)throw new InvalidDataException("The generated hanging clip violates native hand contact, anatomy or ground clearance.");
            proof.Add(new(clip.Name,clip.Command,source.Id,clip.Frames.Count,clip.Fps,A(RootDisplacement(source)),clip.Velocity,handError,boneError,minRider,step,loop,angular,loopAngular));
        }
        var report=new ZefirHangingReport(key,body.SetupId,count,body.NativeScale,NativeSetupId,NativeMotionTableId,sourceReady.Clip.Id,sourceReady.Frame,scale,lift,clearance,"Uniformly scaled native Zefir grounded spheres; visual-only hover offset",true,carrier.Spheres.Select(s=>new ZefirCollisionSphere(A(s.Origin),s.Radius,A(s.Origin*scale),s.Radius*scale)).ToList(),left,right,fit.ExtraParents,nativeBones,fit.MaximumElbowBend,proof);
        return new(profile,report);
    }

    public static IReadOnlyDictionary<string,string> SourceAssetHashes(Engine engine,MountBakeProfile profile)
    {
        var body=MountRiderBodies.Read(engine).Single(b=>b.SetupId==profile.RiderSetupId);var ready=ReadRiderReady(engine,body);
        return new[]{NativeSetupId,NativeMotionTableId,NativeIdleId,NativeFlightId,ready.Clip.Id,body.SetupId,body.MotionTableId}.Concat(((Setup)engine.Read(NativeSetupId)).Parts.Select(p=>p.DataId)).Distinct().ToDictionary(id=>$"native-zefir/{id:X8}",id=>engine.Dats.Portal.TryGetFileBytes(id,out var bytes)?Convert.ToHexString(SHA256.HashData(bytes)):throw new InvalidDataException("Missing native Zefir provenance record."));
    }
    private static (Animation Clip,int Frame) ReadRiderReady(Engine engine,MountRiderBody body)
    {
        var motion=(MotionTable)engine.Read(body.MotionTableId);int key=unchecked((int)((((uint)motion.DefaultStyle&0xffff)<<16)|(MountAssets.Ready&0xffff)));
        if(!motion.Cycles.TryGetValue(key,out var data)||data.Anims.Count==0)throw new InvalidDataException("The native rider has no grounded Ready cycle.");
        var segment=data.Anims[^1];var clip=(Animation)engine.Read(segment.AnimId);if(clip.NumParts!=body.PartCount||clip.PartFrames.Count==0)throw new InvalidDataException("The source Ready cycle has incompatible native body topology.");
        int frame=Math.Clamp(segment.LowFrame,0,clip.PartFrames.Count-1);return(clip,frame);
    }
    private static void ValidateNativeClip(Animation clip,int parts)
    {
        if(clip.NumParts!=parts||clip.PartFrames.Count!=15||clip.PartFrames.Any(f=>f.Frames.Count!=parts)||clip.PosFrames.Count!=0&&clip.PosFrames.Count!=15)throw new InvalidDataException("Unexpected native Zefir flight topology/frame count.");
    }
    private static Vector3 RootDisplacement(Animation clip){var total=Vector3.Zero;foreach(var frame in clip.PosFrames)total+=frame.Origin;return total;}
    private static float[] Velocity(Animation clip,float fps,float scale){var total=RootDisplacement(clip);if(Math.Abs(total.Z)>.0001f)throw new InvalidDataException("Zefir source motion requires an unsupported vertical travel policy.");var v=total*(fps/clip.PartFrames.Count)*scale;return[v.X,v.Y,0];}
    private static Matrix4x4 NativeMatrix(Frame frame,float scale){var m=Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(frame.Orientation));m.Translation=frame.Origin*scale;return m;}
    private static MountBakePart ClonePart(MountBakePart p)=>new(){MeshId=p.MeshId,Scale=[..p.Scale],ObjFile=p.ObjFile,Color=p.Color};
    private static Vector3 V(float[] v)=>ZefirHangingPose.V(v);
    private static float[] A(Vector3 v)=>ZefirHangingPose.A(v);
    private static float[] A(Quaternion q)=>ZefirHangingPose.A(q);
    private static double Angle(float[] a,float[] b)
    {
        double na=Math.Sqrt(a.Sum(v=>(double)v*v)),nb=Math.Sqrt(b.Sum(v=>(double)v*v)),minus=0,plus=0;
        for(int i=0;i<4;i++){double x=a[i]/na,y=b[i]/nb;minus+=(x-y)*(x-y);plus+=(x+y)*(x+y);}return 4*Math.Asin(Math.Min(1,Math.Sqrt(Math.Min(minus,plus))*.5));
    }
}
