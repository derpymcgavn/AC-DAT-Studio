using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

/// <summary>Imports sampled single-actor mount assets. This does not implement server riding behavior.</summary>
public static partial class MountAssets
{
    public const uint NonCombat = 0x8000003D, Ready = 0x41000003, Walk = 0x45000005, Run = 0x44000007;
    public const uint Backward = 0x45000006, TurnRight = 0x6500000D, TurnLeft = 0x6500000E, SideStepRight = 0x6500000F, SideStepLeft = 0x65000010;
    public const int MaximumParts = 256;
    private static readonly HashSet<uint> Commands = [Ready,Walk,Run];

    public static MountBakeDocument Load(string bakePath)
    {
        if(MountBakeBundles.IsIndex(bakePath))return MountBakeBundles.Summary(bakePath);
        if(new FileInfo(bakePath).Length>256L*1024*1024)throw new InvalidDataException("The mount bake exceeds 256 MiB.");
        var options=new JsonSerializerOptions(JsonFiles.Options) {UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
        using var stream=File.OpenRead(bakePath);
        var doc=JsonSerializer.Deserialize<MountBakeDocument>(stream,options)??throw new InvalidDataException("The mount bake is empty.");
        if(doc.Version!=1||!HashString(doc.SourcePortalHash))throw new InvalidDataException("Expected mount bake version 1 and a source portal SHA-256.");
        if(doc.Profiles==null||doc.Profiles.Count is <1 or >128)throw new InvalidDataException("A mount bake needs 1–128 profiles.");
        if(doc.PoseSourceHashes==null||doc.PoseSourceHashes.Any(p=>string.IsNullOrWhiteSpace(p.Key)||!HashString(p.Value)))throw new InvalidDataException("Invalid pose-source provenance hash.");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in doc.Profiles)
        {
            if(p==null||string.IsNullOrWhiteSpace(p.Key)||p.Key.Length>100||p.Key.Equals("all",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(p.Name)||!keys.Add(p.Key))throw new InvalidDataException("Mount profile keys must be nonempty, unique, and different from the reserved key 'all'.");
            if(p.BaseProfileKey==null||p.BaseProfileKey.Length>100||string.IsNullOrWhiteSpace(p.VariantName)||p.VariantName.Length>100)throw new InvalidDataException("Mount base-profile and variant labels are invalid.");
            Positive(p.NativeRiderScale,"native rider scale");
            if(p.RiderKey==null||p.RiderKey.Length>100||p.RiderName==null||p.CommandKey==null||p.CommandKey.Length>100||p.SeatPartIndex is <0)throw new InvalidDataException("Invalid rider identity or explicit seat metadata.");
            if(p.SeatAnchorLocal!=null)Vector(p.SeatAnchorLocal,"native seat anchor");
            TypeId(p.RiderSetupId,2);TypeId(p.MountSetupId,2);Positive(p.MountScale,"mount collision scale");
            if(p.Parts==null||p.Parts.Count is <1 or >MaximumParts||p.RiderPartCount<1||p.RiderPartCount>=p.Parts.Count)throw new InvalidDataException("A mount needs rider slots followed by mount slots, at most 256 parts total.");
            foreach(var part in p.Parts)
            {
                if(part==null)throw new InvalidDataException("Missing mount part.");
                Vector(part.Scale,"part scale",true);
                if(part.MeshId!=0)TypeId(part.MeshId,1);
                if(part.ObjFile!=null)
                {
                    if(part.MeshId!=0||string.IsNullOrWhiteSpace(part.ObjFile))throw new InvalidDataException("An OBJ part uses MeshId zero and a relative OBJ filename.");
                    var path=Engine.SafePath(Path.GetDirectoryName(Path.GetFullPath(bakePath))!,part.ObjFile);
                    if(!File.Exists(path)||!Path.GetExtension(path).Equals(".obj",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("A mount OBJ file is missing or has the wrong extension.");
                    Meshes.Parse(path,1); // Validate before creating a project.
                }
                else if(part.Color!=null)throw new InvalidDataException("A solid Color belongs to an OBJ part.");
            }
            if(p.Clips==null||p.Clips.Count!=3)throw new InvalidDataException("Provide exactly idle, walk and run clips using Ready, WalkForward and RunForward.");
            var commands=new HashSet<uint>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var clip in p.Clips)
            {
                if(clip==null||!Commands.Contains(clip.Command)||!commands.Add(clip.Command)||string.IsNullOrWhiteSpace(clip.Name)||!names.Add(clip.Name))throw new InvalidDataException("Mount clips need unique names and the three supported motion commands.");
                if(!float.IsFinite(clip.Fps)||clip.Fps<=0||clip.Fps>240)throw new InvalidDataException("Mount clip FPS must be above zero and at most 240.");
                Vector(clip.Velocity,"motion velocity");
                if(clip.Frames==null||clip.Frames.Count is <1 or >20000||(long)clip.Frames.Count*p.Parts.Count>2000000)throw new InvalidDataException("Invalid or excessive mount clip frame count.");
                foreach(var frame in clip.Frames)
                {
                    if(frame==null||frame.Count!=p.Parts.Count)throw new InvalidDataException("Every baked frame must contain one transform for every part.");
                    foreach(var t in frame)ValidateTransform(t);
                }
            }
        }
        return doc;
    }

    public static IReadOnlyList<MountBakeProfile> Profiles(string bakePath)=>Load(bakePath).Profiles.Select(MountBakeBundles.ProfileSummary).ToList();

    public static AssetProject Import(string source,string bakePath,string profileKey,string newProjectFolder)
    {
        var profiles=new MountProfileSequence(bakePath,profileKey);var document=profiles.Summary;
        if(profiles.Count==0)throw new InvalidDataException("The mount profile was not found.");
        using var engine=new Engine(source);
        var bodies=MountRiderBodies.Read(engine).ToDictionary(b=>b.SetupId);
        if(!Engine.Hash(Path.Combine(engine.Source,"client_portal.dat")).Equals(document.SourcePortalHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The mount bake was sampled from a different source portal DAT.");
        string output=Path.GetFullPath(newProjectFolder);
        if(Directory.Exists(output)||File.Exists(output))throw new IOException("Choose a new mount project folder; existing folders are never overwritten.");
        if(Within(output,engine.Source))throw new IOException("Mount projects must be outside the source DAT folder.");
        string driveRoot=Path.GetPathRoot(output)!;_=Engine.SafePath(driveRoot,Path.GetRelativePath(driveRoot,output));
        var riders=new Dictionary<string,Setup>();var mounts=new Dictionary<string,Setup>();var meshIds=new HashSet<uint>();var nativeScripts=new HashSet<uint>();
        foreach(var profile in profiles)
        {
            var rider=(Setup)engine.Read(profile.RiderSetupId);var mount=(Setup)engine.Read(profile.MountSetupId);riders.Add(profile.Key,rider);mounts.Add(profile.Key,mount);
            if(rider.Parts.Count!=profile.RiderPartCount||profile.Parts.Count<rider.Parts.Count+mount.Parts.Count)throw new InvalidDataException("Baked rider/mount slot counts do not match the source setups.");
            if(!bodies.TryGetValue(profile.RiderSetupId,out var body)||body.PartCount!=profile.RiderPartCount||Math.Abs(body.NativeScale-profile.NativeRiderScale)>.0001f||profile.RiderKey.Length>0&&profile.RiderKey!=body.Key)throw new InvalidDataException("Baked rider identity/scale does not match a reviewed legal native body.");
            float sampledRiderScale=RiderScale(profile,rider);
            if(Math.Abs(sampledRiderScale-body.NativeScale)>.0002f)throw new InvalidDataException("The baked rider has game-normalized sizing rather than exact native CharGen size. Use a newly sampled native-body bundle; historical normalized bakes remain available with Studio0.11.");
            meshIds.UnionWith(profile.Parts.Select(p=>p.MeshId).Where(id=>id!=0));if(body.DefaultScriptId!=0)nativeScripts.Add(body.DefaultScriptId);
        }
        var meshes=new Dictionary<uint,GfxObj>();
        foreach(uint id in meshIds)meshes.Add(id,(GfxObj)engine.Read(id));
        uint meshTemplate=meshes.Keys.FirstOrDefault();if(meshTemplate==0)meshTemplate=engine.List("mesh").First();
        meshes.TryAdd(meshTemplate,(GfxObj)engine.Read(meshTemplate));
        uint animationTemplate=engine.List("animation").First();
        uint motionTemplate=engine.List("motion").First();
        _=engine.Read(animationTemplate);_=engine.Read(motionTemplate);
        // Export only visible mesh dependency graphs, not the original humanoid's entire motion library.
        string parent=Path.GetDirectoryName(output)!;Directory.CreateDirectory(parent);
        string staging=Path.Combine(parent,".acstudio-mount-"+Guid.NewGuid().ToString("N"));
        var project=engine.Export(meshes.Keys.Concat(nativeScripts),staging);var used=project.Records.Select(r=>JsonFiles.Id(r.Id)).ToHashSet();
        uint NewId(uint type)
        {
            uint first=type<<24,id=first|0xFFFF;
            while(id>first&&(used.Contains(id)||engine.Dats.Portal.Tree.HasFile(id)||engine.Dats.HighRes.Tree.HasFile(id)))id--;
            if(id==first)throw new InvalidDataException("No private mount staging IDs remain.");used.Add(id);return id;
        }
        AssetRecord Template(uint sourceId)
        {
            var obj=engine.Read(sourceId);uint id=NewId(sourceId>>24);
            var record=new AssetRecord {Id=JsonFiles.Hex(id),SourceId=JsonFiles.Hex(sourceId),Kind=obj.GetType().Name,Binary=$"records/{id:X8}.bin"};
            if(!engine.Dats.Portal.TryGetFileBytes(sourceId,out var bytes))throw new InvalidDataException("Mount templates must be portal records.");
            string path=Engine.SafePath(staging,record.Binary);File.WriteAllBytes(path,bytes);record.BinaryHash=Engine.Hash(path);project.Records.Add(record);return record;
        }
        AssetRecord? hidden=null;var roots=new List<string>();
        foreach(var profile in profiles)
        {
        var body=bodies[profile.RiderSetupId];profile.RiderKey=body.Key;profile.RiderName=body.Name;
        var rider=riders[profile.Key];var mount=mounts[profile.Key];var partIds=new List<string>();var geometry=new List<GfxObj?>();
        foreach(var part in profile.Parts)
        {
            if(part.ObjFile!=null)
            {
                uint surfaceTemplate=meshes[meshTemplate].Surfaces.FirstOrDefault()?.DataId??0;
                if(surfaceTemplate==0)surfaceTemplate=engine.List("material").First();
                var surface=Template(surfaceTemplate);surface.MountSolidColor=part.Color??0xFF583423;
                surface.Material=new MaterialEdit {TextureId=JsonFiles.Hex(0),PaletteId=JsonFiles.Hex(0),Diffuse=1,Translucency=1-((surface.MountSolidColor.Value>>24)&255)/255f};
                var mesh=Template(meshTemplate);mesh.GuidedSurfaces=[surface.Id];
                mesh.Mesh=$"mount/{JsonFiles.Id(mesh.Id):X8}.obj";Directory.CreateDirectory(Path.Combine(staging,"mount"));
                File.Copy(Engine.SafePath(Path.GetDirectoryName(Path.GetFullPath(bakePath))!,part.ObjFile),Engine.SafePath(staging,mesh.Mesh));mesh.MeshHash=null;
                var built=Copy(meshes[meshTemplate]);built.Surfaces=[JsonFiles.Id(surface.Id)];Meshes.Import(built,Engine.SafePath(staging,mesh.Mesh));DatValidation.Validate(built);geometry.Add(built);partIds.Add(mesh.Id);
            }
            else if(part.MeshId==0)
            {
                if(hidden==null){hidden=Template(meshTemplate);hidden.MountHiddenMesh=true;}
                partIds.Add(hidden.Id);geometry.Add(null);
            }
            else{partIds.Add(JsonFiles.Hex(part.MeshId));geometry.Add(meshes[part.MeshId]);}
        }
        var setup=Template(profile.MountSetupId);string group=Guid.NewGuid().ToString("N");
        var (min,max)=VisualBounds(profile,geometry);var center=(min+max)*0.5f;float radius=Math.Max(0.01f,(max-min).Length()*0.5f);
        GeneratedTopologyEdit Metadata()=>new() {Group=group,OwnerSetupId=setup.Id,ProfileKey=profile.Key,ProfileName=profile.Name,BaseProfileKey=string.IsNullOrWhiteSpace(profile.BaseProfileKey)?profile.Key:profile.BaseProfileKey,VariantName=profile.VariantName,RiderKey=body.Key,RiderName=body.Name,NativeRiderScale=body.NativeScale,RiderPartCount=profile.RiderPartCount,CommandKey=string.IsNullOrWhiteSpace(profile.CommandKey)?MountCommandKey(profile.Key,profile.RiderSetupId):profile.CommandKey,PartCount=profile.Parts.Count,RiderSetupId=profile.RiderSetupId,MountSetupId=profile.MountSetupId,CollisionScale=profile.MountScale,UseRiderCollision=UsesRiderCollision(profile.MountSetupId),BoundsCenter=[center.X,center.Y,center.Z],BoundsRadius=radius,PoseSourceHashes=new(profiles.CurrentPoseSourceHashes)};
        var motion=Template(motionTemplate);motion.GeneratedTopology=Metadata();
        motion.MotionTable=new MotionTableEdit {DefaultStyle=NonCombat,StyleDefaults=[new() {Style=NonCombat,Motion=Ready}]};
        string? idle=null;
        foreach(var clip in profile.Clips)
        {
            var anim=Template(animationTemplate);anim.GeneratedTopology=Metadata();
            anim.Animation=new AnimationEdit {PartCount=(uint)profile.Parts.Count,Frames=clip.Frames.Select(f=>new AnimationFrameEdit {SourceFrame=-1,Parts=f.Select(CloneTransform).ToList()}).ToList()};
            AnimationFrameDocuments.Externalize(staging,anim);
            if(clip.Command==Ready)idle=anim.Id;
            motion.MotionTable.Cycles.Add(new MotionEntryEdit {Key=CycleKey(clip.Command),Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasVelocity,Velocity=clip.Velocity.ToArray(),Animations=[new() {AnimationId=anim.Id,LowFrame=0,HighFrame=-1,Framerate=clip.Fps}]}});
        }
        var walking=motion.MotionTable.Cycles.Single(c=>c.Key==CycleKey(Walk)).Data;
        motion.MotionTable.Cycles.Add(new MotionEntryEdit {Key=CycleKey(Backward),Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasVelocity,Velocity=walking.Velocity.Select(v=>-v).ToArray(),Animations=[new() {AnimationId=walking.Animations[0].AnimationId,LowFrame=0,HighFrame=-1,Framerate=-walking.Animations[0].Framerate}]}});
        // Retail 09000001/0900001A use low-word fallback modifier keys with no animation segments.
        // Their omega signs are right=-Z/left=+Z; strafe right=+X/left=-X in AC setup space.
        motion.MotionTable.Modifiers=[
            new() {Key=13,Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasOmega,Omega=[0,0,-1.5f]}},
            new() {Key=14,Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasOmega,Omega=[0,0,1.5f]}},
            new() {Key=15,Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasVelocity,Velocity=[2,0,0]}},
            new() {Key=16,Data=new MotionDataEdit {Flags=(byte)MotionDataFlags.HasVelocity,Velocity=[-2,0,0]}}
        ];
        var idleFrame=profile.Clips.Single(c=>c.Command==Ready).Frames[0];
        setup.GeneratedTopology=Metadata();
        setup.Setup=new SetupEdit {Parts=partIds,DefaultScales=profile.Parts.Select(p=>p.Scale.ToArray()).ToList(),Height=Math.Max(mount.Height*profile.MountScale,max.Z),Radius=Math.Max(mount.Radius*profile.MountScale,Math.Max(max.X-min.X,max.Y-min.Y)*0.5f),StepUpHeight=mount.StepUpHeight*profile.MountScale,StepDownHeight=mount.StepDownHeight*profile.MountScale};
        if(setup.GeneratedTopology.UseRiderCollision){setup.Setup.StepUpHeight=rider.StepUpHeight*body.NativeScale;setup.Setup.StepDownHeight=rider.StepDownHeight*body.NativeScale;}
        var riderRecord=new AssetRecord();RigAnimationEditing.Export(rider,riderRecord);
        float riderScale=RiderScale(profile,rider);
        foreach(var attachment in riderRecord.Rig!.HoldingLocations.Concat(riderRecord.Rig.ConnectionPoints))attachment.Transform.Position=attachment.Transform.Position.Select(v=>v*riderScale).ToArray();
        setup.Rig=new RigEdit {ParentIndices=Enumerable.Repeat(-1,profile.Parts.Count).ToList(),PlacementFrames=[new() {Placement=(uint)Placement.Default,Parts=idleFrame.Select(CloneTransform).ToList()},new() {Placement=(uint)Placement.Resting,Parts=idleFrame.Select(CloneTransform).ToList()}],HoldingLocations=riderRecord.Rig!.HoldingLocations,ConnectionPoints=riderRecord.Rig.ConnectionPoints,DefaultAnimation=idle!,DefaultMotionTable=motion.Id};
        setup.Rig.DefaultScript=RiderStartupEffects.Prepare(engine,project,profile.RiderSetupId,profile.RiderPartCount,riderScale,Template)??JsonFiles.Hex(0);
        roots.Add(setup.Id);
        project.Notes.Add($"Generated mount profile '{profile.Name}' ({profile.Key}): rider slots first, {profile.Parts.Count} rigid parts, idle/walk/run in-place animation clips. Original template binaries and SHA-256 identities remain preserved.");
        }
        project.RootId=roots[0];project.RootIds=roots;
        project.Notes.Add("This pack supplies combined riding DAT assets. Build also writes mounts.json for the matching separate ACE mount patch; client and server must load the same generated DATs. Mount/dismount state, live player outfits and lifecycle handling require that patch and in-game retail-client verification. Mount suffix colors are isolated from rider dyes; race-game palette and tint permutations are not baked.");
        project.Notes.Add("Generated clips contain no source animation hooks or root movement. The rider's native startup particle script is privately copied and spatially scaled when present; no-crown/no-flame bodies retain their actual native effect policy. All part frames are in setup space; the parent array is flat. Source rider holding/connection indices and rotations are retained; their translations follow the sampled uniform rider scale. Held items still require in-game fitting and validation.");
        project.Notes.Add("Festivus carpet and Isin Dule disc use an explicit grounded collision proxy copied from their sampled rider's native body and scaled by that body's CharGen percentage, including step heights. Their decorative source collision is not suitable for actor movement; visual geometry, height and selection bounds remain baked mount data.");
        JsonFiles.Write(Path.Combine(staging,"mount-source.json"),new {document.Version,document.SourcePortalHash,document.PoseSourceHashes,Profiles=profiles.Select(profile=>new {profile.Key,profile.Name,BaseProfileKey=string.IsNullOrWhiteSpace(profile.BaseProfileKey)?profile.Key:profile.BaseProfileKey,profile.VariantName,profile.RiderKey,profile.RiderName,profile.NativeRiderScale,profile.CommandKey,profile.RiderSetupId,profile.MountSetupId,profile.MountScale,profile.RiderPartCount,Parts=profile.Parts.Count,Clips=profile.Clips.Select(c=>new {c.Name,c.Command,c.Fps,c.Velocity,Frames=c.Frames.Count})})});
        JsonFiles.Write(Path.Combine(staging,"project.json"),project);
        MountColorIsolation.Apply(source,staging);
        project=JsonFiles.Read<AssetProject>(Path.Combine(staging,"project.json"));
        // Color isolation is required initialization, rather than a user change to offer for Undo.
        project.GuidedUndoFile=null;JsonFiles.Write(Path.Combine(staging,"project.json"),project);
        _=engine.PreviewObjects(staging); // Complete group, dependency, geometry and binary-source validation before publishing.
        Directory.Move(staging,output);return project;
    }

    internal static void ValidateRecord(AssetRecord record,bool privateStaged)
    {
        if(record.GeneratedTopology==null&&!record.MountHiddenMesh&&record.MountSolidColor==null)return;
        if(!privateStaged||record.SourceId==null||record.AllowBinaryEdit||record.RecordJson!=null)throw new InvalidDataException("Generated mount assets require unused private staged IDs and intact source-template binaries.");
        if(record.MountHiddenMesh&&record.Kind!=nameof(GfxObj)||record.MountSolidColor!=null&&record.Kind!=nameof(Surface))throw new InvalidDataException("Mount mesh/material metadata has the wrong record type.");
        if(record.MountHiddenMesh&&(record.Mesh!=null||record.GuidedSurfaces!=null))throw new InvalidDataException("A hidden mount mesh cannot also import drawing geometry.");
        if(record.GeneratedTopology is not { } t)return;
        if(t.Version!=1||!Guid.TryParseExact(t.Group,"N",out _)||t.PartCount is <2 or >MaximumParts||string.IsNullOrWhiteSpace(t.ProfileKey))throw new InvalidDataException("Invalid generated topology metadata.");
        if(t.SharedFromSetupId!=null&&(record.Kind!=nameof(Setup)||JsonFiles.Id(t.SharedFromSetupId)==JsonFiles.Id(record.Id)))throw new InvalidDataException("A shared mount appearance must be a setup referencing a different base setup.");
        TypeId(JsonFiles.Id(t.OwnerSetupId),2);TypeId(t.RiderSetupId,2);TypeId(t.MountSetupId,2);Positive(t.CollisionScale,"collision scale");Vector(t.BoundsCenter,"visual bounds");Positive(t.BoundsRadius,"visual bounds radius");
        if(record.Kind==nameof(Setup))
        {
            if(UsesRiderCollision(t.MountSetupId)&&!t.UseRiderCollision)throw new InvalidDataException("Decorative carpet/disc mounts require their explicit grounded rider collision proxy.");
            if(record.Id!=t.OwnerSetupId||record.Setup?.Parts.Count!=t.PartCount||record.Setup.DefaultScales.Count!=t.PartCount||record.Rig==null)throw new InvalidDataException("Generated setup metadata must provide its complete rig and part scales.");
            if(JsonFiles.Id(record.Rig.DefaultScriptTable)!=0)throw new InvalidDataException("Generated mount setups do not inherit arbitrary source script tables.");
        }
        else if(record.Kind==nameof(Animation))
        {
            if(record.Animation?.PartCount!=t.PartCount||record.Animation.FrameDocument==null&&record.Animation.Frames.Any(f=>f.SourceFrame!=-1||f.Root!=null)||record.Animation.FrameDocument!=null&&(record.Animation.FrameCount<1||record.Animation.Frames.Count!=0))throw new InvalidDataException("Generated clips require a complete matching in-place topology without source hooks.");
        }
        else if(record.Kind!=nameof(MotionTable)||record.MotionTable==null)throw new InvalidDataException("Generated topology supports setup, animation and motion-table records only.");
    }

    internal static void ApplyBeforeEdits(DBObj obj,AssetRecord record,Engine reader)
    {
        if(record.MountHiddenMesh&&obj is GfxObj empty)
        {
            SafeHiddenMesh.Apply(empty);
        }
        if(record.MountSolidColor is { } argb&&obj is Surface color)
        {
            color.Type=SurfaceType.Base1Solid;color.OrigTextureId=0;color.OrigPaletteId=0;color.ColorValue=new ColorARGB {Alpha=255,Red=(byte)(argb>>16),Green=(byte)(argb>>8),Blue=(byte)argb};color.Translucency=1-(argb>>24)/255f;color.Diffuse=1;color.Luminosity=0;
        }
        if(record.GeneratedTopology is not { } t)return;
        if(obj is Setup setup)
        {
            setup.Parts=record.Setup!.Parts.Select(p=>(QualifiedDataId<GfxObj>)JsonFiles.Id(p)).ToList();setup.NumParts=(uint)t.PartCount;
            setup.ParentIndex=[];setup.DefaultScale=[];setup.PlacementFrames=[];setup.HoldingLocations=[];setup.ConnectionPoints=[];setup.Lights=[];
            setup.Flags&=~(SetupFlags.HasParent|SetupFlags.HasDefaultScale|SetupFlags.HasPhysicsBSP);
            foreach(var c in setup.CylSpheres){c.Origin*=t.CollisionScale;c.Radius*=t.CollisionScale;c.Height*=t.CollisionScale;}
            foreach(var s in setup.Spheres){s.Origin*=t.CollisionScale;s.Radius*=t.CollisionScale;}
            if(t.UseRiderCollision)
            {
                var rider=reader.Read(t.RiderSetupId) as Setup??throw new InvalidDataException("The grounded collision proxy's source rider setup is missing.");
                float scale=t.NativeRiderScale;
                setup.CylSpheres=rider.CylSpheres.Select(c=>new CylSphere {Origin=c.Origin*scale,Radius=c.Radius*scale,Height=c.Height*scale}).ToList();
                setup.Spheres=rider.Spheres.Select(s=>new Sphere {Origin=s.Origin*scale,Radius=s.Radius*scale}).ToList();
                setup.StepUpHeight=rider.StepUpHeight*scale;setup.StepDownHeight=rider.StepDownHeight*scale;
                setup.Flags|=SetupFlags.AllowFreeHeading;
            }
            setup.SortingSphere=new Sphere {Origin=V(t.BoundsCenter),Radius=t.BoundsRadius};setup.SelectionSphere=new Sphere {Origin=V(t.BoundsCenter),Radius=t.BoundsRadius};
            setup.DefaultAnimation=0;setup.DefaultMotionTable=0;setup.DefaultScript=0;setup.DefaultScriptTable=0;setup.DefaultSoundTable=0;
        }
        if(obj is Animation animation){animation.NumParts=(uint)t.PartCount;animation.Flags=0;animation.PartFrames=[];animation.PosFrames=[];}
    }

    internal static void ValidateProject(AssetProject project,IReadOnlyDictionary<uint,DBObj> objects,Engine reader)
    {
        var bodies=MountRiderBodies.Read(reader).ToDictionary(b=>b.SetupId);
        foreach(var group in project.Records.Where(r=>r.GeneratedTopology!=null).GroupBy(r=>r.GeneratedTopology!.Group))
        {
            var first=group.First().GeneratedTopology!;uint owner=JsonFiles.Id(first.OwnerSetupId);
            int prefix=RiderPartCount(first);
            if(!bodies.TryGetValue(first.RiderSetupId,out var body)||body.PartCount!=prefix||Math.Abs(first.NativeRiderScale-body.NativeScale)>.0001f||first.RiderKey.Length>0&&first.RiderKey!=body.Key)throw new InvalidDataException("A generated rider must match its reviewed native body, part count and CharGen scale.");
            if(group.Any(r=>r.GeneratedTopology!.OwnerSetupId!=first.OwnerSetupId||r.GeneratedTopology.PartCount!=first.PartCount||r.GeneratedTopology.ProfileKey!=first.ProfileKey||r.GeneratedTopology.RiderSetupId!=first.RiderSetupId||RiderPartCount(r.GeneratedTopology)!=prefix||r.GeneratedTopology.NativeRiderScale!=first.NativeRiderScale||r.GeneratedTopology.RiderKey!=first.RiderKey||r.GeneratedTopology.CommandKey!=first.CommandKey))throw new InvalidDataException("A generated topology group has inconsistent ownership or native rider identity.");
            var setups=group.Where(r=>r.Kind==nameof(Setup)).ToArray();var tables=group.Where(r=>r.Kind==nameof(MotionTable)).ToArray();var clips=group.Where(r=>r.Kind==nameof(Animation)).ToArray();
            // Blank RiderKey identifies the historical0.11 human projects, whose
            // original sampled visual scale remains readable. New body-aware
            // imports must retain each native slot's own source proportion.
            if(first.RiderKey.Length>0)
            {
                var native=(Setup)reader.Read(first.RiderSetupId);
                foreach(var root in setups)
                {
                    var actual=(Setup)objects[JsonFiles.Id(root.Id)];
                    if(actual.DefaultScale.Count<prefix)throw new InvalidDataException("A native-body mount is missing its explicit rider scales.");
                    for(int part=0;part<prefix;part++)
                    {
                        var sourceScale=native.DefaultScale.Count>part?native.DefaultScale[part]:Vector3.One;
                        if(Vector3.Distance(actual.DefaultScale[part],sourceScale*first.NativeRiderScale)>.00035f)throw new InvalidDataException("A body-aware mount must preserve exact native per-part CharGen sizing.");
                    }
                }
            }
            if(first.SharedFromSetupId!=null)
            {
                if(group.Count()!=1||setups.Length!=1||tables.Length!=0||clips.Length!=0)throw new InvalidDataException("A shared mount appearance owns one setup and reuses its base motion table and clips.");
                RiderStartupEffects.ValidateSetup(setups[0],project,objects,reader);
                ValidateSharedAppearance(setups[0],project,objects);
                continue;
            }
            if(group.Any(r=>r.GeneratedTopology!.SharedFromSetupId!=null))throw new InvalidDataException("Only a separate appearance setup may share a generated base rig.");
            if(setups.Length!=1||tables.Length!=1||clips.Length!=3||JsonFiles.Id(setups[0].Id)!=owner||!objects.TryGetValue(owner,out var value)||value is not Setup setup)throw new InvalidDataException("A mount topology group requires one setup, one motion table and three complete clips.");
            var table=(MotionTable)objects[JsonFiles.Id(tables[0].Id)];var clipIds=clips.Select(r=>JsonFiles.Id(r.Id)).ToHashSet();
            if(setup.Parts.Count!=first.PartCount||setup.DefaultScale.Count!=first.PartCount||setup.DefaultMotionTable.DataId!=table.Id||!clipIds.Contains(setup.DefaultAnimation)||setup.DefaultScriptTable.DataId!=0)throw new InvalidDataException("Generated setup bindings or part counts are incomplete.");
            if(setup.CylSpheres.Count+setup.Spheres.Count==0||setup.CylSpheres.Any(c=>!Finite(c.Origin)||!float.IsFinite(c.Radius)||c.Radius<=0||!float.IsFinite(c.Height)||c.Height<0)||setup.Spheres.Any(s=>!Finite(s.Origin)||!float.IsFinite(s.Radius)||s.Radius<=0))throw new InvalidDataException("Generated riding actors require finite nonempty collision primitives that can contact the ground.");
            RiderStartupEffects.ValidateSetup(setups[0],project,objects,reader);
            if(table.DefaultStyle!=(MotionCommand)NonCombat||table.StyleDefaults.Count!=1||!table.StyleDefaults.TryGetValue((MotionCommand)NonCombat,out var ready)||(uint)ready!=Ready||table.Cycles.Count!=4||table.Modifiers.Count!=4||table.Links.Count!=0)throw new InvalidDataException("Mount motion tables require noncombat idle/walk/run/backward cycles and four standard turn/strafe modifiers.");
            var referenced=new HashSet<uint>();
            foreach(uint command in Commands)
            {
                if(!table.Cycles.TryGetValue(CycleKey(command),out var cycle)||cycle.Anims.Count!=1||!clipIds.Contains(cycle.Anims[0].AnimId))throw new InvalidDataException("A mount motion cycle must reference its own generated clip.");
                if(command==Ready&&cycle.Anims[0].AnimId.DataId!=setup.DefaultAnimation.DataId)throw new InvalidDataException("The mount default animation must be its idle cycle.");
                referenced.Add(cycle.Anims[0].AnimId);
            }
            if(!referenced.SetEquals(clipIds))throw new InvalidDataException("Each mount cycle needs a separate generated clip.");
            if(!table.Cycles.TryGetValue(CycleKey(Backward),out var backwards)||backwards.Anims.Count!=1||backwards.Anims[0].AnimId.DataId!=table.Cycles[CycleKey(Walk)].Anims[0].AnimId.DataId||backwards.Anims[0].Framerate>=0||backwards.Anims[0].LowFrame!=0||backwards.Anims[0].HighFrame!=-1||!backwards.Flags.HasFlag(MotionDataFlags.HasVelocity)||backwards.Velocity!= -table.Cycles[CycleKey(Walk)].Velocity)throw new InvalidDataException("Mount backward motion must reverse its own walk clip and velocity.");
            for(int key=13;key<=16;key++)
            {
                if(!table.Modifiers.TryGetValue(key,out var modifier)||modifier.Anims.Count!=0)throw new InvalidDataException("Mount steering modifiers use standard low-word keys without extra animation segments.");
                bool valid=key<15?modifier.Flags==MotionDataFlags.HasOmega&&modifier.Velocity==Vector3.Zero&&modifier.Omega.X==0&&modifier.Omega.Y==0&&(key==13?modifier.Omega.Z<0:modifier.Omega.Z>0):modifier.Flags==MotionDataFlags.HasVelocity&&modifier.Omega==Vector3.Zero&&modifier.Velocity.Y==0&&modifier.Velocity.Z==0&&(key==15?modifier.Velocity.X>0:modifier.Velocity.X<0);
                if(!valid)throw new InvalidDataException("Mount steering modifier velocity/omega signs do not match native AC conventions.");
            }
            foreach(uint id in clipIds)
            {
                if(objects[id] is not Animation clip||clip.NumParts!=first.PartCount||clip.PartFrames.Any(f=>f.Hooks.Count!=0)||clip.PosFrames.Count!=0)throw new InvalidDataException("Generated mount clips have mismatched parts, hooks or root motion.");
            }
        }
    }

    internal static void WriteBindings(string folder,AssetProject project,IReadOnlyDictionary<uint,uint> map)
    {
        var roots=project.Records.Where(r=>r.GeneratedTopology!=null&&r.Kind==nameof(Setup)).ToArray();if(roots.Length==0)return;
        var rootsById=roots.ToDictionary(r=>JsonFiles.Id(r.Id));
        var clipsByGroup=project.Records.Where(r=>r.GeneratedTopology!=null&&r.Kind==nameof(Animation)).GroupBy(r=>r.GeneratedTopology!.Group).ToDictionary(g=>g.Key,g=>g.Select(r=>JsonFiles.Hex(map[JsonFiles.Id(r.Id)])).ToArray());
        var bindings=roots.Select(r=>
        {
            var t=r.GeneratedTopology!;
            string group=t.SharedFromSetupId is { } shared?rootsById[JsonFiles.Id(shared)].GeneratedTopology!.Group:t.Group;
            return new {Profile=t.ProfileKey,t.BaseProfileKey,t.VariantName,SharedFromSetupId=t.SharedFromSetupId is { } sharedId?JsonFiles.Hex(map[JsonFiles.Id(sharedId)]):null,SetupId=JsonFiles.Hex(map[JsonFiles.Id(r.Id)]),MotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.Rig!.DefaultMotionTable)]),RiderSetupId=JsonFiles.Hex(t.RiderSetupId),MountSetupId=JsonFiles.Hex(t.MountSetupId),t.PartCount,Clips=clipsByGroup.GetValueOrDefault(group)??[],PoseSourceHashes=t.PoseSourceHashes};
        }).ToArray();
        var profiles=roots.Select(r=>
        {
            var t=r.GeneratedTopology!;
            var value=new {Key=t.ProfileKey,CommandKey=string.IsNullOrWhiteSpace(t.CommandKey)?MountCommandKey(t.ProfileKey,t.RiderSetupId):t.CommandKey,Name=string.IsNullOrWhiteSpace(t.ProfileName)?t.ProfileKey:t.ProfileName,
                t.RiderKey,t.RiderName,t.NativeRiderScale,SetupId=JsonFiles.Hex(map[JsonFiles.Id(r.Id)]),MotionTableId=JsonFiles.Hex(map[JsonFiles.Id(r.Rig!.DefaultMotionTable)]),RiderSetupId=JsonFiles.Hex(t.RiderSetupId),RiderPartCount=RiderPartCount(t),t.PartCount};
            var node=System.Text.Json.JsonSerializer.SerializeToNode(value,JsonFiles.Options)!.AsObject();
            if(t.FlightMotionTableId is { } flight)node[nameof(t.FlightMotionTableId)]=JsonFiles.Hex(map[JsonFiles.Id(flight)]);
            return node;
        }).ToArray();
        JsonFiles.Write(Path.Combine(folder,"mounts.json"),new {Version=1,Enabled=true,Profiles=profiles});
        JsonFiles.Write(Path.Combine(folder,"mount-bindings.json"),new {Version=1,Bindings=bindings,Note="mounts.json is the ready profile registry for the matching ACE mount patch. Install matching client/server DATs, configure the patch, then verify @mount and @dismount in game. No SQL is executed; the SQL file is an optional custom-actor reference, not player mount setup."});
        string sql="-- Mount asset references only. Review for a custom ACE actor; no SQL is executed.\n-- DID 1 = Setup, DID 2 = MotionTable, DID 7 = ClothingBase.\n";
        foreach(var b in bindings)sql+=$"-- Profile: {b.Profile}\n-- Setup {b.SetupId}; MotionTable {b.MotionTableId}; {b.PartCount} parts\nUPDATE `weenie_properties_d_i_d` SET `value` = {JsonFiles.Id(b.SetupId)} WHERE `object_Id` = YOUR_CUSTOM_WCID AND `type` = 1;\nUPDATE `weenie_properties_d_i_d` SET `value` = {JsonFiles.Id(b.MotionTableId)} WHERE `object_Id` = YOUR_CUSTOM_WCID AND `type` = 2;\n-- INSERT missing DID rows instead of UPDATE. This does not implement a rideable player mount.\n";
        File.WriteAllText(Path.Combine(folder,"mount-bindings.sql.txt"),sql);
        MountFlightAssets.WriteBindings(folder,project,map);
    }

    internal static string MountCommandKey(string key,uint riderSetupId)
        => riderSetupId==0x0200004E&&key.Length>7&&key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?key[..^7]:key;

    public static int RiderPartCount(GeneratedTopologyEdit t)=>t.RiderPartCount>0?t.RiderPartCount:t.RiderSetupId is 0x02000001 or 0x0200004E?34:throw new InvalidDataException("A nonhuman generated rider requires an explicit source part count.");

    private static (Vector3 Min,Vector3 Max) VisualBounds(MountBakeProfile p,List<GfxObj?> geometry)
    {
        var boxes=geometry.Select(g=>g==null||g.VertexArray.Vertices.Count==0?null:g.VertexArray.Vertices.Values.Select(v=>v.Origin).ToArray()).Select(v=>v==null?null:new[] {v.Aggregate(new Vector3(float.PositiveInfinity),Vector3.Min),v.Aggregate(new Vector3(float.NegativeInfinity),Vector3.Max)}).ToArray();
        var min=new Vector3(float.PositiveInfinity);var max=new Vector3(float.NegativeInfinity);
        foreach(var frame in p.Clips.SelectMany(c=>c.Frames))
        for(int i=0;i<boxes.Length;i++)
        {
            if(boxes[i] is not { } box)continue;var t=frame[i];var q=Quaternion.Normalize(new(t.Rotation[0],t.Rotation[1],t.Rotation[2],t.Rotation[3]));
            for(int corner=0;corner<8;corner++)
            {
                var point=new Vector3((corner&1)==0?box[0].X:box[1].X,(corner&2)==0?box[0].Y:box[1].Y,(corner&4)==0?box[0].Z:box[1].Z);
                point=Vector3.Transform(point*V(p.Parts[i].Scale),q)+V(t.Position);min=Vector3.Min(min,point);max=Vector3.Max(max,point);
            }
        }
        if(!float.IsFinite(min.X))throw new InvalidDataException("The mount has no visible geometry.");return(min,max);
    }
    private static GfxObj Copy(GfxObj mesh){var copy=new GfxObj();copy.Unpack(new DatBinReader(Engine.Pack(mesh)));copy.Id=mesh.Id;return copy;}
    internal static bool UsesRiderCollision(uint mountSetupId)=>mountSetupId is 0x0200176B or 0x02001573;
    private static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    private static float RiderScale(MountBakeProfile profile,Setup rider)
    {
        float? result=null;
        for(int i=0;i<profile.RiderPartCount;i++)
        {
            var original=rider.DefaultScale.Count>i?rider.DefaultScale[i]:Vector3.One;var actual=V(profile.Parts[i].Scale);var scale=actual/original;
            if(Vector3.Distance(actual,original*profile.NativeRiderScale)>.00035f)throw new InvalidDataException("A new native-body bake must retain every source setup part scale multiplied by its exact CharGen percentage; game-normalized historical bakes require Studio0.11.");
            if(!float.IsFinite(scale.X)||!float.IsFinite(scale.Y)||!float.IsFinite(scale.Z)||scale.X<=0||Math.Abs(scale.X-scale.Y)>0.002f||Math.Abs(scale.X-scale.Z)>0.002f||result.HasValue&&Math.Abs(result.Value-scale.X)>0.002f)throw new InvalidDataException("Rider parts must retain one uniform scale relative to their source setup, so holding locations can be scaled safely.");
            result=scale.X;
        }
        return result??1;
    }
    private static TransformEdit CloneTransform(TransformEdit t)=>new() {Position=t.Position.ToArray(),Rotation=t.Rotation.ToArray()};
    private static int CycleKey(uint command)=>unchecked((int)((NonCombat<<16)|(command&0x00FFFFFF)));
    private static bool HashString(string? s)=>s?.Length==64&&s.All(Uri.IsHexDigit);
    private static bool Within(string p,string root)=>p.Equals(root,StringComparison.OrdinalIgnoreCase)||p.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static void TypeId(uint id,uint type){if(id>>24!=type)throw new InvalidDataException($"Expected an AC type {type:X2} record ID.");}
    private static void Positive(float value,string label){if(!float.IsFinite(value)||value<=0||value>1000)throw new InvalidDataException($"Invalid {label}; use a finite positive value at most 1000.");}
    private static Vector3 V(float[] values)=>new(values[0],values[1],values[2]);
    private static void Vector(float[]? values,string label,bool positive=false)
    {
        if(values==null||values.Length!=3||values.Any(v=>!float.IsFinite(v)||Math.Abs(v)>10000||positive&&v<=0))throw new InvalidDataException($"Invalid {label}; expected three finite {(positive?"positive ":"")}XYZ values.");
    }
    private static void ValidateTransform(TransformEdit? t)
    {
        if(t==null)throw new InvalidDataException("Missing baked transform.");Vector(t.Position,"baked position");
        if(t.Rotation==null||t.Rotation.Length!=4||t.Rotation.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("Baked rotations must be finite XYZW quaternions.");
        var q=new Quaternion(t.Rotation[0],t.Rotation[1],t.Rotation[2],t.Rotation[3]);
        if(Math.Abs(q.LengthSquared()-1)>0.02f)throw new InvalidDataException("Baked rotations must be normalized unit quaternions.");
    }
}
