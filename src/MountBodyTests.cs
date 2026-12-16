using System.Text.Json;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

/// <summary>Read-only native-body inventory and portable index/selection regressions; no DAT copies.</summary>
public static class MountBodyTests
{
    public static IReadOnlyList<string> Run(string source,string indexPath,string newFolder)
    {
        if(Directory.Exists(newFolder)||File.Exists(newFolder))throw new IOException("Choose a new body-test output folder.");
        Directory.CreateDirectory(newFolder);var checks=new List<string>();
        void Check(bool value,string name){if(!value)throw new InvalidDataException("Native rider test failed: "+name);checks.Add(name);}
        void Reject(Action action,string name)
        {
            bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or IOException or JsonException){rejected=true;}
            Check(rejected,name);
        }
        using var engine=new Engine(source);var bodies=MountRiderBodies.Read(engine);
        Check(bodies.Count==28&&bodies.Select(b=>b.SetupId).Distinct().Count()==28&&bodies.Select(b=>b.Key).Distinct().Count()==28,"Actual CharGen plus current barber policy yields28 unique legal native bodies");
        Check(bodies.All(b=>b.HeritageId is >=1 and <=11&&b.SetupId is not (0x02001A20 or 0x02001A21)),"Both actual Olthoi forms are excluded without replacing nonhuman meshes");
        Check(bodies.Count(b=>b.Key.EndsWith("-no-crown")||b.Key.EndsWith("-no-flame"))==8,"All eight current no-crown/no-flame barber bodies have exact setup identities");
        foreach(var body in bodies)
        {
            var rig=(Setup)engine.Read(body.SetupId);
            Check(body.PartCount==rig.Parts.Count&&body.DefaultScriptId==rig.DefaultScript.DataId&&rig.HoldingLocations.Count>0,$"{body.Key}: native part count, holding slots and actual startup policy survive catalog discovery");
        }
        Check(bodies.Single(b=>b.Key=="lugian-male").NativeScale==1.3f&&bodies.Single(b=>b.Key=="gear-knight-male").NativeScale==1.2f,"Large native CharGen scales remain unclamped");
        Check(bodies.Where(b=>b.HeritageId==9).All(b=>b.RawMotionTableId!=b.MotionTableId&&b.MotionTableId is 0x0900020E or 0x0900020D),"Empyrean sampling explicitly uses grounded motion tables while preserving raw floating identity");
        Check(bodies.Single(b=>b.Key=="umbraen-male-no-crown").DefaultScriptId==0x330012BB&&bodies.Where(b=>b.Key.Contains("-no-flame")).All(b=>b.DefaultScriptId==0),"No-crown Umbraen body glow survives while no-flame Undead effects remain absent");

        var index=MountBakeBundles.Load(indexPath);var summaries=MountAssets.Profiles(indexPath);
        Check(index.BodyPacks.Count>=2&&summaries.Count==index.BodyPacks.Sum(b=>b.Profiles.Count),"Real multi-body index exposes every declared profile without inline animation payloads");
        Check(summaries.All(p=>p.Clips.All(c=>c.Frames.Count==0&&c.FrameCount>0)),"Body-picker summaries retain all actual frame counts and no frame arrays");
        foreach(var body in index.BodyPacks)
        {
            var selected=new MountProfileSequence(indexPath,"rider:"+body.RiderKey);
            Check(selected.Count==body.Profiles.Count&&selected.All(p=>p.RiderSetupId==body.RiderSetupId&&p.RiderKey==body.RiderKey&&p.Clips.All(c=>c.Frames.Count>0)),$"{body.RiderKey}: rider selector imports only the matching hashed native-body payload");
        }
        var first=summaries[0];var exact=new MountProfileSequence(indexPath,first.Key);
        Check(exact.Count==1&&exact.Single().Key==first.Key,"Exact profile selection remains distinct from all-mounts body selection");
        Reject(()=>_ = new MountProfileSequence(indexPath,"rider:not-a-native-body"),"Unknown native-body selections fail before creating a project");

        // Bind one genuine body file into a disposable index. Alter only its UI
        // summary and require the importer to reject disagreement with its hash.
        var bodyEntry=index.BodyPacks[0];string originalFolder=Path.GetDirectoryName(Path.GetFullPath(indexPath))!;
        string copied=Engine.SafePath(newFolder,bodyEntry.File);Directory.CreateDirectory(Path.GetDirectoryName(copied)!);
        File.Copy(Engine.SafePath(originalFolder,bodyEntry.File),copied);
        string originalHash=Engine.Hash(Engine.SafePath(originalFolder,bodyEntry.File));
        var one=new MountBakeBundle{SourcePortalHash=index.SourcePortalHash,BodyPacks=[bodyEntry]};
        string clean=JsonSerializer.Serialize(one,JsonFiles.Options);
        void BadIndex(string name,Action<MountBakeBundle> change)
        {
            var altered=JsonSerializer.Deserialize<MountBakeBundle>(clean,JsonFiles.Options)!;change(altered);
            string path=Path.Combine(newFolder,name+".json");JsonFiles.Write(path,altered);
            Reject(()=>_ = new MountProfileSequence(path,"all").ToArray(),name+" is rejected rather than silently importing a different body or clip");
        }
        BadIndex("wrong-summary-label",b=>b.BodyPacks[0].Profiles[0].RiderName+=" altered");
        BadIndex("wrong-summary-period",b=>b.BodyPacks[0].Profiles[0].Clips[0].FrameCount++);
        BadIndex("wrong-body-file-hash",b=>b.BodyPacks[0].Sha256=new string('0',64));
        BadIndex("escaping-body-file",b=>b.BodyPacks[0].File="../outside.json");
        Check(Engine.Hash(Engine.SafePath(originalFolder,bodyEntry.File))==originalHash,"Index rejection tests leave the genuine source body payload unchanged");
        JsonFiles.Write(Path.Combine(newFolder,"body-test-results.json"),new{Passed=true,Checks=checks});return checks;
    }
}
