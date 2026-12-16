using System.Numerics;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

public static class MountDirectSeatingTests
{
    public static IReadOnlyList<string> Run(string source,string originalBake,string fittedBake)
    {
        var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidDataException("Direct-seat test failed: "+label);checks.Add(label);}
        var original=MountAssets.Load(originalBake);var fitted=MountAssets.Load(fittedBake);
        Check(original.SourcePortalHash==fitted.SourcePortalHash,"Direct seating retains the genuine original portal fingerprint");
        Check(fitted.Profiles.Count==32&&fitted.Profiles.Sum(p=>p.Clips.Count)==96,"Direct-seat pack contains32 male/female profiles and96 sampled clips");
        Check(original.PoseSourceHashes.All(p=>fitted.PoseSourceHashes.TryGetValue(p.Key,out var hash)&&hash==p.Value),"Every original game/sampler source hash remains unchanged");
        Check(fitted.PoseSourceHashes["Adapters/Direct-seat input bake.json"]==Engine.Hash(originalBake),"Direct-seat provenance binds the exact original bake bytes");
        using var engine=new Engine(source);
        foreach(var p in fitted.Profiles)
        {
            var prior=original.Profiles.Single(o=>o.Key==p.Key);var sourceMount=(Setup)engine.Read(p.MountSetupId);
            string key=p.Key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?p.Key[..^7]:p.Key;
            var retained=prior.Parts.Select((part,index)=>(part,index)).Where(v=>v.part.ObjFile==null).ToArray();
            Check(p.Parts.All(part=>part.ObjFile==null)&&p.Parts.Count==p.RiderPartCount+sourceMount.Parts.Count*(key=="carenziskates"?2:1),$"{p.Key}: every procedural tack slot is removed and exactly the native rider/mount actor slots remain");
            Check(p.RiderPartCount==34&&p.RiderSetupId==prior.RiderSetupId&&p.MountSetupId==prior.MountSetupId&&p.MountScale==prior.MountScale&&p.BaseProfileKey==key&&p.VariantName=="Native",$"{p.Key}: original body, collision scale, actor order and normalized base key retained");
            Check(p.Parts.Select((part,i)=>part.MeshId==retained[i].part.MeshId&&part.Scale.SequenceEqual(retained[i].part.Scale)).All(v=>v),$"{p.Key}: every retained native mesh ID and scale is identical");
            bool preserved=key is "asheron" or "baelzharon" or "festivuscarpet" or "isinduledisc";
            foreach(var clip in p.Clips)
            {
                var old=prior.Clips.Single(c=>c.Command==clip.Command);
                Check(clip.Fps==old.Fps&&clip.Frames.Count==old.Frames.Count&&clip.Velocity.SequenceEqual(old.Velocity),$"{p.Key}/{clip.Name}: native clip period, frame count and motion velocity retained");
                bool native=true,rigid=true,carry=true;
                for(int frame=0;frame<clip.Frames.Count;frame++)
                {
                    var a=old.Frames[frame];var b=clip.Frames[frame];
                    for(int part=p.RiderPartCount;part<b.Count;part++)native&=Same(a[retained[part].index],b[part]);
                    var aq=Quaternion.Inverse(Q(a[0].Rotation));var bq=Quaternion.Inverse(Q(b[0].Rotation));
                    for(int part=0;part<p.RiderPartCount;part++)
                    {
                        rigid&=Vector3.Distance(Vector3.Transform(V(a[part].Position)-V(a[0].Position),aq),Vector3.Transform(V(b[part].Position)-V(b[0].Position),bq))<.00002f;
                        rigid&=1-Math.Abs(Quaternion.Dot(Quaternion.Normalize(aq*Q(a[part].Rotation)),Quaternion.Normalize(bq*Q(b[part].Rotation))))<.000002f;
                        carry&=Same(a[part],b[part]);
                    }
                }
                Check(native,$"{p.Key}/{clip.Name}: every native mount/skate part transform is bit-identical to the original sampled gait");
                Check(rigid&&(!preserved||carry),$"{p.Key}/{clip.Name}: rider rig shape is unchanged; intended carry/platform poses remain byte-identical");
            }
        }
        checks.AddRange(MountDirectSeating.VerifyContacts(source,fittedBake));
        return checks;
    }
    private static bool Same(TransformEdit a,TransformEdit b)=>a.Position.SequenceEqual(b.Position)&&a.Rotation.SequenceEqual(b.Rotation);
    private static Vector3 V(float[] a)=>new(a[0],a[1],a[2]);
    private static Quaternion Q(float[] a)=>Quaternion.Normalize(new(a[0],a[1],a[2],a[3]));
}
