using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;

namespace ACAssetTool;

/// <summary>Real staged-record and registry proof; no DAT writes.</summary>
public static class MountFlightAssetTests
{
    public static IReadOnlyList<string> Run(string source,string projectFolder,string newFolder,string? baselineFolder=null)
    {
        if(Directory.Exists(newFolder)||File.Exists(newFolder))throw new IOException("Choose a new flight-test report folder.");
        Engine.RejectReparseAncestors(newFolder);Directory.CreateDirectory(newFolder);
        var checks=new List<string>();
        void Check(bool value,string message){if(!value)throw new InvalidDataException("Flight asset test failed: "+message);checks.Add(message);}
        void Reject(Action action,string message){bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or IOException or ArgumentException){rejected=true;}Check(rejected,message);}
        string manifest=Engine.SafePath(projectFolder,"project.json"),initialHash=Engine.Hash(manifest),audit=Engine.SafePath(projectFolder,"mount-flight-authoring.json"),auditHash=Engine.Hash(audit);
        var project=JsonFiles.Read<AssetProject>(manifest);
        using var engine=new Engine(source);
        var objects=engine.PreviewObjects(projectFolder).ToDictionary(p=>p.Key,p=>p.Value);
        var roots=project.Records.Where(MountFlightAssets.IsZefirRoot).ToArray();
        var bases=roots.Where(r=>r.GeneratedTopology!.SharedFromSetupId==null).ToArray();
        var flights=project.Records.Where(r=>r.FlightMotion!=null).ToArray();
        Check(bases.Length>0&&flights.Length==bases.Length,"Exactly one private alternate table exists for each native Zefir body.");
        Check(roots.All(r=>r.GeneratedTopology!.FlightMotionTableId!=null),"Every native/look Zefir setup has an alternate flight binding.");
        Check(project.Records.Where(r=>r.GeneratedTopology?.FlightMotionTableId!=null).All(MountFlightAssets.IsZefirRoot),"Other mount forms have no flight metadata.");
        var byId=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id));
        foreach(var basis in bases)
        {
            var t=basis.GeneratedTopology!;var normal=(MotionTable)objects[JsonFiles.Id(basis.Rig!.DefaultMotionTable)];var flying=(MotionTable)objects[JsonFiles.Id(t.FlightMotionTableId!)];
            Check(normal.Id!=flying.Id&&flying.Cycles.Count==4&&flying.Modifiers.Count==4,$"{t.RiderKey}: flight table is separate and retains four cycles/four modifiers.");
            Check(normal.Cycles.Keys.SequenceEqual(flying.Cycles.Keys)&&normal.Cycles.All(p=>MotionEqual(p.Value,flying.Cycles[p.Key])),$"{t.RiderKey}: every cycle, velocity, clip ID, FPS and frame range is unchanged.");
            Check(new[]{13,14}.All(k=>MotionEqual(normal.Modifiers[k],flying.Modifiers[k])),$"{t.RiderKey}: native left/right turning is unchanged.");
            Check(flying.Modifiers[15].Flags==MotionDataFlags.HasVelocity&&flying.Modifiers[15].Velocity==Vector3.UnitZ&&flying.Modifiers[16].Velocity==-Vector3.UnitZ&&normal.Modifiers[15].Velocity.Z==0&&normal.Modifiers[16].Velocity.Z==0,$"{t.RiderKey}: only alternate strafe controls carry authored climb/descent +/-1m/s.");
            Check(((Setup)objects[JsonFiles.Id(basis.Id)]).DefaultMotionTable.DataId==normal.Id,$"{t.RiderKey}: default setup still selects its original ground motion table.");
        }
        var first=flights[0];var actual=(MotionTable)objects[JsonFiles.Id(first.Id)];
        Vector3 saved=actual.Modifiers[15].Velocity;actual.Modifiers[15].Velocity=new(0,0,2);
        Reject(()=>MountFlightAssets.ValidateProject(project,objects),"An excessive authored climb rate is rejected.");actual.Modifiers[15].Velocity=saved;
        var cycle=actual.Cycles.First().Value;Vector3 cycleVelocity=cycle.Velocity;cycle.Velocity+=Vector3.UnitY;
        Reject(()=>MountFlightAssets.ValidateProject(project,objects),"Changing any forward/idle cycle data in an alternate table is rejected.");cycle.Velocity=cycleVelocity;
        string normalId=first.FlightMotion!.NormalMotionTableId;first.FlightMotion.NormalMotionTableId=first.Id;
        Reject(()=>MountFlightAssets.ValidateProject(project,objects),"An alternate table cannot claim itself as its normal source.");first.FlightMotion.NormalMotionTableId=normalId;
        bool allow=first.AllowBinaryEdit;first.AllowBinaryEdit=true;
        Reject(()=>MountFlightAssets.ValidateRecord(first,true),"Alternate tables cannot bypass preserved binary-template guards.");first.AllowBinaryEdit=allow;
        Reject(()=>MountFlightAssets.ValidateRecord(first,false),"An alternate table cannot use an existing source DAT ID.");
        var variant=roots.FirstOrDefault(r=>r.GeneratedTopology!.SharedFromSetupId!=null);
        if(variant!=null)
        {
            string? savedBinding=variant.GeneratedTopology!.FlightMotionTableId;variant.GeneratedTopology.FlightMotionTableId=null;
            Reject(()=>MountFlightAssets.ValidateProject(project,objects),"A color variant cannot silently lose its base body's flight binding.");variant.GeneratedTopology.FlightMotionTableId=savedBinding;
        }
        var other=project.Records.FirstOrDefault(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null&&!MountFlightAssets.IsZefirRoot(r));
        if(other!=null)
        {
            other.GeneratedTopology!.FlightMotionTableId=first.Id;
            Reject(()=>MountFlightAssets.ValidateRecord(other,true),"A non-Zefir form cannot acquire a flight binding.");other.GeneratedTopology.FlightMotionTableId=null;
        }
        MountFlightAssets.ValidateProject(project,objects);
        var repeat=MountFlightAssets.Enable(source,projectFolder,"zefir");
        Check(!repeat.Changed&&repeat.TableCount==flights.Length&&Engine.Hash(manifest)==initialHash&&Engine.Hash(audit)==auditHash,"Repeated enable is a byte-preserving no-op, including the audit.");
        Reject(()=>MountFlightAssets.Enable(source,projectFolder,"cow"),"Unsupported base keys fail atomically.");
        Check(Engine.Hash(manifest)==initialHash,"Rejected authoring leaves the actual project manifest unchanged.");
        var unsafeFolder=Path.Combine(newFolder,"unsafe-project");Directory.CreateDirectory(unsafeFolder);
        JsonFiles.Write(Path.Combine(unsafeFolder,"project.json"),new AssetProject{Records=[new(){Id="0x0200FFFF",Binary="../escape.bin"}]});
        string unsafeHash=Engine.Hash(Path.Combine(unsafeFolder,"project.json"));
        Reject(()=>MountFlightAssets.Enable(source,unsafeFolder,"zefir"),"Escaping binary paths are rejected before any project write.");
        Check(Engine.Hash(Path.Combine(unsafeFolder,"project.json"))==unsafeHash&&!File.Exists(Path.Combine(unsafeFolder,"mount-flight-authoring.json")),"Path rejection publishes neither changed metadata nor an audit.");
        var map=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id),r=>JsonFiles.Id(r.Id)^0x8000u);
        string sidecars=Path.Combine(newFolder,"mapped-sidecars");Directory.CreateDirectory(sidecars);MountAssets.WriteBindings(sidecars,project,map);
        using(var registry=JsonDocument.Parse(File.ReadAllText(Path.Combine(sidecars,"mounts.json"))))
        {
            var profiles=registry.RootElement.GetProperty("Profiles").EnumerateArray().ToArray();
            Check(profiles.Length==project.Records.Count(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null),"Registry retains every normal profile.");
            Check(profiles.Count(p=>p.TryGetProperty("FlightMotionTableId",out _))==roots.Length,"Only Zefir registry rows emit FlightMotionTableId; other rows omit it entirely.");
            Check(profiles.Where(p=>p.TryGetProperty("FlightMotionTableId",out _)).Select(p=>p.GetProperty("FlightMotionTableId").GetString()).Distinct().Count()==flights.Length,"Appearance variants share exactly one mapped alternate table per body.");
            var byKey=profiles.ToDictionary(p=>p.GetProperty("Key").GetString()!);
            Check(roots.All(r=>byKey[r.GeneratedTopology!.ProfileKey].GetProperty("FlightMotionTableId").GetString()==JsonFiles.Hex(map[JsonFiles.Id(r.GeneratedTopology.FlightMotionTableId!)]))&&roots.All(r=>byKey[r.GeneratedTopology!.ProfileKey].GetProperty("MotionTableId").GetString()==JsonFiles.Hex(map[JsonFiles.Id(r.Rig!.DefaultMotionTable)])),"Both normal and alternate registry references use destination ID remapping.");
        }
        using(var mapping=JsonDocument.Parse(File.ReadAllText(Path.Combine(sidecars,"mount-flight-bindings.json"))))
            Check(mapping.RootElement.GetProperty("Tables").GetArrayLength()==flights.Length&&mapping.RootElement.GetProperty("Bindings").GetArrayLength()==roots.Length,"The mapped flight audit covers every table and setup binding.");
        if(baselineFolder!=null)
        {
            var baseline=JsonFiles.Read<AssetProject>(Path.Combine(baselineFolder,"project.json"));
            Check(project.Records.Count==baseline.Records.Count+flights.Length&&project.Records.Take(baseline.Records.Count).Select(r=>r.Id).SequenceEqual(baseline.Records.Select(r=>r.Id)),"Only alternate tables were appended; all original record ordering and IDs are retained.");
            foreach(var record in baseline.Records)
            {
                var edited=byId[JsonFiles.Id(record.Id)];string? binding=edited.GeneratedTopology?.FlightMotionTableId;
                if(edited.GeneratedTopology!=null)edited.GeneratedTopology.FlightMotionTableId=null;
                bool identical=JsonSerializer.SerializeToUtf8Bytes(record,JsonFiles.Options).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(edited,JsonFiles.Options));
                if(edited.GeneratedTopology!=null)edited.GeneratedTopology.FlightMotionTableId=binding;
                if(!identical)throw new InvalidDataException("An original asset record changed: "+record.Id);
            }
            Check(true,"Every original normal motion table, rig, material, texture, palette and clip record is semantically byte-identical after removing the optional setup binding.");
            int linked=0;
            foreach(string file in Directory.EnumerateFiles(baselineFolder,"*",SearchOption.AllDirectories))
            {
                string relative=Path.GetRelativePath(baselineFolder,file);if(relative=="project.json")continue;
                string copy=Engine.SafePath(projectFolder,relative);
                if(!File.Exists(copy)||Engine.Hash(file)!=Engine.Hash(copy))throw new InvalidDataException("A linked source asset changed: "+relative);
                linked++;
            }
            Check(true,$"All {linked:N0} original linked files remain byte-identical, including every animation document and image.");
            using var authoring=JsonDocument.Parse(File.ReadAllText(audit));
            Check(authoring.RootElement.GetProperty("SourceProjectSha256").GetString()==Engine.Hash(Path.Combine(baselineFolder,"project.json")),"Authoring audit identifies the exact frozen baseline manifest.");
        }
        Check(Engine.Hash(manifest)==initialHash,"All successful and rejection tests leave the enabled project unchanged.");
        JsonFiles.Write(Path.Combine(newFolder,"mount-flight-test-results.json"),new{Passed=true,Checks=checks,NormalGroundTablesRetained=true,BaseBodies=bases.Length,FlightTables=flights.Length,FlightSetups=roots.Length,ProjectSha256=initialHash,Experimental=true,DatWrites=false});
        return checks;
    }

    private static bool MotionEqual(DatReaderWriter.Types.MotionData a,DatReaderWriter.Types.MotionData b)
    {
        return a.Flags==b.Flags&&a.Bitfield==b.Bitfield&&a.Velocity==b.Velocity&&a.Omega==b.Omega&&a.Anims.Count==b.Anims.Count&&a.Anims.Zip(b.Anims).All(p=>p.First.AnimId.DataId==p.Second.AnimId.DataId&&p.First.LowFrame==p.Second.LowFrame&&p.First.HighFrame==p.Second.HighFrame&&p.First.Framerate==p.Second.Framerate);
    }
}
