using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public MountFlightMotionEdit? FlightMotion {get;set;}
}

/// <summary>A private alternate table with the same clips/cycles as a validated Zefir base.</summary>
public sealed class MountFlightMotionEdit
{
    public int Version {get;set;}=1;
    public string OwnerSetupId {get;set;}="";
    public string NormalMotionTableId {get;set;}="";
}

public sealed record MountFlightAuthoringResult(bool Changed,int TableCount,int SetupCount,string AuditFile);

public static class MountFlightAssets
{
    public const uint NativeZefirSetup=0x0200049A;
    // Native sidestep speed can scale this authored rate up to 3m/s.
    public const float VerticalVelocity=1;

    public static MountFlightAuthoringResult Enable(string source,string projectFolder,string baseKey)
    {
        if(!string.Equals(baseKey,"zefir",StringComparison.Ordinal))throw new InvalidDataException("This experimental authoring mode supports only the exact base key 'zefir'.");
        source=Path.GetFullPath(source);projectFolder=Path.GetFullPath(projectFolder);
        Engine.RejectReparseAncestors(projectFolder);
        if(Within(projectFolder,source)||Within(source,projectFolder))throw new IOException("Use a separate editable asset project outside the source DAT directory.");
        string manifest=Engine.SafePath(projectFolder,"project.json"),audit=Engine.SafePath(projectFolder,"mount-flight-authoring.json");
        string before=Engine.Hash(manifest);
        var project=JsonFiles.Read<AssetProject>(manifest);
        if(project.Version is not (1 or 2)||project.RecordWorkspace||project.Records.Count==0)throw new InvalidDataException("Flight authoring requires a generated mount asset project, not a record workspace.");
        // Validate every path before loading any record or writing a document.
        foreach(var record in project.Records)_=Engine.SafePath(projectFolder,record.Binary);
        var selected=project.Records.Where(IsZefirRoot).ToArray();
        if(selected.Length==0)throw new InvalidDataException("No native Zefir setup roots are present. Import the Zefir mount first.");
        var bases=selected.Where(r=>r.GeneratedTopology!.SharedFromSetupId==null).ToArray();
        if(bases.Length==0||bases.Select(r=>r.GeneratedTopology!.RiderSetupId).Distinct().Count()!=bases.Length)throw new InvalidDataException("Each Zefir rider body needs exactly one nonvariant base setup.");
        using var engine=new Engine(source);
        foreach(var name in Engine.DatNames.Take(2))
            if(!project.SourceHashes.TryGetValue(name,out string? hash)||Engine.Hash(Path.Combine(source,name))!=hash)throw new InvalidDataException($"Source {name} differs from this project's export. Use the original matching source DATs.");
        var objects=engine.PreviewObjects(projectFolder).ToDictionary(p=>p.Key,p=>p.Value);
        var byId=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id));
        var existing=selected.Where(r=>r.GeneratedTopology!.FlightMotionTableId!=null).ToArray();
        if(existing.Length>0)
        {
            if(existing.Length!=selected.Length)throw new InvalidDataException("Existing Zefir flight bindings are incomplete. Restore the project before enabling flight again.");
            ValidateProject(project,objects);
            return new(false,project.Records.Count(r=>r.FlightMotion!=null),selected.Length,audit);
        }
        if(project.Records.Any(r=>r.FlightMotion!=null))throw new InvalidDataException("Unbound alternate flight tables exist. Restore the project before enabling flight.");
        var used=byId.Keys.ToHashSet();uint candidate=0x0900FFFF;
        uint Allocate()
        {
            while(candidate>0x09000000&&(used.Contains(candidate)||engine.Dats.Portal.Tree.HasFile(candidate)||engine.Dats.HighRes.Tree.HasFile(candidate)))candidate--;
            if(candidate==0x09000000)throw new InvalidDataException("No unused motion-table IDs remain.");
            used.Add(candidate);return candidate--;
        }
        var flightsByBase=new Dictionary<uint,string>();
        foreach(var basis in bases)
        {
            uint owner=JsonFiles.Id(basis.Id),normalId=JsonFiles.Id(basis.Rig!.DefaultMotionTable);
            var normal=byId.GetValueOrDefault(normalId)??throw new InvalidDataException("The normal Zefir table is absent from the project.");
            if(normal.Kind!=nameof(MotionTable)||normal.MotionTable==null||normal.GeneratedTopology?.Group!=basis.GeneratedTopology!.Group||normal.GeneratedTopology.OwnerSetupId!=basis.Id)throw new InvalidDataException("A flight table must derive from its base setup's own generated normal motion table.");
            uint id=Allocate();
            var record=new AssetRecord
            {
                Id=JsonFiles.Hex(id),SourceId=normal.SourceId??normal.Id,Kind=nameof(MotionTable),Binary=normal.Binary,BinaryHash=normal.BinaryHash,
                MotionTable=Clone(normal.MotionTable),FlightMotion=new(){OwnerSetupId=basis.Id,NormalMotionTableId=normal.Id}
            };
            foreach(int key in new[]{15,16})
            {
                var modifier=record.MotionTable.Modifiers.Single(m=>m.Key==key).Data;
                modifier.Velocity=[0,0,key==15?VerticalVelocity:-VerticalVelocity];
            }
            ValidateRecord(record,true);
            var table=Clone((MotionTable)objects[normalId]);table.Id=id;
            RigAnimationEditing.Apply(table,record,projectFolder);DatValidation.Validate(table);
            project.Records.Add(record);objects.Add(id,table);flightsByBase.Add(owner,record.Id);
        }
        foreach(var root in selected)
        {
            uint owner=JsonFiles.Id(root.GeneratedTopology!.SharedFromSetupId??root.Id);
            root.GeneratedTopology.FlightMotionTableId=flightsByBase.GetValueOrDefault(owner)??throw new InvalidDataException("A Zefir look references a base outside this project's Zefir set.");
        }
        MountAssets.ValidateProject(project,objects,engine);ValidateProject(project,objects);
        project.Notes.Add("Experimental flight alternate tables staged for Zefir only. Normal tables, geometry and clips are retained. In flight, native strafe-right/left selects climb/descent; authored velocity +/-1m/s can scale up to3m/s. Requires matching v0.14 client/server and runtime verification.");
        var report=new
        {
            Version=1,Experimental=true,SourceProjectSha256=before,BaseProfileKey="zefir",TableCount=bases.Length,SetupCount=selected.Length,
            AuthoredVerticalVelocity=VerticalVelocity,ScaledVerticalSpeedCeiling=3,
            Controls=new{SideStepRight="climb",SideStepLeft="descend"},
            Tables=project.Records.Where(r=>r.FlightMotion!=null).Select(r=>new{FlightMotionTableId=r.Id,r.FlightMotion!.OwnerSetupId,r.FlightMotion.NormalMotionTableId,r.SourceId,r.BinaryHash}).ToArray(),
            Bindings=selected.Select(r=>new{r.GeneratedTopology!.ProfileKey,SetupId=r.Id,r.GeneratedTopology.FlightMotionTableId,NormalMotionTableId=r.Rig!.DefaultMotionTable}).ToArray(),
            Note="No DATs or client executables changed. Build a new DAT copy; the matching experimental server controls no-gravity state and mode changes. No flight runtime claim is made by this authoring audit."
        };
        string token=Guid.NewGuid().ToString("N"),pending=Engine.SafePath(projectFolder,".flight-project-"+token+".json"),pendingAudit=Engine.SafePath(projectFolder,".flight-audit-"+token+".json");
        try
        {
            JsonFiles.Write(pending,project);JsonFiles.Write(pendingAudit,report);
            if(Engine.Hash(manifest)!=before)throw new IOException("The project changed while flight tables were being prepared. Reload and try again.");
            File.Move(pending,manifest,true);File.Move(pendingAudit,audit,true);
        }
        finally
        {
            if(File.Exists(pending))File.Delete(pending);
            if(File.Exists(pendingAudit))File.Delete(pendingAudit);
        }
        return new(true,bases.Length,selected.Length,audit);
    }

    internal static bool IsZefirRoot(AssetRecord r)=>r.Kind==nameof(Setup)&&r.GeneratedTopology is {MountSetupId:NativeZefirSetup,BaseProfileKey:"zefir"};

    internal static void ValidateRecord(AssetRecord record,bool privateStaged)
    {
        if(record.GeneratedTopology?.FlightMotionTableId is { } flight)
        {
            if(!IsZefirRoot(record)||record.GeneratedTopology.OwnerSetupId!=record.Id||(JsonFiles.Id(flight)>>24)!=9)throw new InvalidDataException("Only a native Zefir setup root may reference an alternate09 flight table.");
        }
        if(record.FlightMotion is not { } marker)return;
        if(!privateStaged||record.Kind!=nameof(MotionTable)||record.GeneratedTopology!=null||record.SourceId==null||record.RecordJson!=null||record.AllowBinaryEdit||record.MotionTable==null||marker.Version!=1||
            (JsonFiles.Id(marker.OwnerSetupId)>>24)!=2||(JsonFiles.Id(marker.NormalMotionTableId)>>24)!=9||JsonFiles.Id(marker.NormalMotionTableId)==JsonFiles.Id(record.Id))
            throw new InvalidDataException("A flight table requires a private unused motion-table ID, an intact source binary, and explicit base/normal-table ownership.");
    }

    internal static void ValidateProject(AssetProject project,IReadOnlyDictionary<uint,DBObj> objects)
    {
        var roots=project.Records.Where(r=>r.GeneratedTopology?.FlightMotionTableId!=null).ToArray();
        var flights=project.Records.Where(r=>r.FlightMotion!=null).ToArray();
        if(roots.Length==0&&flights.Length==0)return;
        var byId=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id));
        var bound=new HashSet<uint>();
        foreach(var root in roots)
        {
            ValidateRecord(root,root.SourceId!=null&&root.Id!=root.SourceId);
            var t=root.GeneratedTopology!;uint owner=JsonFiles.Id(t.SharedFromSetupId??root.Id),id=JsonFiles.Id(t.FlightMotionTableId!);
            if(!byId.TryGetValue(owner,out var basis)||!IsZefirRoot(basis)||basis.GeneratedTopology!.SharedFromSetupId!=null||basis.GeneratedTopology.FlightMotionTableId!=t.FlightMotionTableId||root.Rig?.DefaultMotionTable!=basis.Rig?.DefaultMotionTable||t.RiderSetupId!=basis.GeneratedTopology.RiderSetupId)
                throw new InvalidDataException("Each flight-enabled Zefir look must use its own base body's alternate and normal motion bindings.");
            if(!byId.TryGetValue(id,out var flight)||flight.FlightMotion is not { } marker||marker.OwnerSetupId!=basis.Id||marker.NormalMotionTableId!=basis.Rig!.DefaultMotionTable)
                throw new InvalidDataException("A Zefir alternate flight binding has no matching owned motion table.");
            bound.Add(id);
        }
        foreach(var flight in flights)
        {
            ValidateRecord(flight,flight.SourceId!=null&&flight.Id!=flight.SourceId);
            uint id=JsonFiles.Id(flight.Id);var marker=flight.FlightMotion!;
            if(!bound.Contains(id)||!byId.TryGetValue(JsonFiles.Id(marker.NormalMotionTableId),out var normal)||normal.Kind!=nameof(MotionTable)||normal.GeneratedTopology?.OwnerSetupId!=marker.OwnerSetupId||normal.FlightMotion!=null||normal.SourceId!=flight.SourceId||normal.Binary!=flight.Binary||normal.BinaryHash!=flight.BinaryHash||
                !objects.TryGetValue(JsonFiles.Id(normal.Id),out var normalObj)||normalObj is not MotionTable normalTable||!objects.TryGetValue(id,out var flightObj)||flightObj is not MotionTable actual)
                throw new InvalidDataException("An alternate flight table must retain its base table's source provenance and generated clip references.");
            var expected=Clone(normalTable);expected.Id=id;
            foreach(int key in new[]{15,16})
            {
                if(!expected.Modifiers.TryGetValue(key,out var modifier)||modifier.Flags!=MotionDataFlags.HasVelocity||modifier.Anims.Count!=0||modifier.Omega!=Vector3.Zero)throw new InvalidDataException("The source normal table has incompatible native strafe modifiers.");
                modifier.Velocity=new(0,0,key==15?VerticalVelocity:-VerticalVelocity);
            }
            if(!Engine.Pack(expected).SequenceEqual(Engine.Pack(actual)))throw new InvalidDataException("A flight alternate may change only the two native strafe modifier velocities to vertical+/-1; cycles, clips, turning and other data must exactly match its normal table.");
        }
        // A feature is installed per native body, so a newly added look cannot silently lose the mode.
        foreach(var basis in project.Records.Where(r=>IsZefirRoot(r)&&r.GeneratedTopology!.SharedFromSetupId==null&&r.GeneratedTopology.FlightMotionTableId!=null))
            if(project.Records.Any(r=>IsZefirRoot(r)&&r.GeneratedTopology!.SharedFromSetupId==basis.Id&&r.GeneratedTopology.FlightMotionTableId!=basis.GeneratedTopology!.FlightMotionTableId))
                throw new InvalidDataException("All appearance variants of a flight-enabled base must share its alternate flight table.");
    }

    internal static void WriteBindings(string folder,AssetProject project,IReadOnlyDictionary<uint,uint> map)
    {
        var roots=project.Records.Where(r=>r.GeneratedTopology?.FlightMotionTableId!=null).ToArray();
        if(roots.Length==0)return;
        JsonFiles.Write(Path.Combine(folder,"mount-flight-bindings.json"),new
        {
            Version=1,Experimental=true,AuthoredVerticalVelocity=VerticalVelocity,ScaledVerticalSpeedCeiling=3,
            Tables=project.Records.Where(r=>r.FlightMotion!=null).Select(r=>new{StagedFlightMotionTableId=r.Id,FlightMotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.Id)]),NormalMotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.FlightMotion!.NormalMotionTableId)]),OwnerSetupId=JsonFiles.Hex(map[JsonFiles.Id(r.FlightMotion.OwnerSetupId)])}).ToArray(),
            Bindings=roots.Select(r=>new{r.GeneratedTopology!.ProfileKey,StagedSetupId=r.Id,SetupId=JsonFiles.Hex(map[JsonFiles.Id(r.Id)]),NormalMotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.Rig!.DefaultMotionTable)]),FlightMotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.GeneratedTopology.FlightMotionTableId!)])}).ToArray(),
            Note="Alternate flight motion tables share the normal clips and replace only native strafe X velocity with vertical Z+/-1. Matching experimental client/server required; normal mount tables remain intact."
        });
    }

    private static T Clone<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value,JsonFiles.Options),JsonFiles.Options)!;
    private static MotionTable Clone(MotionTable value){var copy=new MotionTable();copy.Unpack(new DatBinReader(Engine.Pack(value)));copy.Id=value.Id;return copy;}
    private static bool Within(string child,string parent)=>child.Equals(parent,StringComparison.OrdinalIgnoreCase)||child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
}
