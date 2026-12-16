using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using Animation=DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

/// <summary>Native hanging API regressions and fail-before-export guards; no DAT copies.</summary>
public static class ZefirMountBakeTests
{
    public static IReadOnlyList<string> Run(string source,string nativeBodyBake,string newFolder)
    {
        if(Directory.Exists(newFolder)||File.Exists(newFolder))throw new IOException("Choose a new hanging-test output folder.");
        Directory.CreateDirectory(newFolder);var checks=new List<string>();
        void Check(bool value,string name){if(!value)throw new InvalidDataException("Zefir bake test failed: "+name);checks.Add(name);}
        void Reject(Action action,string name){bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or ArgumentException){rejected=true;}Check(rejected,name);}
        string inputHash=Engine.Hash(nativeBodyBake);var document=MountAssets.Load(nativeBodyBake);var reference=document.Profiles.Single(p=>p.BaseProfileKey=="gromnie");string saved=JsonSerializer.Serialize(reference,JsonFiles.Options);
        using var engine=new Engine(source);var body=(Setup)engine.Read(reference.RiderSetupId);byte[] bodyBytes=Engine.Pack(body);
        var first=ZefirMountBake.CreateProfile(engine,reference);var second=ZefirMountBake.CreateProfile(engine,reference);
        Check(JsonSerializer.Serialize(first,JsonFiles.Options)==JsonSerializer.Serialize(second,JsonFiles.Options),"Repeated native source evaluation produces identical poses and proof metadata");
        Check(JsonSerializer.Serialize(reference,JsonFiles.Options)==saved,"Hanging evaluation does not mutate the supplied frozen seated body reference");
        Check(first.Profile.Parts.Take(reference.RiderPartCount).Select((p,i)=>p.MeshId==reference.Parts[i].MeshId&&p.Scale.SequenceEqual(reference.Parts[i].Scale)).All(v=>v),"Every original CharGen-composed rider mesh and exact native scale is retained");
        Check(first.Profile.Parts.Count==reference.RiderPartCount+9&&first.Profile.Parts.Skip(reference.RiderPartCount).All(p=>p.ObjFile==null),"Actual nine-part Zefir suffix contains no procedural carrier geometry");
        Check(first.Profile.Clips.Select(c=>c.Frames.Count).SequenceEqual(new[]{15,15,15})&&first.Profile.Clips.Select(c=>c.Fps).SequenceEqual(new[]{9f,15f,30f}),"Native idle/walk/run periods and 9/15/30FPS remain unchanged");
        Check(first.Report.NativeBones.All(b=>Math.Abs(b.SourceLength*reference.NativeRiderScale-b.ExpectedNativeScaledLength)<1e-6f),"Bone length proof derives independently from actual Ready animation and CharGen percentage");
        Check(first.Report.NativeHelperPrimaryParents[27]==10&&first.Report.NativeHelperPrimaryParents[28]==13&&first.Report.NativeHelperPrimaryParents[17]==0,"Shoulder helper frames follow native arms while pelvis/tail helpers retain their native parent");
        Check(first.Report.Clips.All(c=>c.MaximumHandAnchorError<.00005&&c.MaximumBoneLengthError<.00002&&c.MinimumRiderZ>=.19995f&&c.Velocity[2]==0),"Every stored frame retains bounded palm contact, source anatomy and grounded visual clearance");
        string report=Path.Combine(newFolder,"hanging-report.json");JsonFiles.Write(report,first.Report);using(var json=JsonDocument.Parse(File.ReadAllText(report)))
        {
            Check(json.RootElement.GetProperty("LeftGrip").GetProperty("Foot").GetProperty("LocalPoint").GetArrayLength()==3&&json.RootElement.GetProperty("GroundedSpheres")[0].GetProperty("ScaledCenter").GetArrayLength()==3,"Saved proof coordinates contain numeric XYZ arrays rather than empty Numerics objects");
        }
        foreach(float scale in new[]{0f,-1f,float.NaN,float.PositiveInfinity,9f})Reject(()=>ZefirMountBake.CreateProfile(engine,reference,new(){MountScale=scale}),"Invalid carrier scale "+scale+" fails before any project is exported");
        foreach(float clearance in new[]{0f,-1f,float.NaN,float.PositiveInfinity,3f})Reject(()=>ZefirMountBake.CreateProfile(engine,reference,new(){MinimumGroundClearance=clearance}),"Invalid ground clearance "+clearance+" fails before export");
        MountBakeProfile Changed(Action<MountBakeProfile> edit){var value=JsonSerializer.Deserialize<MountBakeProfile>(saved,JsonFiles.Options)!;edit(value);return value;}
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>p.NativeRiderScale=float.NaN)),"Nonfinite rider identity scale is rejected");
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>p.RiderKey="wrong-native-body")),"Mismatched native rider key is rejected");
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>p.RiderPartCount--)),"Incomplete source body topology is rejected");
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>p.Parts[0].Scale=[float.NaN,1,1])),"Nonfinite native part scale is rejected");
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>p.Parts[0].Scale=[1,1])),"Incomplete native part scale is rejected");
        Reject(()=>ZefirMountBake.CreateProfile(engine,Changed(p=>{foreach(var part in p.Parts.Take(p.RiderPartCount))part.Scale=part.Scale.Select(v=>v*1.3203f).ToArray();})),"Historical whole-rider game enlargement cannot replace exact native CharGen size");
        var clip=(Animation)engine.Read(first.Report.RiderReadyAnimationId);var ready=clip.PartFrames[first.Report.RiderReadyFrame].Frames.Select(f=>new TransformEdit{Position=ZefirHangingPose.A(f.Origin*reference.NativeRiderScale),Rotation=ZefirHangingPose.A(f.Orientation)}).ToList();
        Reject(()=>ZefirHangingPose.Fit(body,ready,reference.NativeRiderScale,new(-10,0,3),new(10,0,3)),"Unreachable two-hand grip fails without stretching source arm lengths");
        var clone=new Setup();clone.Unpack(new DatBinReader(bodyBytes));clone.ParentIndex[27]=27;
        Vector3 Foot(ZefirGripBinding grip)
        {
            var native=(Animation)engine.Read(ZefirMountBake.NativeIdleId);var frame=native.PartFrames[0].Frames[grip.Foot.Part];var position=frame.Origin*first.Report.MountScale;
            return Vector3.Transform(ZefirHangingPose.V(grip.Foot.LocalPoint)*first.Report.MountScale,Quaternion.Normalize(frame.Orientation))+position;
        }
        Reject(()=>ZefirHangingPose.Fit(clone,ready,reference.NativeRiderScale,Foot(first.Report.LeftGrip),Foot(first.Report.RightGrip)),"Cyclic native helper attachment parent is rejected before publication");
        Check(Engine.Pack(body).SequenceEqual(bodyBytes)&&Engine.Hash(nativeBodyBake)==inputHash,"All source setup bytes and the frozen input body pack remain unchanged");
        Check(!File.Exists(Path.Combine(newFolder,"project.json")),"Failure-guard tests publish no project manifest or DAT files");
        JsonFiles.Write(Path.Combine(newFolder,"zefir-bake-tests.json"),new{Passed=true,DatBuilds=0,SourceInputHash=inputHash,Checks=checks});return checks;
    }
}
