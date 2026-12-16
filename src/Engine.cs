using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using DatReaderWriter;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Lib.IO.DatBTree;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed class Engine : IDisposable
{
    public const string DefaultDats = @"C:\Turbine\Asheron's Call";
    public string Source { get; }
    public DatCollection Dats { get; }
    private readonly Action<string> log;
    public static readonly string[] DatNames = ["client_portal.dat","client_highres.dat","client_cell_1.dat","client_local_English.dat"];
    public Engine(string source, Action<string>? logger=null)
    {
        Source=Path.GetFullPath(source); log=logger??(_=>{});
        foreach(var file in DatNames)if(!File.Exists(Path.Combine(Source,file)))throw new FileNotFoundException($"Missing {file} in {Source}");
        Dats=new DatCollection(Source,DatAccessType.Read);
    }
    public void Dispose()=>Dats.Dispose();
    public static string Hash(string path)
    {
        using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));
    }
    public IEnumerable<uint> List(string kind)=>kind.ToLowerInvariant() switch
    {
        "setup"=>Dats.Portal.GetAllIdsOfType<Setup>(),
        "clothing"=>Dats.Portal.GetAllIdsOfType<ClothingTable>(),
        "mesh"=>Dats.Portal.GetAllIdsOfType<GfxObj>(),
        "texture"=>Dats.Portal.GetAllIdsOfType<RenderSurface>().Concat(Dats.HighRes.GetAllIdsOfType<RenderSurface>()).Distinct(),
        "material"=>Dats.Portal.GetAllIdsOfType<Surface>(),
        "palette"=>Dats.Portal.GetAllIdsOfType<Palette>(),
        "paletteset"=>Dats.Portal.GetAllIdsOfType<PalSet>(),
        "animation"=>Dats.Portal.GetAllIdsOfType<Animation>(),
        "motion"=>Dats.Portal.GetAllIdsOfType<MotionTable>(),
        "skill"=>new[]{RidingSkills.TableId},
        "particle"=>Dats.Portal.GetAllIdsOfType<ParticleEmitter>(),
        "fx-script"=>Dats.Portal.GetAllIdsOfType<PhysicsScript>(),
        "fx-table"=>Dats.Portal.GetAllIdsOfType<PhysicsScriptTable>(),
        "all" or "all-cell" or "all-local" or "all-highres"=>Database(CatalogDatabase(kind)).Tree.Select(e=>e.Id),
        _=>throw new ArgumentException("Unknown catalog.")
    };
    public static string CatalogDatabase(string kind)=>kind switch {"all-cell"=>"client_cell_1.dat","all-local"=>"client_local_English.dat","all-highres"=>"client_highres.dat",_=>"client_portal.dat"};
    public DatDatabase Database(string name)=>name switch {"client_portal.dat"=>Dats.Portal,"client_highres.dat"=>Dats.HighRes,"client_cell_1.dat"=>Dats.Cell,"client_local_English.dat"=>Dats.Local,_=>throw new InvalidDataException("Unknown DAT database.")};
    public string Inspect(string database,uint id)
    {
        var db=Database(database);
        try{return RecordCodec.Export(RecordCodec.Read(db,id));}
        catch(Exception ex)
        {
            if(!db.TryGetFileBytes(id,out var bytes))throw Missing(id);
            return $"{database}:{id:X8}\n{bytes.Length:N0} bytes\nTyped editing unavailable: {ex.GetBaseException().Message}\n\nHex (first 256 bytes):\n{Convert.ToHexString(bytes.Take(256).ToArray())}";
        }
    }
    public DBObj Read(uint id)=>ReadFrom(Dats,id);
    public static DBObj ReadFrom(DatCollection dats,uint id)=> (id>>24) switch
    {
        1=>dats.Get<GfxObj>(id)??throw Missing(id),
        2=>dats.Get<Setup>(id)??throw Missing(id),
        3=>dats.Get<Animation>(id)??throw Missing(id),
        4=>dats.Get<Palette>(id)??throw Missing(id),
        5=>dats.Get<SurfaceTexture>(id)??throw Missing(id),
        6 or 7=>dats.Get<RenderSurface>(id)??throw Missing(id),
        8=>dats.Get<Surface>(id)??throw Missing(id),
        9=>dats.Get<MotionTable>(id)??throw Missing(id),
        0x0F=>dats.Get<PalSet>(id)??throw Missing(id),
        0x10=>dats.Get<ClothingTable>(id)??throw Missing(id),
        0x32=>dats.Get<ParticleEmitter>(id)??throw Missing(id),
        0x33=>dats.Get<PhysicsScript>(id)??throw Missing(id),
        0x34=>dats.Get<PhysicsScriptTable>(id)??throw Missing(id),
        _=>RecordCodec.Read(dats.Portal,id)
    };
    private static Exception Missing(uint id)=>new InvalidDataException($"DAT record {id:X8} was not found.");

    public AssetProject Export(uint root,string folder)=>Export(new[]{root},folder);
    public AssetProject Export(IEnumerable<uint> selected,string folder,string database="client_portal.dat")
    {
        var roots=selected.Distinct().ToArray();if(roots.Length==0)throw new InvalidDataException("Select at least one record.");
        if((database!="client_portal.dat"&&database!="client_highres.dat")||roots.Any(id=>!CloneSupported(id)))return RecordWorkspace.Export(this,roots,folder,database,log);
        uint root=roots[0];
        folder=Path.GetFullPath(folder);
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())throw new IOException("Choose an empty export folder.");
        Directory.CreateDirectory(folder);Directory.CreateDirectory(Path.Combine(folder,"records"));
        var project=new AssetProject { RootId=JsonFiles.Hex(root),RootIds=roots.Select(JsonFiles.Hex).ToList() };
        log("Fingerprinting source portal and highres DATs…");
        foreach(var name in DatNames.Take(2))project.SourceHashes[name]=Hash(Path.Combine(Source,name));
        var pending=new Queue<uint>(roots);var visited=new HashSet<uint>();
        while(pending.TryDequeue(out uint id))
        {
            if(id==0||!visited.Add(id))continue;
            var obj=Read(id);
            var record=new AssetRecord { Id=JsonFiles.Hex(id),Kind=obj.GetType().Name,Binary=$"records/{id:X8}.bin" };
            var bytes=Raw(id);File.WriteAllBytes(SafePath(folder,record.Binary),bytes);record.BinaryHash=Hash(SafePath(folder,record.Binary));
            switch(obj)
            {
                case GfxObj mesh:
                    record.Mesh=$"{id:X8}.obj";Meshes.Export(mesh,SafePath(folder,record.Mesh));record.MeshHash=Hash(SafePath(folder,record.Mesh));
                    break;
                case RenderSurface texture:
                    try { var file=$"{id:X8}.png";Textures.Export(texture,Dats,SafePath(folder,file));record.Texture=file;record.TextureHash=Hash(SafePath(folder,file)); }
                    catch(Exception ex) { project.Notes.Add($"{id:X8}: PNG export unavailable: {ex.Message}. Binary preserved."); }
                    break;
                case Setup setup:
                    record.Setup=new SetupEdit { Parts=setup.Parts.Select(p=>JsonFiles.Hex(p.DataId)).ToList(),DefaultScales=setup.DefaultScale.Select(p=>new[]{p.X,p.Y,p.Z}).ToList(),Height=setup.Height,Radius=setup.Radius,StepUpHeight=setup.StepUpHeight,StepDownHeight=setup.StepDownHeight };
                    break;
                case ClothingTable clothing:
                    record.Clothing=clothing.ClothingBaseEffects.Select(pair=>new ClothingBaseEdit { SetupId=JsonFiles.Hex(pair.Key),Parts=pair.Value.CloObjectEffects.Select(p=>new ClothingPartEdit { Index=p.Index,ModelId=JsonFiles.Hex(p.ModelId),TextureSwaps=p.CloTextureEffects.Select(t=>new TextureSwapEdit { OldTexture=JsonFiles.Hex(t.OldTexture),NewTexture=JsonFiles.Hex(t.NewTexture) }).ToList() }).ToList() }).ToList();
                    break;
                case Surface surface:
                    record.Material=new MaterialEdit { TextureId=JsonFiles.Hex(surface.OrigTextureId),PaletteId=JsonFiles.Hex(surface.OrigPaletteId),Translucency=surface.Translucency,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse };
                    break;
            }
            project.Records.Add(record);
            PaletteEditing.Export(obj,record,folder);
            RigAnimationEditing.Export(obj,record);
            SetupCollisionEditing.Export(obj,record);
            ParticleEditing.Export(obj,record);
            foreach(var dependency in OwnedDependencies(obj))pending.Enqueue(dependency);
            log($"Exported {obj.GetType().Name} {id:X8}");
        }
        // Blender's MTL-linked material images are editable aliases of the real image records.
        // Keep each alias's palette context so indexed clothing remains dyeable on import.
        foreach(var record in project.Records.Where(r=>r.Mesh!=null))
        {
            var mesh=(GfxObj)Read(JsonFiles.Id(record.Id));
            using var mtl=new StreamWriter(Path.ChangeExtension(SafePath(folder,record.Mesh!),".mtl"));
            for(int i=0;i<mesh.Surfaces.Count;i++)
            {
                var surface=Dats.Get<Surface>(mesh.Surfaces[i])??throw Missing(mesh.Surfaces[i]);
                mtl.WriteLine($"newmtl ac_slot_{i}\nKd 1 1 1\nd {Math.Clamp(1-surface.Translucency,0,1).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                if((uint)surface.OrigTextureId!=0)
                {
                    var tex=Dats.Get<SurfaceTexture>(surface.OrigTextureId);
                    if(tex?.Textures.Count>0)
                    {
                        var rt=Dats.Get<RenderSurface>(tex.Textures[0]);
                        if(rt!=null)
                        {
                            var png=$"material_{surface.Id:X8}.png";
                            try
                            {
                                Textures.Export(rt,Dats,SafePath(folder,png),surface.OrigPaletteId);mtl.WriteLine($"map_Kd {png}");
                                var imageRecord=project.Records.Single(r=>JsonFiles.Id(r.Id)==rt.Id);
                                if(!imageRecord.TextureAliases.Any(a=>a.File==png))imageRecord.TextureAliases.Add(new TextureAlias { File=png,Hash=Hash(SafePath(folder,png)),PaletteId=JsonFiles.Hex(surface.OrigPaletteId) });
                            }
                            catch(Exception ex) { project.Notes.Add($"Material {surface.Id:X8}: {ex.Message}"); }
                        }
                    }
                }
                else
                {
                    var c=surface.ColorValue;
                    mtl.WriteLine(FormattableString.Invariant($"Kd {c.Red/255f} {c.Green/255f} {c.Blue/255f}"));
                }
                mtl.WriteLine();
            }
        }
        project.Notes.Add("Edit ID-named PNGs or the material_*.png files linked by Blender's MTL. Both import into their associated image records. Conflicting edits to a shared image are rejected. See texture-map.json for owners, palettes, and resolution variants.");
        project.Notes.Add("Changed OBJ geometry rebuilds its drawing BSP and uses setup collision primitives; mesh collision and distance-degrade links are removed on that mesh.");
        project.Notes.Add("Indexed PNG imports quantize to the original palette to retain clothing dye behavior. Animation, hierarchy, palette effects, and unexposed fields are preserved.");
        JsonFiles.Write(Path.Combine(folder,"project.json"),project);
        WriteTextureMap(project,folder);
        log($"Project ready: {project.Records.Count} linked records.");return project;
    }
    private static bool CloneSupported(uint id)=>(id>>24) is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 0x0F or 0x10 or 0x32 or 0x33 or 0x34;

    private byte[] Raw(uint id)
    {
        if(Dats.Portal.TryGetFileBytes(id,out var bytes))return bytes;
        if(Dats.HighRes.TryGetFileBytes(id,out bytes))return bytes;
        throw Missing(id);
    }
    internal static IEnumerable<uint> OwnedDependencies(DBObj obj)
    {
        foreach(var dependency in RigAnimationEditing.OwnedDependencies(obj))yield return dependency;
        foreach(var dependency in ParticleEditing.OwnedDependencies(obj))yield return dependency;
        switch(obj)
        {
            case Setup setup: foreach(var p in setup.Parts)yield return p; break;
            case GfxObj mesh: foreach(var s in mesh.Surfaces)yield return s; break;
            case Surface surface:
                if(surface.Type.HasFlag(SurfaceType.Base1Image)||surface.Type.HasFlag(SurfaceType.Base1ClipMap)) { yield return surface.OrigTextureId;yield return surface.OrigPaletteId; } break;
            case SurfaceTexture texture: foreach(var t in texture.Textures)yield return t; break;
            case RenderSurface render: if(render.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)yield return render.DefaultPaletteId; break;
            case PalSet set: foreach(var palette in set.Palettes)yield return palette; break;
            case ClothingTable clothing:
                foreach(var effect in clothing.ClothingBaseEffects.Values)
                foreach(var part in effect.CloObjectEffects)
                {
                    yield return part.ModelId;
                    foreach(var tex in part.CloTextureEffects){yield return tex.OldTexture;yield return tex.NewTexture;}
                }
                foreach(var effect in clothing.ClothingSubPalEffects.Values)
                {
                    yield return effect.Icon;
                    foreach(var palette in effect.CloSubPalettes)yield return palette.PaletteSet;
                }
                break;
        }
    }

    public Dictionary<string,string> Build(string projectFolder,string outputFolder,bool preserveIds=false)
    {
        projectFolder=Path.GetFullPath(projectFolder);outputFolder=Path.GetFullPath(outputFolder);
        // Refuse source aliases, junctions, existing directories, and output nested in the input.
        if(Directory.Exists(outputFolder)||File.Exists(outputFolder))throw new IOException("Build destination must be a new folder; existing folders are never overwritten.");
        if(IsWithin(outputFolder,Source)||IsWithin(outputFolder,projectFolder)||IsWithin(Source,outputFolder))throw new IOException("Choose a separate build folder outside the source DAT and project folders.");
        RejectReparseAncestors(outputFolder);
        var project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));
        if(project.Version is not (1 or 2)||project.Records.Count==0)throw new InvalidDataException("Unsupported or empty project. Collision edits require Studio0.15 or newer.");
        if(project.RecordWorkspace)
        {
            var workspaceReport=RecordWorkspace.Build(this,project,projectFolder,outputFolder,preserveIds,log);
            RidingSkills.WriteDefinition(outputFolder,project.RidingSkill);return workspaceReport;
        }
        foreach(var name in DatNames.Take(2))
        {
            log($"Checking source {name}…");
            if(!project.SourceHashes.TryGetValue(name,out var expected)||Hash(Path.Combine(Source,name))!=expected)throw new InvalidDataException($"Source {name} differs from the DAT used for export. Re-export against this DAT set.");
        }
        var prepared=PrepareAssets(projectFolder,project,preserveIds);
        var objects=prepared.Objects;var modified=prepared.Modified;var sourceIds=prepared.SourceIds;
        if(!objects.ContainsKey(JsonFiles.Id(project.RootId)))throw new InvalidDataException("Root ID is not in the project.");
        ValidateRecords(objects,sourceIds,project);
        var appendedFlightIds=project.Records.Where(r=>r.FlightMotion!=null).Select(r=>JsonFiles.Id(r.Id)).ToHashSet();
        var map=preserveIds?objects.Keys.ToDictionary(id=>id,id=>id):Allocate(objects.Keys,appendedFlightIds);
        var destinations=objects.Keys.ToDictionary(id=>map[id],id=>Dats.Portal.Tree.HasFile(sourceIds[id])?"client_portal.dat":"client_highres.dat");
        foreach(var obj in objects.Values)
        {
            PaletteAdapter.RemapItemSetupKeys(obj,project.Records.FirstOrDefault(r=>JsonFiles.Id(r.Id)==obj.Id),map);
            Remap(obj,map,objects);
        }
        // Serialize and reparse every record before copying any large DATs.
        var packed=objects.Where(pair=>!preserveIds||modified.Contains(pair.Key)).ToDictionary(pair=>map[pair.Key],pair=>Pack(pair.Value));
        var fixedOverrides=new HashSet<uint>();
        var riding=RidingSkills.PrepareOverride(this,project.RidingSkill);
        if(riding!=null)
        {
            packed.Add(RidingSkills.TableId,riding);destinations.Add(RidingSkills.TableId,"client_portal.dat");map.Add(RidingSkills.TableId,RidingSkills.TableId);fixedOverrides.Add(RidingSkills.TableId);
        }
        if(packed.Count==0)throw new InvalidDataException("No record data changed. Edit the project before building in existing-ID mode.");
        foreach(var pair in packed)
        {
            var check=fixedOverrides.Contains(pair.Key)?RecordCodec.Create(Dats.Portal,pair.Key):Create(pair.Key);check.Unpack(new DatBinReader(pair.Value));check.Id=pair.Key;
            if(!Pack(check).SequenceEqual(pair.Value))throw new InvalidDataException($"Binary round trip failed for {pair.Key:X8}.");
        }
        var report=DatPublisher.Publish(this,project,outputFolder,packed,destinations,map,preserveIds,log,fixedOverrides);
        WriteAceSnippet(outputFolder,objects[JsonFiles.Id(project.RootId)],map);
        MountAssets.WriteBindings(outputFolder,project,map);
        RidingSkills.WriteDefinition(outputFolder,project.RidingSkill);
        return report;
    }
    private sealed record PreparedAssets(Dictionary<uint,DBObj> Objects,HashSet<uint> Modified,Dictionary<uint,uint> SourceIds);
    public IReadOnlyDictionary<uint,DBObj> PreviewObjects(string projectFolder)
    {
        var project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));
        if(project.RecordWorkspace)throw new InvalidDataException("Guided previews require an asset project.");
        var prepared=PrepareAssets(projectFolder,project,false);
        ValidateRecords(prepared.Objects,prepared.SourceIds,project);
        return prepared.Objects;
    }
    private PreparedAssets PrepareAssets(string projectFolder,AssetProject project,bool preserveIds)
    {
        if(project.Version is not (1 or 2))throw new InvalidDataException("Unsupported project version. Use a Studio version that supports this project.");
        var objects=new Dictionary<uint,DBObj>();var modified=new HashSet<uint>();var sourceIds=new Dictionary<uint,uint>();
        foreach(var record in project.Records)
        {
            uint id=JsonFiles.Id(record.Id);var path=SafePath(projectFolder,record.Binary);
            uint sourceId=record.SourceId==null?id:JsonFiles.Id(record.SourceId);
            bool staged=id!=sourceId;
            if((id>>24)!=(sourceId>>24))throw new InvalidDataException("A staged record must keep the same type as its source template.");
            if(staged&&(Dats.Portal.Tree.HasFile(id)||Dats.HighRes.Tree.HasFile(id)))throw new InvalidDataException($"Staged record {id:X8} collides with an existing DAT record.");
            MountAssets.ValidateRecord(record,staged);
            MountFlightAssets.ValidateRecord(record,staged);
            if(Convert.ToHexString(SHA256.HashData(Raw(sourceId)))!=record.BinaryHash)throw new InvalidDataException($"Source identity mismatch for {id:X8} (template {sourceId:X8}).");
            if(Hash(path)!=record.BinaryHash)throw new InvalidDataException($"Preserved binary {record.Binary} was modified. Edit supported project fields, OBJ, or PNG files instead.");
            var obj=Create(id);
            if(obj.GetType().Name!=record.Kind)throw new InvalidDataException($"Record type mismatch: {record.Id}");
            obj.Unpack(new DatBinReader(File.ReadAllBytes(path),Dats.Portal));obj.Id=sourceId;
            bool losslessTemplate=Pack(obj).SequenceEqual(File.ReadAllBytes(path));obj.Id=id;
            var beforeEdit=Pack(obj);
            ApplyEdits(obj,record,projectFolder,project);
            if(!beforeEdit.SequenceEqual(Pack(obj)))
            {
                if(preserveIds&&!losslessTemplate)throw new InvalidDataException($"Record {id:X8} has unparsed bytes. Preserve-ID editing requires a lossless parser; use an intentional raw record replacement for this format.");
                modified.Add(id);
            }
            if(!objects.TryAdd(id,obj))throw new InvalidDataException($"Duplicate project record {id:X8}.");
            sourceIds[id]=sourceId;if(staged)modified.Add(id);
        }
        ParticleAttachments.ValidateProject(project,objects);
        MountAssets.ValidateProject(project,objects,this);
        MountFlightAssets.ValidateProject(project,objects);
        return new PreparedAssets(objects,modified,sourceIds);
    }
    internal void ApplyEdits(DBObj obj,AssetRecord record,string folder,AssetProject project,bool editedTexture=true)
    {
        MountAssets.ApplyBeforeEdits(obj,record,this);
        PaletteEditing.Apply(obj,record);
        RigAnimationEditing.Apply(obj,record,folder);
        GuidedAssets.ApplyRecordEdits(obj,record);
        MountColorIsolation.ApplyRecordEdits(obj,record);
        MountPaletteVariants.ApplyRecordEdits(obj,record);
        RiderStartupEffects.ApplyRecordEdits(obj,record,this);
        ParticleEditing.Apply(obj,record);
        ParticleAttachments.ApplyScript(obj,record);
        if(obj is Setup setup && record.Setup is { } e)
        {
            if(e.Parts.Count!=setup.Parts.Count)throw new InvalidDataException("Keep the original setup part count to preserve its hierarchy and animation compatibility.");
            setup.Parts=e.Parts.Select(p=>(QualifiedDataId<GfxObj>)JsonFiles.Id(p)).ToList();
            setup.Height=Nonnegative(e.Height);setup.Radius=Nonnegative(e.Radius);setup.StepUpHeight=Nonnegative(e.StepUpHeight);setup.StepDownHeight=Nonnegative(e.StepDownHeight);
            if(e.DefaultScales.Count!=0)
            {
                if(e.DefaultScales.Count!=setup.Parts.Count)throw new InvalidDataException("DefaultScales must contain one XYZ scale per setup part.");
                setup.DefaultScale=e.DefaultScales.Select(p=>p.Length==3&&p.All(v=>float.IsFinite(v)&&v>0) ? new Vector3(p[0],p[1],p[2]) : throw new InvalidDataException("Scales must be three positive finite values.")).ToList();
                setup.Flags|=SetupFlags.HasDefaultScale;
            }
            else if(setup.DefaultScale.Count!=0)throw new InvalidDataException("Do not remove existing default scales.");
        }
        if(obj is ClothingTable clothing && record.Clothing is { } bases)
        {
            if(bases.Count==0)throw new InvalidDataException("Clothing must have at least one base setup.");
            clothing.ClothingBaseEffects.Clear();
            var baseIds=new HashSet<uint>();
            foreach(var b in bases)
            {
                if(!baseIds.Add(JsonFiles.Id(b.SetupId)))throw new InvalidDataException($"Duplicate clothing body setup {b.SetupId}.");
                var effect=new ClothingBaseEffect();
                foreach(var p in b.Parts)effect.CloObjectEffects.Add(new CloObjectEffect { Index=p.Index,ModelId=JsonFiles.Id(p.ModelId),CloTextureEffects=p.TextureSwaps.Select(t=>new CloTextureEffect { OldTexture=JsonFiles.Id(t.OldTexture),NewTexture=JsonFiles.Id(t.NewTexture) }).ToList() });
                clothing.ClothingBaseEffects.Add(JsonFiles.Id(b.SetupId),effect);
            }
        }
        if(obj is Surface surface && record.Material is { } m)
        {
            surface.OrigTextureId=JsonFiles.Id(m.TextureId);surface.OrigPaletteId=JsonFiles.Id(m.PaletteId);
            surface.Translucency=Unit(m.Translucency);surface.Luminosity=Unit(m.Luminosity);surface.Diffuse=Unit(m.Diffuse);
        }
        if(obj is GfxObj mesh && record.Mesh!=null)
        {
            var path=SafePath(folder,record.Mesh);
            if(Hash(path)!=record.MeshHash) { log($"Rebuilding mesh {record.Id}…");Meshes.Import(mesh,path); }
        }
        if(obj is RenderSurface render&&editedTexture)ApplyTextureEdits(render,record,folder,project);
        SetupCollisionEditing.Apply(obj,record);
        PaletteAdapter.ApplyRecordEdits(this,obj,record,folder,project);
        ArmorProjects.ApplyRecordEdits(this,obj,record,folder);
    }

    internal void ApplyTextureEdits(RenderSurface render,AssetRecord record,string folder,AssetProject project)
    {
        var candidates=new List<(string File,string? Hash,uint Palette)>();
        if(record.Texture!=null)candidates.Add((record.Texture,record.TextureHash,render.DefaultPaletteId));
        candidates.AddRange(record.TextureAliases.Select(a=>(a.File,(string?)a.Hash,JsonFiles.Id(a.PaletteId)==0?render.DefaultPaletteId:JsonFiles.Id(a.PaletteId))));
        RenderSurface? chosen=null;string? chosenFile=null;
        foreach(var candidate in candidates)
        {
            var path=SafePath(folder,candidate.File);
            if(Hash(path)==candidate.Hash)continue;
            var imported=new RenderSurface();imported.Unpack(new DatBinReader(Pack(render)));
            if(!record.GuidedTrueColor&&render.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
            {
                var palRecord=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==candidate.Palette);
                Palette palette;
                if(palRecord!=null)
                {
                    var palPath=SafePath(folder,palRecord.Binary);
                    if(Hash(palPath)!=palRecord.BinaryHash)throw new InvalidDataException("Palette binary was changed.");
                    palette=new Palette();palette.Unpack(new DatBinReader(File.ReadAllBytes(palPath)));PaletteEditing.Apply(palette,palRecord);
                }
                else palette=Dats.Get<Palette>(candidate.Palette)??throw Missing(candidate.Palette);
                Textures.ImportIndexed(imported,path,palette);
            }
            else Textures.Import(imported,path);
            if(chosen!=null&&(chosen.Width!=imported.Width||chosen.Height!=imported.Height||chosen.Format!=imported.Format||!chosen.SourceData.SequenceEqual(imported.SourceData)))
                throw new InvalidDataException($"Conflicting texture edits for {record.Id}: {chosenFile} and {candidate.File}. Edit one file, or make both encode the same image.");
            chosen=imported;chosenFile=candidate.File;
        }
        if(chosen==null)return;
        render.Width=chosen.Width;render.Height=chosen.Height;render.Format=chosen.Format;render.SourceData=chosen.SourceData;
        log($"Imported texture {record.Id} from {chosenFile}");
    }

    private void WriteTextureMap(AssetProject project,string folder)
    {
        var images=project.Records.Where(r=>r.Kind==nameof(RenderSurface)).Select(r=>
        {
            var image=(RenderSurface)Read(JsonFiles.Id(r.Id));
            return new { r.Id,r.Texture,Aliases=r.TextureAliases, image.Width,image.Height,Format=image.Format.ToString(),DefaultPalette=JsonFiles.Hex(image.DefaultPaletteId),Database=Dats.Portal.Tree.HasFile(image.Id)?"client_portal.dat":"client_highres.dat" };
        }).ToArray();
        var links=new List<object>();
        foreach(var record in project.Records)
        {
            var obj=Read(JsonFiles.Id(record.Id));
            switch(obj)
            {
                case GfxObj mesh:for(int i=0;i<mesh.Surfaces.Count;i++)links.Add(new { Owner=record.Id,Role=$"material slot {i}",Target=JsonFiles.Hex(mesh.Surfaces[i]) });break;
                case Surface surface:links.Add(new { Owner=record.Id,Role="material texture",Target=JsonFiles.Hex(surface.OrigTextureId),Palette=JsonFiles.Hex(surface.OrigPaletteId) });break;
                case SurfaceTexture texture:for(int i=0;i<texture.Textures.Count;i++)links.Add(new { Owner=record.Id,Role=$"image/resolution entry {i}",Target=JsonFiles.Hex(texture.Textures[i]) });break;
                case ClothingTable clothing:
                    foreach(var b in clothing.ClothingBaseEffects)
                    foreach(var part in b.Value.CloObjectEffects)
                    foreach(var swap in part.CloTextureEffects)links.Add(new { Owner=record.Id,Role="clothing substitution",BodySetup=JsonFiles.Hex(b.Key),Part=part.Index,OldTexture=JsonFiles.Hex(swap.OldTexture),NewTexture=JsonFiles.Hex(swap.NewTexture) });
                    foreach(var effect in clothing.ClothingSubPalEffects)links.Add(new { Owner=record.Id,Role="clothing shade",Shade=effect.Key,Icon=JsonFiles.Hex(effect.Value.Icon),PaletteSets=effect.Value.CloSubPalettes.Select(p=>JsonFiles.Hex(p.PaletteSet)).ToArray() });
                    break;
            }
        }
        JsonFiles.Write(Path.Combine(folder,"texture-map.json"),new { project.RootId,Images=images,Links=links });
    }
    private static float Nonnegative(float n)=>float.IsFinite(n)&&n>=0?n:throw new InvalidDataException("Setup dimensions must be finite and nonnegative.");
    private static float Unit(float n)=>float.IsFinite(n)&&n>=0&&n<=1?n:throw new InvalidDataException("Material parameters must be between zero and one.");

    internal void ValidateRecords(Dictionary<uint,DBObj> objects,Dictionary<uint,uint>? sourceIds=null,AssetProject? project=null)
    {
        foreach(var obj in objects.Values)
        {
            PaletteEditing.Validate(obj);
            RigAnimationEditing.Validate(obj);
            var original=TryRead(sourceIds?.GetValueOrDefault(obj.Id,obj.Id)??obj.Id);
            SetupCollisionEditing.Validate(obj,original);
            var record=project?.Records.FirstOrDefault(r=>JsonFiles.Id(r.Id)==obj.Id);
            ParticleEditing.Validate(obj,RiderStartupEffects.ValidationBaseline(this,record,original));
            DatValidation.Validate(obj,original);
            RigAnimationEditing.ValidateCompatibility(obj,id=>objects.GetValueOrDefault(id)??TryRead(id),original,id=>TryRead(sourceIds?.GetValueOrDefault(id,id)??id));
            void Typed(uint id,uint type,bool zero=false)
            {
                if(id==0&&zero)return;
                if(id>>24!=type)throw new InvalidDataException($"{obj.Id:X8} has a reference of the wrong type: {id:X8}, expected type {type:X2}.");
            }
            switch(obj)
            {
                case Setup s:foreach(var p in s.Parts)Typed(p,1);break;
                case GfxObj g:foreach(var s in g.Surfaces)Typed(s,8);break;
                case Surface s:Typed(s.OrigTextureId,5,true);Typed(s.OrigPaletteId,4,true);break;
                case ClothingTable clothes:
                    foreach(var b in clothes.ClothingBaseEffects)
                    {
                        Typed(b.Key,2);
                        foreach(var p in b.Value.CloObjectEffects)
                        {
                            Typed(p.ModelId,1,true);
                            foreach(var t in p.CloTextureEffects){Typed(t.OldTexture,5);Typed(t.NewTexture,5);}
                        }
                    }
                    break;
            }
            foreach(var dependency in AllReferences(obj))
                if(dependency!=0&&!objects.ContainsKey(dependency)&&!Dats.Portal.Tree.HasFile(dependency)&&!Dats.HighRes.Tree.HasFile(dependency)&&!Dats.Cell.Tree.HasFile(dependency)&&!Dats.Local.Tree.HasFile(dependency))throw new InvalidDataException($"{obj.Id:X8} references missing record {dependency:X8}.");
            if(obj is ClothingTable c)
            foreach(var b in c.ClothingBaseEffects)
            {
                var setup=objects.GetValueOrDefault(b.Key) as Setup ?? Dats.Get<Setup>(b.Key)??throw Missing(b.Key);
                if(b.Value.CloObjectEffects.Select(p=>p.Index).Distinct().Count()!=b.Value.CloObjectEffects.Count)throw new InvalidDataException("Duplicate clothing body-part index.");
                foreach(var part in b.Value.CloObjectEffects)if(part.Index>=setup.Parts.Count)throw new InvalidDataException($"Clothing body-part index {part.Index} is outside setup {b.Key.DataId:X8}.");
            }
        }
    }
    private DBObj? TryRead(uint id){try{return Read(id);}catch{return null;}}
    private static IEnumerable<uint> AllReferences(object? value)
    {
        if(value==null||value is string||value.GetType().IsPrimitive||value.GetType().IsEnum||value is byte[])yield break;
        if(value is QualifiedDataId id) { yield return id.DataId;yield break; }
        if(value is RenderSurface render && render.DefaultPaletteId!=0 && render.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)yield return render.DefaultPaletteId;
        if(value is IDictionary dictionary)
        {
            foreach(DictionaryEntry pair in dictionary)
            { foreach(var r in AllReferences(pair.Key))yield return r;foreach(var r in AllReferences(pair.Value))yield return r; }
            yield break;
        }
        if(value is IEnumerable sequence)
        { foreach(var item in sequence)foreach(var r in AllReferences(item))yield return r;yield break; }
        foreach(var field in value.GetType().GetFields(BindingFlags.Instance|BindingFlags.Public))foreach(var r in AllReferences(field.GetValue(value)))yield return r;
    }

    private Dictionary<uint,uint> Allocate(IEnumerable<uint> ids,IReadOnlySet<uint>? appendedIds=null)
    {
        var map=new Dictionary<uint,uint>();var used=new HashSet<uint>();var nextByType=new Dictionary<uint,uint>();
        // Keep every pre-flight destination stable; alternate tables consume IDs only
        // after the original records have followed their unchanged allocation order.
        foreach(uint id in ids.OrderBy(id=>appendedIds?.Contains(id)==true?1:0).ThenBy(id=>id))
        {
            uint type=id>>24; uint low=type is 5 or 6 or 7 ? 0x00FFFFFFu : 0x0000FFFFu;
            uint first=type<<24;uint candidate=nextByType.GetValueOrDefault(type,first|low);
            while(candidate>first&&(used.Contains(candidate)||Dats.Portal.Tree.HasFile(candidate)||Dats.HighRes.Tree.HasFile(candidate)))candidate--;
            if(candidate==first)throw new InvalidDataException($"No unused IDs remain for type {type:X2}.");
            map[id]=candidate;used.Add(candidate);
            nextByType[type]=candidate-1;
        }
        return map;
    }
    private static void Remap(DBObj obj,Dictionary<uint,uint> map,Dictionary<uint,DBObj> objects)
    {
        uint M(uint value)=>map.GetValueOrDefault(value,value);
        RigAnimationEditing.Remap(obj,map);
        ParticleEditing.Remap(obj,map);
        switch(obj)
        {
            case Setup s: s.Parts=s.Parts.Select(p=>(QualifiedDataId<GfxObj>)M(p)).ToList(); break;
            case GfxObj g:g.Surfaces=g.Surfaces.Select(p=>(QualifiedDataId<Surface>)M(p)).ToList();break;
            case Surface s:s.OrigTextureId=M(s.OrigTextureId);s.OrigPaletteId=M(s.OrigPaletteId);break;
            case SurfaceTexture s:s.Textures=s.Textures.Select(p=>(QualifiedDataId<RenderSurface>)M(p)).ToList();break;
            case RenderSurface r:r.DefaultPaletteId=M(r.DefaultPaletteId);break;
            case PalSet p:p.Palettes=p.Palettes.Select(v=>(QualifiedDataId<Palette>)M(v)).ToList();break;
            case ClothingTable c:
                foreach(var b in c.ClothingBaseEffects.Values)
                foreach(var p in b.CloObjectEffects)
                {
                    bool clonedMesh=objects.ContainsKey(p.ModelId);
                    p.ModelId=M(p.ModelId);
                    foreach(var t in p.CloTextureEffects)
                    {
                        if(clonedMesh)t.OldTexture=M(t.OldTexture);
                        t.NewTexture=M(t.NewTexture);
                    }
                }
                // A swapped-in mesh uses cloned surface textures, so its match keys follow
                // that remap. Texture-only body effects keep original match keys. Base setup
                // keys always identify the existing player body and stay original.
                foreach(var effect in c.ClothingSubPalEffects.Values)
                {
                    effect.Icon=M(effect.Icon);
                    foreach(var palette in effect.CloSubPalettes)palette.PaletteSet=M(palette.PaletteSet);
                }
                break;
        }
        obj.Id=map[obj.Id];
    }
    private static DBObj Create(uint id)=>(id>>24) switch
    {1=>new GfxObj(),2=>new Setup(),3=>new Animation(),4=>new Palette(),5=>new SurfaceTexture(),6 or 7=>new RenderSurface(),8=>new Surface(),9=>new MotionTable(),0x0F=>new PalSet(),0x10=>new ClothingTable(),0x32=>new ParticleEmitter(),0x33=>new PhysicsScript(),0x34=>new PhysicsScriptTable(),_=>throw new NotSupportedException($"Unsupported asset ID {id:X8}.")};
    public static byte[] Pack(DBObj obj)
    {
        for(int size=65536;size<=64*1024*1024;size*=2)
        {
            var buffer=new byte[size];var writer=new DatBinWriter(buffer);
            try { if(!obj.Pack(writer))throw new InvalidDataException("Record serialization failed.");return buffer[..writer.Offset]; }
            catch(ArgumentOutOfRangeException)when(size<64*1024*1024) { }
        }
        throw new InvalidDataException("Record is too large.");
    }
    private static bool IsWithin(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string SafePath(string root,string relative)
    {
        root=Path.GetFullPath(root);
        var path=Path.GetFullPath(Path.Combine(root,relative));
        if(Path.IsPathRooted(relative)||!IsWithin(path,root)||path==root)throw new InvalidDataException("Project file path must stay inside its project folder.");
        RejectReparseAncestors(path);return path;
    }
    internal static void RejectReparseAncestors(string path)
    {
        for(var item=path;!string.IsNullOrEmpty(item);item=Path.GetDirectoryName(item))
            if((Directory.Exists(item)||File.Exists(item))&&(File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)throw new IOException("Use ordinary folders, not junctions or symbolic links.");
    }
    internal static void WriteAceSnippet(string folder,DBObj root,Dictionary<uint,uint> map)
    {
        // Reviewable patch for an existing custom ACE item. Never connect to its database.
        int? property=root is Setup?1:root is ClothingTable?7:null;
        string text="-- ACAssetTool. Review against a copy of your ACE world database.\n-- Replace YOUR_CUSTOM_WCID with the WCID of an existing custom item.\n";
        if(property!=null)
            text+=$"UPDATE `weenie_properties_d_i_d` SET `value` = {root.Id} WHERE `object_Id` = YOUR_CUSTOM_WCID AND `type` = {property};\n-- If the DID property does not yet exist, INSERT it instead.\n";
        else text+="-- This root is an asset component. Link it through a Setup or ClothingTable first.\n";
        text+="-- Setup DID type = 1. MotionTable DID type = 2. ClothingBase DID type = 7.\n-- This snippet does not create a complete wearable item or select coverage, layering, icon, or equipment properties.\n";
        File.WriteAllText(Path.Combine(folder,"ace-reference.sql.txt"),text);
    }
}



