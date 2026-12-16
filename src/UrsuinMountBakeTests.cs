using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

public static class UrsuinMountBakeTests
{
    public static IReadOnlyList<string> Run(string source,string canonicalBake)
    {
        var checks=new List<string>();void Check(bool pass,string text){if(!pass)throw new InvalidDataException("Ursuin bake test failed: "+text);checks.Add(text);}
        var files=Directory.GetFiles(source,"client*.dat").Select(p=>(Path:p,Length:new FileInfo(p).Length,Modified:File.GetLastWriteTimeUtc(p))).ToArray();
        var doc=MountAssets.Load(canonicalBake);var refs=doc.Profiles.Where(p=>p.Key is "gromnie" or "gromnie-female").ToArray();Check(refs.Length==2,"Canonical male and female rider references are present");
        using var engine=new Engine(source);var native=(Setup)engine.Read(UrsuinMountBake.NativeSetupId);
        Check(native.Parts.Count==15,"Actual retail Ursuin setup02000925 contains15 native parts");
        Check(native.Height>0&&native.Radius>0&&native.StepUpHeight>0&&native.StepDownHeight>0&&native.Spheres.Count+native.CylSpheres.Count>0,"The genuine Ursuin has native grounded collision shapes and steps, not a zero-collider decorative setup");
        var hashes=UrsuinMountBake.SourceAssetHashes(engine);Check(hashes.Count==6&&hashes.Values.All(h=>h.Length==64),"Actual Ursuin setup, motion table and four native clip hashes are available for provenance");
        foreach(var reference in refs)
        {
            string before=JsonSerializer.Serialize(reference);var profile=UrsuinMountBake.CreateProfile(engine,reference);string label=reference.Key;
            Check(JsonSerializer.Serialize(reference)==before,label+": creating Ursuin leaves every source reference field untouched");
            Check(profile.MountSetupId==UrsuinMountBake.NativeSetupId&&profile.MountScale==1&&profile.BaseProfileKey=="ursuin",label+": Ursuin is the genuine native setup at natural adult scale, not another resized creature");
            Check(profile.RiderSetupId==reference.RiderSetupId&&profile.RiderPartCount==reference.RiderPartCount&&profile.Parts.Count==reference.RiderPartCount+15,label+": native rider prefix and all15 Ursuin slots remain in exact order");
            Check(profile.Parts.Take(reference.RiderPartCount).Select(p=>p.MeshId).SequenceEqual(reference.Parts.Take(reference.RiderPartCount).Select(p=>p.MeshId)),label+": every body-specific rider mesh is preserved");
            Check(profile.Parts.Take(reference.RiderPartCount).Select((p,i)=>p.Scale.SequenceEqual(reference.Parts[i].Scale)&&!ReferenceEquals(p.Scale,reference.Parts[i].Scale)).All(v=>v),label+": native rider scale values are preserved in independent arrays");
            Check(profile.Parts.Skip(reference.RiderPartCount).Select(p=>p.MeshId).SequenceEqual(native.Parts.Select(id=>(uint)id)),label+": Ursuin native suffix mesh IDs match the real source setup");
            Check(profile.Parts.All(p=>p.ObjFile==null)&&profile.Clips.Count==3,label+": no saddle geometry, hidden tack slots or unrelated clips are introduced");
            foreach(var gait in UrsuinMountBake.NativeGaits)
            {
                var clip=profile.Clips.Single(c=>c.Command==gait.Command);var animation=(Animation)engine.Read(gait.AnimationId);
                Check(clip.Fps==30&&clip.Frames.Count==animation.PartFrames.Count&&clip.FrameCount==clip.Frames.Count,label+"/"+gait.Name+": endpoint-exclusive count/summary and30FPS retain the actual native cycle duration");
                bool suffix=true;for(int f=0;f<clip.Frames.Count;f++)for(int p=0;p<15;p++){var a=animation.PartFrames[f].Frames[p];var b=clip.Frames[f][profile.RiderPartCount+p];suffix&=Bits(b.Position,[a.Origin.X,a.Origin.Y,a.Origin.Z])&&Bits(b.Rotation,[a.Orientation.X,a.Orientation.Y,a.Orientation.Z,a.Orientation.W]);}
                Check(suffix,label+"/"+gait.Name+": every native Ursuin part position/quaternion is bit-identical to the source and has no second root-motion application");
                var sum=Vector3.Zero;foreach(var frame in animation.PosFrames)sum+=frame.Origin;var expected=sum/(animation.PartFrames.Count/30f);
                Check(Vector3.Distance(expected,V(clip.Velocity))<.000002f,label+"/"+gait.Name+": source root displacement is transferred exactly once to motion velocity");
                Check(clip.Frames.All(f=>f.Count==profile.Parts.Count&&f.All(p=>p.Position.All(float.IsFinite)&&p.Rotation.All(float.IsFinite)&&Math.Abs(Q(p.Rotation).LengthSquared()-1)<.0001f)),label+"/"+gait.Name+": all combined transforms are finite and unit-rotation frames");
                var original=reference.Clips.Single(c=>c.Command==gait.Command).Frames[0];var adapted=clip.Frames[0];Matrix4x4.Invert(M(original[0]),out var inverseOriginal);Matrix4x4.Invert(M(adapted[0]),out var inverseAdapted);
                Check(Enumerable.Range(0,reference.RiderPartCount).All(i=>Near(M(original[i])*inverseOriginal,M(adapted[i])*inverseAdapted,.00002f)),label+"/"+gait.Name+": adaptation preserves each rider bone's articulation relative to its own native hip");
            }
            var perturbed=JsonSerializer.Deserialize<MountBakeProfile>(before)!;
            foreach(var clip in perturbed.Clips)for(int f=0;f<clip.Frames.Count;f++)for(int p=0;p<perturbed.RiderPartCount;p++){clip.Frames[f][p].Position[0]+=.3f*MathF.Sin(f*.37f);clip.Frames[f][p].Position[1]+=.4f*MathF.Cos(f*.23f);clip.Frames[f][p].Position[2]+=.2f*MathF.Sin(f*.41f);}
            var neutralized=UrsuinMountBake.CreateProfile(engine,perturbed);
            Check(profile.Clips.Select((c,i)=>c.Frames.Select((f,j)=>f.Take(profile.RiderPartCount).Select((p,k)=>Vector3.Distance(V(p.Position),V(neutralized.Clips[i].Frames[j][k].Position))<.00003f&&Math.Abs(Quaternion.Dot(Q(p.Rotation),Q(neutralized.Clips[i].Frames[j][k].Rotation)))>.99999f).All(v=>v)).All(v=>v)).All(v=>v),label+": arbitrary previous-mount rider translation/bobbing cancels rather than being added to Ursuin motion");
        }
        Check(files.All(f=>new FileInfo(f.Path).Length==f.Length&&File.GetLastWriteTimeUtc(f.Path)==f.Modified),"All source DAT lengths/timestamps remain unchanged after native profile generation");
        Check(UrsuinMountBake.NativeSeatPartIndex==0&&UrsuinMountBake.NativeSeatPolygon==16&&UrsuinMountBake.NativeSeatTriangle==0,"Back fitting receives an explicit actual Ursuin body triangle contact");
        return checks;
    }
    private static bool Bits(float[] a,float[] b)=>a.Length==b.Length&&a.Select((v,i)=>BitConverter.SingleToInt32Bits(v)==BitConverter.SingleToInt32Bits(b[i])).All(v=>v);
    private static Matrix4x4 M(TransformEdit t)=>Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Q(t.Rotation)))*Matrix4x4.CreateTranslation(V(t.Position));
    private static Vector3 V(float[] p)=>new(p[0],p[1],p[2]);
    private static Quaternion Q(float[] q)=>new(q[0],q[1],q[2],q[3]);
    private static bool Near(Matrix4x4 a,Matrix4x4 b,float tolerance)
    {
        float[] aa=[a.M11,a.M12,a.M13,a.M14,a.M21,a.M22,a.M23,a.M24,a.M31,a.M32,a.M33,a.M34,a.M41,a.M42,a.M43,a.M44],bb=[b.M11,b.M12,b.M13,b.M14,b.M21,b.M22,b.M23,b.M24,b.M31,b.M32,b.M33,b.M34,b.M41,b.M42,b.M43,b.M44];return aa.Zip(bb).All(p=>Math.Abs(p.First-p.Second)<=tolerance);
    }
}
