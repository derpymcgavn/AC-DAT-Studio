using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public static class MountAssetTests
{
    public static IReadOnlyList<string> Run(string source,string bakePath,string newFolder,bool build=true)
    {
        if(Directory.Exists(newFolder)||File.Exists(newFolder))throw new IOException("Choose a new mount test folder.");
        Directory.CreateDirectory(newFolder);var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidDataException("Mount test failed: "+label);checks.Add(label);}
        void Reject(Action action,string label)
        {
            bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or IOException or JsonException){rejected=true;}
            Check(rejected,label);
        }
        var sourceHashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        var bake=MountAssets.Load(bakePath);Check(bake.Profiles.Count>0,"Portable bake validates its source fingerprint and every sampled profile");
        string projectFolder=Path.Combine(newFolder,"project");var project=MountAssets.Import(source,bakePath,"all",projectFolder);
        Check(project.GuidedUndoFile==null,"Mandatory color-isolation initialization is not exposed as a reversible guided user change");
        using var engine=new Engine(source);var objects=engine.PreviewObjects(projectFolder);
        Check(project.RootIds.Count==bake.Profiles.Count&&project.RootId==project.RootIds[0],"All profiles share one editable project with ordered unique roots");
        Check(project.Records.Select(r=>r.Id).Distinct().Count()==project.Records.Count,"All-profile staging allocator produces unique record IDs");
        for(int i=0;i<bake.Profiles.Count;i++)
        {
            var p=bake.Profiles[i];uint id=JsonFiles.Id(project.RootIds[i]);var setup=(Setup)objects[id];var template=(Setup)engine.Read(p.MountSetupId);var rider=(Setup)engine.Read(p.RiderSetupId);
            Check(setup.Parts.Count==p.Parts.Count&&setup.DefaultScale.Count==p.Parts.Count&&setup.Parts.Count<=256,$"{p.Key}: complete combined topology and constant scales");
            var table=(MotionTable)objects[setup.DefaultMotionTable];Check(table.Cycles.Count==4&&table.Links.Count==0&&table.Modifiers.Count==4,$"{p.Key}: native noncombat idle, walk, run, backward and turn/strafe motion coverage");
            var forward=table.Cycles.Single(c=>((uint)c.Key&0xffff)==5).Value;var backward=table.Cycles.Single(c=>((uint)c.Key&0xffff)==6).Value;
            Check(backward.Anims[0].AnimId.DataId==forward.Anims[0].AnimId.DataId&&backward.Anims[0].Framerate==-forward.Anims[0].Framerate&&backward.Velocity==-forward.Velocity,$"{p.Key}: backward motion reverses the owned walk clip and velocity");
            Check(table.Modifiers[13].Omega.Z<0&&table.Modifiers[14].Omega.Z>0&&table.Modifiers[15].Velocity.X>0&&table.Modifiers[16].Velocity.X<0&&table.Modifiers.Values.All(m=>m.Anims.Count==0),$"{p.Key}: native right/left turn and strafe signs use physics-only modifiers");
            var record=project.Records.Single(r=>JsonFiles.Id(r.Id)==id);var clips=project.Records.Where(r=>r.GeneratedTopology?.Group==record.GeneratedTopology!.Group&&r.Animation!=null).ToArray();
            foreach(var clipRecord in clips)
            {
                var clip=(Animation)objects[JsonFiles.Id(clipRecord.Id)];
                var expectedEdit=AnimationFrameDocuments.Read(projectFolder,clipRecord.Animation!,true);
                Check(clip.NumParts==p.Parts.Count&&clip.PartFrames.Count==expectedEdit.Frames.Count&&clip.PosFrames.Count==0&&clip.PartFrames.All(f=>f.Hooks.Count==0),$"{p.Key}: clip {clip.Id:X8} retains sampled frame lengths without inherited hooks or root movement");
                var expected=expectedEdit.Frames[expectedEdit.Frames.Count/2];var actual=clip.PartFrames[clip.PartFrames.Count/2];
                Check(actual.Frames.Select((f,index)=>Vector3.Distance(f.Origin,V(expected.Parts[index].Position))<0.00001f).All(v=>v),$"{p.Key}: clip {clip.Id:X8} imports its sampled setup-space transforms");
            }
            Check((rider.DefaultScript.DataId==0?setup.DefaultScript.DataId==0:RiderStartupEffects.IsRiderStartupOnly(record,project))&&setup.DefaultScriptTable.DataId==0&&setup.Lights.Count==0&&setup.PlacementFrames.Values.All(f=>f.Frames.Count==p.Parts.Count&&f.Hooks.Count==0),$"{p.Key}: matching placements preserve only validated native rider startup effects and clear template lights/hooks");
            bool proxy=MountAssets.UsesRiderCollision(p.MountSetupId);var collision=proxy?rider:template;float collisionScale=proxy?p.NativeRiderScale:p.MountScale;
            Check(setup.CylSpheres.Count==collision.CylSpheres.Count&&setup.Spheres.Count==collision.Spheres.Count&&setup.CylSpheres.Select((c,n)=>Near(c.Origin,collision.CylSpheres[n].Origin*collisionScale)&&Near(c.Radius,collision.CylSpheres[n].Radius*collisionScale)&&Near(c.Height,collision.CylSpheres[n].Height*collisionScale)).All(x=>x)&&setup.Spheres.Select((s,n)=>Near(s.Origin,collision.Spheres[n].Origin*collisionScale)&&Near(s.Radius,collision.Spheres[n].Radius*collisionScale)).All(x=>x),$"{p.Key}: collision matches its explicit {(proxy?"grounded rider proxy":"scaled native mount")} policy");
            Check(setup.CylSpheres.Count+setup.Spheres.Count>0&&(!proxy||Near(setup.StepUpHeight,rider.StepUpHeight*collisionScale)&&Near(setup.StepDownHeight,rider.StepDownHeight*collisionScale)&&setup.Flags.HasFlag(DatReaderWriter.Enums.SetupFlags.AllowFreeHeading)),$"{p.Key}: actor collision is nonempty and decorative platforms have body-scaled grounded step/heading support");
            float scale=p.Parts[0].Scale[0]/(rider.DefaultScale.Count>0?rider.DefaultScale[0].X:1);
            Check(setup.HoldingLocations.Count==rider.HoldingLocations.Count&&setup.HoldingLocations.All(h=>rider.HoldingLocations.TryGetValue(h.Key,out var old)&&h.Value.PartId==old.PartId&&Near(h.Value.Frame.Origin,old.Frame.Origin*scale)&&h.Value.Frame.Orientation==old.Frame.Orientation),$"{p.Key}: rider holding indices and rotations are retained with scaled local offsets");
            Check(setup.SortingSphere.Radius>0&&setup.SelectionSphere.Radius==setup.SortingSphere.Radius,$"{p.Key}: generated selection and sorting spheres are finite and nonzero");
        }
        Check(project.Records.Where(r=>r.GeneratedTopology!=null||r.MountHiddenMesh||r.MountSolidColor!=null).All(r=>r.SourceId!=null&&r.SourceId!=r.Id&&!engine.Dats.Portal.Tree.HasFile(JsonFiles.Id(r.Id))&&Engine.Hash(Engine.SafePath(projectFolder,r.Binary))==r.BinaryHash&&Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(SourceBytes(engine,JsonFiles.Id(r.SourceId!))))==r.BinaryHash),"Generated records preserve genuine source bytes and SHA identity on unused private IDs");
        Check(GuidedAssets.GetSetupParts(source,projectFolder,JsonFiles.Id(project.RootId)).Count==bake.Profiles[0].Parts.Count,"Existing guided tools read the complete generated setup topology");
        uint root=JsonFiles.Id(project.RootId),emitter=engine.List("particle").First(),nativeStartup=((Setup)objects[JsonFiles.Id(project.RootId)]).DefaultScript.DataId;
        ParticleAttachments.Attach(source,projectFolder,root,new() {EmitterId=emitter,PartIndex=bake.Profiles[0].RiderPartCount,Position=[0,0,0.1f]});
        var attachments=ParticleAttachments.GetAttachments(source,projectFolder,root);var withFx=engine.PreviewObjects(projectFolder);
        Check(attachments.Count==1&&((Setup)withFx[root]).DefaultScript.DataId!=0&&((Setup)withFx[root]).Parts.Count==bake.Profiles[0].Parts.Count,"A guided particle attachment previews on the generated mount rig");
        ParticleAttachments.Remove(source,projectFolder,root,attachments[0].Id);
        Check(((Setup)engine.PreviewObjects(projectFolder)[root]).DefaultScript.DataId==nativeStartup,"Removing its last guided effect restores the mount's original native startup binding");
        project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));string manifest=Path.Combine(projectFolder,"project.json");string saved=File.ReadAllText(manifest);
        void BadProject(Action<AssetProject> change,string label)
        {
            var altered=JsonSerializer.Deserialize<AssetProject>(saved,JsonFiles.Options)!;change(altered);JsonFiles.Write(manifest,altered);
            try{Reject(()=>engine.PreviewObjects(projectFolder),label);}finally{File.WriteAllText(manifest,saved);}
        }
        BadProject(p=>p.Records.First(r=>r.Animation!=null).GeneratedTopology=null,"Removing generated animation metadata does not bypass ordinary part-count locks");
        BadProject(p=>p.Records.First(r=>r.Setup!=null&&r.GeneratedTopology!=null).GeneratedTopology=null,"Removing generated setup metadata does not bypass ordinary topology locks");
        BadProject(p=>p.Records.Remove(p.Records.First(r=>r.Animation!=null)),"Incomplete generated groups are rejected before DAT publication");
        BadProject(p=>p.Records.First(r=>r.MotionTable!=null).MotionTable!.Modifiers.RemoveAt(0),"Mount projects without complete native steering modifiers are rejected");
        BadProject(p=>p.Records.First(r=>r.GeneratedTopology!=null&&r.Setup!=null).Id=p.Records.First(r=>r.GeneratedTopology!=null&&r.Setup!=null).SourceId!,"Generated topology cannot target an existing retail record ID");
        BadProject(p=>p.Records.First(r=>r.GeneratedTopology!=null&&r.Setup!=null).Rig!.DefaultScript="0x33000001","Generated mounts cannot inherit arbitrary source startup scripts");
        var guarded=project.Records.First(r=>r.GeneratedTopology!=null);string binary=Engine.SafePath(projectFolder,guarded.Binary);byte[] intact=File.ReadAllBytes(binary);var changed=intact.ToArray();changed[^1]^=1;File.WriteAllBytes(binary,changed);
        try{Reject(()=>engine.PreviewObjects(projectFolder),"Changing preserved template bytes is rejected before applying generated metadata");}finally{File.WriteAllBytes(binary,intact);}
        string invalid=Path.Combine(newFolder,"invalid");Directory.CreateDirectory(invalid);
        var one=new MountBakeDocument {SourcePortalHash=bake.SourcePortalHash,Profiles=[new MountProfileSequence(bakePath,"all").First()]};
        foreach(var obj in one.Profiles[0].Parts.Select(p=>p.ObjFile).Where(f=>f!=null).Distinct())
        {
            string target=Engine.SafePath(invalid,obj!);Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(Engine.SafePath(Path.GetDirectoryName(Path.GetFullPath(bakePath))!,obj!),target);
        }
        string serialized=JsonSerializer.Serialize(one,JsonFiles.Options);
        void BadBake(string name,Action<MountBakeDocument> change,bool import=false)
        {
            var value=JsonSerializer.Deserialize<MountBakeDocument>(serialized,JsonFiles.Options)!;change(value);string path=Path.Combine(invalid,name+".json");JsonFiles.Write(path,value);
            if(import)Reject(()=>MountAssets.Import(source,path,value.Profiles[0].Key,Path.Combine(invalid,name+"-project")),name+" input is rejected without publishing a project");
            else Reject(()=>MountAssets.Load(path),name+" input is rejected");
        }
        BadBake("wrong-source-hash",d=>d.SourcePortalHash=new string('0',64),true);
        BadBake("frame-part-count",d=>d.Profiles[0].Clips[0].Frames[0].RemoveAt(0));
        BadBake("invalid-quaternion",d=>d.Profiles[0].Clips[0].Frames[0][0].Rotation=[0,0,0,0]);
        BadBake("duplicate-motion-command",d=>d.Profiles[0].Clips[1].Command=d.Profiles[0].Clips[0].Command);
        BadBake("duplicate-profile-key",d=>d.Profiles.Add(d.Profiles[0]));
        BadBake("too-many-parts",d=>{while(d.Profiles[0].Parts.Count<=256)d.Profiles[0].Parts.Add(new());});
        BadBake("incompatible-rider-count",d=>d.Profiles[0].RiderPartCount--,true);
        BadBake("nonuniform-rider-scale",d=>d.Profiles[0].Parts[0].Scale[0]*=1.1f,true);
        BadBake("uniformly-wrong-native-rider-scale",d=>{for(int part=0;part<d.Profiles[0].RiderPartCount;part++)d.Profiles[0].Parts[part].Scale=d.Profiles[0].Parts[part].Scale.Select(v=>v*1.3203f).ToArray();},true);
        BadBake("zero-part-scale",d=>d.Profiles[0].Parts[0].Scale[0]=0);
        uint missingMesh=0x0100FFFF;while(engine.Dats.Portal.Tree.HasFile(missingMesh))missingMesh--;
        BadBake("missing-source-mesh",d=>{d.Profiles[0].Parts[0].MeshId=missingMesh;d.Profiles[0].Parts[0].ObjFile=null;d.Profiles[0].Parts[0].Color=null;},true);
        BadBake("escaping-OBJ-path",d=>{d.Profiles[0].Parts[0].MeshId=0;d.Profiles[0].Parts[0].ObjFile="../escape.obj";});
        var scaledTrack=JsonNode.Parse(serialized)!;scaledTrack["Profiles"]![0]!["Clips"]![0]!["Frames"]![0]![0]!["Scale"]=JsonSerializer.SerializeToNode(new[] {1f,2f,1f});
        string scaleTrackPath=Path.Combine(invalid,"unsupported-scale-track.json");File.WriteAllText(scaleTrackPath,scaledTrack.ToJsonString());
        Reject(()=>MountAssets.Load(scaleTrackPath),"Unsupported per-frame scale tracks are rejected rather than discarded");
        var invalidNumber=serialized.Replace("\"Fps\": 30","\"Fps\": NaN");
        if(invalidNumber!=serialized){string path=Path.Combine(invalid,"nonfinite.json");File.WriteAllText(path,invalidNumber);Reject(()=>MountAssets.Load(path),"Nonfinite numeric JSON is rejected");}
        string snippetFolder=Path.Combine(newFolder,"snippet");Directory.CreateDirectory(snippetFolder);
        Engine.WriteAceSnippet(snippetFolder,new ClothingTable {Id=0x1000FFFF},[]);
        Check(File.ReadAllText(Path.Combine(snippetFolder,"ace-reference.sql.txt")).Contains("`type` = 7;"),"Clothing binding snippet uses the actual ACE ClothingBase DID 7");
        var remappedIds=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id),r=>JsonFiles.Id(r.Id)^0x00100000u);
        MountAssets.WriteBindings(snippetFolder,project,remappedIds);
        VerifyMountConfiguration(snippetFolder,remappedIds,"Binding export");
        Check(MountAssets.MountCommandKey("gromnie-female",0x02000001)=="gromnie-female"&&MountAssets.MountCommandKey("gromnie",0x0200004E)=="gromnie"&&MountAssets.MountCommandKey("gromnie-FEMALE",0x0200004E)=="gromnie","Only verified female-body profile suffixes produce shared mount command aliases");
        if(build)
        {
            string built=Path.Combine(newFolder,"dats");var map=engine.Build(projectFolder,built);using var readback=new Engine(built);
            foreach(var id in project.RootIds)
            {
                var setup=(Setup)readback.Read(JsonFiles.Id(map[id]));var table=(MotionTable)readback.Read(setup.DefaultMotionTable);
                Check(setup.Parts.Count==project.Records.Single(r=>r.Id==id).GeneratedTopology!.PartCount&&table.Cycles.Values.SelectMany(c=>c.Anims).All(a=>((Animation)readback.Read(a.AnimId)).NumParts==setup.Parts.Count),$"Built mount {map[id]} reads back with remapped matching motion table and clips");
            }
            using var bindings=JsonDocument.Parse(File.ReadAllText(Path.Combine(built,"mount-bindings.json")));
            Check(bindings.RootElement.GetProperty("Bindings").GetArrayLength()==bake.Profiles.Count&&File.ReadAllText(Path.Combine(built,"mount-bindings.sql.txt")).Contains("`type` = 2;"),"Build publishes setup and motion-table binding manifests for every mount");
            VerifyMountConfiguration(built,map.ToDictionary(p=>JsonFiles.Id(p.Key),p=>JsonFiles.Id(p.Value)),"Built DAT pack");
        }
        Check(Engine.DatNames.All(n=>Engine.Hash(Path.Combine(source,n))==sourceHashes[n]),"All original DAT file hashes remain unchanged");
        JsonFiles.Write(Path.Combine(newFolder,"mount-test-results.json"),new {Passed=true,DatBuilds=build?1:0,Profiles=bake.Profiles.Count,Checks=checks});return checks;

        void VerifyMountConfiguration(string folder,IReadOnlyDictionary<uint,uint> ids,string context)
        {
            using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"mounts.json")));var document=config.RootElement;
            Check(document.GetProperty("Version").GetInt32()==1&&document.GetProperty("Enabled").GetBoolean()&&document.GetProperty("Profiles").GetArrayLength()==bake.Profiles.Count,$"{context}: ready ACE registry contains every imported profile");
            var registry=document.GetProperty("Profiles").EnumerateArray().ToDictionary(p=>p.GetProperty("Key").GetString()!,StringComparer.OrdinalIgnoreCase);
            Check(bake.Profiles.Select((p,index)=>
            {
                var root=project.Records.Single(r=>r.Id==project.RootIds[index]);var actual=registry[p.Key];
                return actual.GetProperty("SetupId").GetString()==JsonFiles.Hex(ids[JsonFiles.Id(root.Id)])&&
                    actual.GetProperty("MotionTableId").GetString()==JsonFiles.Hex(ids[JsonFiles.Id(root.Rig!.DefaultMotionTable)])&&
                    actual.GetProperty("RiderSetupId").GetString()==JsonFiles.Hex(p.RiderSetupId)&&
                    actual.GetProperty("RiderPartCount").GetInt32()==p.RiderPartCount&&actual.GetProperty("PartCount").GetInt32()==p.Parts.Count&&
                    actual.GetProperty("Name").GetString()==p.Name&&
                    actual.GetProperty("CommandKey").GetString()==(string.IsNullOrWhiteSpace(p.CommandKey)?MountAssets.MountCommandKey(p.Key,p.RiderSetupId):p.CommandKey)&&
                    Near(actual.GetProperty("NativeRiderScale").GetSingle(),p.NativeRiderScale);
            }).All(matches=>matches),$"{context}: registry setup/motion IDs follow the output map and body-specific aliases preserve names and topology");
        }
    }
    private static Vector3 V(float[] v)=>new(v[0],v[1],v[2]);
    private static bool Near(float a,float b)=>Math.Abs(a-b)<0.0001f;
    private static bool Near(Vector3 a,Vector3 b)=>Vector3.Distance(a,b)<0.0001f;
    private static byte[] SourceBytes(Engine e,uint id){if(e.Dats.Portal.TryGetFileBytes(id,out var bytes))return bytes;throw new InvalidDataException("Missing source test record.");}
}
