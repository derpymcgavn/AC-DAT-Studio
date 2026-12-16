using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public List<string>? GuidedSurfaces { get; set; }
    public List<string>? GuidedImages { get; set; }
    public string? GuidedPaletteId { get; set; }
    public uint? GuidedSurfaceType { get; set; }
    public bool GuidedTrueColor { get; set; }
}

public sealed class ObjImportOptions
{
    public float Scale { get; set; } = 1;
    public float RotationX { get; set; }
    public float RotationY { get; set; }
    public float RotationZ { get; set; }
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public float OffsetZ { get; set; }
    public bool FitToReference { get; set; }
    public bool UseMtlTextures { get; set; } = true;
    public bool UseTrueColorTextures { get; set; } = true;
}
public sealed record SetupPartSlot(int Index,string ModelId,int MaterialCount,int VertexCount,float[] ReferenceSize,string Label);
public sealed record GuidedTextureImage(string Id,string? File,int Width,int Height,string Format);
public sealed record ClothingTextureSlot(string BodySetupId,uint PartIndex,string ModelId,string OldTextureId,string TextureId,string Label,List<GuidedTextureImage> Images);
public sealed class GuidedObjPreview
{
    public required GfxObj Mesh { get; init; }
    public PixelImage? TexturePreview { get; init; }
    public required float[] ReferenceSize { get; init; }
    public required float[] ImportedSize { get; init; }
    public int MaterialCount { get; init; }
    public string Summary { get; init; } = "";
    public List<string> Warnings { get; init; } = [];
    internal string ObjText { get; init; } = "";
    internal List<string> MaterialNames { get; init; } = [];
    internal Dictionary<string,string> MaterialPngs { get; init; } = [];
}
public sealed class GuidedChangeResult
{
    public string Message { get; init; } = "";
    public List<string> ChangedRecords { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public string? NewModelId { get; init; }
    public int ReplacedUses { get; init; }
}

public static partial class GuidedAssets
{
    public static void ApplyRecordEdits(DBObj obj,AssetRecord record)
    {
        if(obj is GfxObj mesh && record.GuidedSurfaces is { } surfaces)
        {
            if(surfaces.Count is <1 or >32767)throw new InvalidDataException("A guided mesh needs 1–32,767 material slots.");
            mesh.Surfaces=surfaces.Select(s=>(QualifiedDataId<Surface>)Typed(s,8)).ToList();
        }
        if(obj is SurfaceTexture texture && record.GuidedImages is { } images)
        {
            if(images.Count is <1 or >256)throw new InvalidDataException("A texture needs 1–256 image/resolution entries.");
            texture.Textures=images.Select(s=>(QualifiedDataId<RenderSurface>)ImageId(s)).ToList();
        }
        if(obj is RenderSurface render && record.GuidedPaletteId!=null)render.DefaultPaletteId=Typed(record.GuidedPaletteId,4,true);
        if(obj is Surface material && record.GuidedSurfaceType is { } type)material.Type=(SurfaceType)type;
    }

    public static IReadOnlyList<SetupPartSlot> GetSetupParts(string source,string projectFolder,uint setupId)
    {
        using var context=new Context(source,projectFolder);
        var setup=context.Require(setupId,nameof(Setup));
        var parts=setup.Setup?.Parts??throw new InvalidDataException("Export this setup as an asset project first.");
        return parts.Select((id,index)=>
        {
            var mesh=(GfxObj)context.Read(context.Require(JsonFiles.Id(id),nameof(GfxObj)));
            var size=Size(Bounds(mesh.VertexArray.Vertices.Values.Select(v=>v.Origin)));
            return new SetupPartSlot(index,id,mesh.Surfaces.Count,mesh.VertexArray.Vertices.Count,size,$"Part {index} · {id} · {mesh.VertexArray.Vertices.Count:N0} vertices");
        }).ToArray();
    }

    public static IReadOnlyList<ClothingTextureSlot> GetClothingTextures(string source,string projectFolder,uint clothingId)
    {
        using var context=new Context(source,projectFolder);
        var clothing=context.Require(clothingId,nameof(ClothingTable));
        var result=new List<ClothingTextureSlot>();
        foreach(var body in clothing.Clothing??throw new InvalidDataException("Export this clothing table as an asset project first."))
        foreach(var part in body.Parts)
        foreach(var swap in part.TextureSwaps)
        {
            var texture=(SurfaceTexture)context.Read(context.Require(JsonFiles.Id(swap.NewTexture),nameof(SurfaceTexture)));
            var images=texture.Textures.Select(id=>
            {
                var record=context.Require(id,nameof(RenderSurface));var image=(RenderSurface)context.Read(record);
                return new GuidedTextureImage(record.Id,record.Texture,image.Width,image.Height,image.Format.ToString());
            }).ToList();
            result.Add(new ClothingTextureSlot(body.SetupId,part.Index,part.ModelId,swap.OldTexture,swap.NewTexture,
                $"Body {body.SetupId} · part {part.Index} · {swap.OldTexture} → {swap.NewTexture} · {images.Count} image entries",images));
        }
        return result;
    }

    public static GuidedObjPreview PreviewSetupPart(string source,string projectFolder,uint setupId,int partIndex,string objFile,ObjImportOptions options,string? texturePng=null)
    {
        using var context=new Context(source,projectFolder);
        var setup=context.Require(setupId,nameof(Setup));var parts=setup.Setup?.Parts??throw new InvalidDataException("Export a setup asset project first.");
        if(partIndex<0||partIndex>=parts.Count)throw new InvalidDataException($"Choose an existing part slot from 0 to {parts.Count-1}. This workflow does not add animation bones.");
        var reference=(GfxObj)context.Read(context.Require(JsonFiles.Id(parts[partIndex]),nameof(GfxObj)));
        if(reference.Surfaces.Count==0)throw new InvalidDataException("This part has no material template. Choose a part with at least one material slot.");
        var prepared=PrepareObj(objFile,reference,options,texturePng);
        var preview=Clone<GfxObj>(reference);
        preview.Surfaces=Enumerable.Range(0,prepared.Names.Count).Select(i=>reference.Surfaces[Math.Min(i,reference.Surfaces.Count-1)]).ToList();
        var temp=context.NewFile("preview.obj");
        try {File.WriteAllText(temp,prepared.Text);Meshes.Import(preview,temp);DatValidation.Validate(preview,reference);}
        finally {if(File.Exists(temp))File.Delete(temp);}
        PixelImage? image=null;
        if(texturePng!=null)image=PixelImage.LoadPng(texturePng);
        else if(prepared.MaterialPngs.Count>0)image=PixelImage.LoadPng(prepared.MaterialPngs.Values.First());
        if(prepared.Names.Count>1)prepared.Warnings.Add("The quick preview uses the first texture; the DAT import retains each material slot and its own PNG.");
        prepared.Warnings.Add("Imported geometry uses the setup's existing collision primitives; it does not create new building collision or animation bones.");
        var size=Size(Bounds(preview.VertexArray.Vertices.Values.Select(v=>v.Origin)));
        return new GuidedObjPreview {Mesh=preview,TexturePreview=image,ReferenceSize=Size(Bounds(reference.VertexArray.Vertices.Values.Select(v=>v.Origin))),ImportedSize=size,MaterialCount=prepared.Names.Count,
            Summary=$"Replace setup {setupId:X8}, part {partIndex}: {preview.VertexArray.Vertices.Count:N0} vertices, {preview.Polygons.Count:N0} drawing polygons, {prepared.Names.Count} material slots. Bounds {size[0]:0.###} × {size[1]:0.###} × {size[2]:0.###} AC units.",
            Warnings=prepared.Warnings,ObjText=prepared.Text,MaterialNames=prepared.Names,MaterialPngs=prepared.MaterialPngs};
    }

    public static GuidedChangeResult ReplaceSetupPart(string source,string projectFolder,uint setupId,int partIndex,string objFile,ObjImportOptions options,string? texturePng=null)
    {
        var preview=PreviewSetupPart(source,projectFolder,setupId,partIndex,objFile,options,texturePng);
        using var context=new Context(source,projectFolder);
        var setup=context.Require(setupId,nameof(Setup));var parts=setup.Setup!.Parts;
        var original=context.Require(JsonFiles.Id(parts[partIndex]),nameof(GfxObj));
        var mesh=(GfxObj)context.Read(original);var cloned=context.Duplicate(original);
        var surfaces=new List<string>();
        for(int i=0;i<preview.MaterialNames.Count;i++)
        {
            context.BeginIsolationScope();
            var template=context.Require(mesh.Surfaces[Math.Min(i,mesh.Surfaces.Count-1)],nameof(Surface));
            string? png=texturePng;
            if(png==null)preview.MaterialPngs.TryGetValue(preview.MaterialNames[i],out png);
            surfaces.Add(context.CloneSurface(template,png,!options.UseTrueColorTextures).Id);
        }
        cloned.GuidedSurfaces=surfaces;cloned.Mesh=context.RelativeFile($"{JsonFiles.Id(cloned.Id):X8}.obj");cloned.MeshHash=null;
        File.WriteAllText(Engine.SafePath(context.Folder,cloned.Mesh),preview.ObjText,new UTF8Encoding(false));
        parts[partIndex]=cloned.Id;
        context.Commit($"Guided OBJ import replaced setup {setupId:X8}, part {partIndex} with an isolated mesh.");
        return new GuidedChangeResult {Message=preview.Summary+" Only the chosen setup part was reassigned.",ChangedRecords=context.AddedIds,Warnings=preview.Warnings,NewModelId=cloned.Id,ReplacedUses=1};
    }

    public static GuidedChangeResult AssignExistingSetupPart(string source,string projectFolder,uint setupId,int partIndex,uint meshId)
    {
        using var context=new Context(source,projectFolder);
        var setup=context.Require(setupId,nameof(Setup));var parts=setup.Setup?.Parts??throw new InvalidDataException("Export a setup asset project first.");
        if(partIndex<0||partIndex>=parts.Count)throw new InvalidDataException("Choose an existing setup part slot; this workflow does not add bones.");
        var template=context.Ensure(meshId);if(template.Kind!=nameof(GfxObj))throw new InvalidDataException("Choose a graphics-object mesh (01xxxxxx), not another setup.");
        var mesh=(GfxObj)context.Read(template);var isolated=context.Duplicate(template);
        isolated.GuidedSurfaces=mesh.Surfaces.Select(id=>context.CloneSurface(context.Ensure(id),null,true).Id).ToList();
        parts[partIndex]=isolated.Id;context.Commit($"Assigned existing AC mesh {meshId:X8} to setup {setupId:X8}, part {partIndex}, with isolated materials/textures.");
        return new GuidedChangeResult {Message=$"Assigned mesh {meshId:X8} to part {partIndex}. Other part slots keep their existing mesh references.",ChangedRecords=context.AddedIds,NewModelId=isolated.Id,ReplacedUses=1};
    }

    public static GuidedChangeResult ReplaceClothingTexture(string source,string projectFolder,uint clothingId,uint oldTextureId,string newPng,bool allVariants=true,uint? bodySetupId=null,uint? partIndex=null,bool preserveDyeColors=true)
    {
        var input=PixelImage.LoadPng(newPng);
        using var context=new Context(source,projectFolder);
        var clothing=context.Require(clothingId,nameof(ClothingTable));
        if(!allVariants&&(bodySetupId==null||partIndex==null))throw new InvalidDataException("Select a body variant and part when replacing only one clothing variant.");
        var matches=(clothing.Clothing??throw new InvalidDataException("Export a clothing asset project first."))
            .Where(b=>allVariants||JsonFiles.Id(b.SetupId)==bodySetupId)
            .SelectMany(b=>b.Parts.Where(p=>partIndex==null||p.Index==partIndex).SelectMany(p=>p.TextureSwaps))
            .Where(t=>JsonFiles.Id(t.OldTexture)==oldTextureId).ToArray();
        if(matches.Length==0)throw new InvalidDataException("This clothing project has no matching texture substitution for the selected body/part.");
        var changed=new Dictionary<uint,string>();
        foreach(var swap in matches)
        {
            uint current=JsonFiles.Id(swap.NewTexture);
            if(!changed.TryGetValue(current,out var id))
            {
                id=context.CloneTexture(context.Require(current,nameof(SurfaceTexture)),input,preserveDyeColors).Id;changed[current]=id;
            }
            swap.NewTexture=id;
        }
        context.Commit($"Replaced {matches.Length} clothing texture substitution(s), resizing every image/resolution entry.");
        return new GuidedChangeResult {Message=$"Prepared {matches.Length} clothing texture replacement(s) across {changed.Count} texture chains. Every linked image was resized to its template dimensions; unrelated texture records remain unchanged.",ReplacedUses=matches.Length,ChangedRecords=context.AddedIds,
            Warnings=preserveDyeColors?["Dye palettes are preserved. Painted colors are quantized to the existing palette and may lose color detail."]:["Full-color PNG import preserves painted colors. Palette dye changes do not affect these new true-color images."]};
    }

    public static PixelImage PreviewClothingTexture(string source,string projectFolder,uint clothingId,uint oldTextureId,string newPng,bool allVariants=true,uint? bodySetupId=null,uint? partIndex=null,bool preserveDyeColors=true)
    {
        using var context=new Context(source,projectFolder);
        var clothing=context.Require(clothingId,nameof(ClothingTable));
        var match=(clothing.Clothing??throw new InvalidDataException("Export a clothing asset project first."))
            .Where(b=>allVariants||JsonFiles.Id(b.SetupId)==bodySetupId)
            .SelectMany(b=>b.Parts.Where(p=>partIndex==null||p.Index==partIndex).SelectMany(p=>p.TextureSwaps))
            .FirstOrDefault(t=>JsonFiles.Id(t.OldTexture)==oldTextureId)??throw new InvalidDataException("The selected clothing texture substitution no longer exists.");
        var texture=(SurfaceTexture)context.Read(context.Require(JsonFiles.Id(match.NewTexture),nameof(SurfaceTexture)));
        if(texture.Textures.Count==0)throw new InvalidDataException("This clothing substitution has no render images.");
        var image=(RenderSurface)context.Read(context.Require(texture.Textures[0],nameof(RenderSurface)),editedTexture:!preserveDyeColors);
        var resized=Resize(PixelImage.LoadPng(newPng),image.Width,image.Height);
        if(!preserveDyeColors||image.Format is not (PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16))return resized;
        var paletteRecord=context.Require(image.DefaultPaletteId,nameof(Palette));var palette=(Palette)context.Read(paletteRecord);
        var temp=context.NewFile("clothing-preview.png");
        try{resized.SavePng(temp);Textures.ImportIndexed(image,temp,palette);}
        finally{if(File.Exists(temp))File.Delete(temp);}
        var result=new byte[image.Width*image.Height*4];
        for(int i=0;i<image.Width*image.Height;i++)
        {
            int index=image.Format==PixelFormat.PFID_P8?image.SourceData[i]:BitConverter.ToUInt16(image.SourceData,i*2);
            var color=palette.Colors[index];result[i*4]=color.Blue;result[i*4+1]=color.Green;result[i*4+2]=color.Red;result[i*4+3]=color.Alpha;
        }
        return new(image.Width,image.Height,result);
    }

    public static GuidedChangeResult UndoLastChange(string projectFolder)
    {
        var folder=Path.GetFullPath(projectFolder);var manifest=Path.Combine(folder,"project.json");
        var project=JsonFiles.Read<AssetProject>(manifest);
        if(string.IsNullOrEmpty(project.GuidedUndoFile))throw new InvalidDataException("This project has no guided change to undo.");
        var backup=Engine.SafePath(folder,project.GuidedUndoFile);var parent=Path.GetDirectoryName(backup)!;
        var after=Path.Combine(parent,"after-change.sha256");var before=Path.Combine(parent,"before-change.sha256");
        if(!File.Exists(after)||Engine.Hash(manifest)!=File.ReadAllText(after).Trim())throw new InvalidDataException("The project changed after the guided import. Undo would overwrite those edits; save a separate copy before restoring a backup manually.");
        if(!File.Exists(before)||Engine.Hash(backup)!=File.ReadAllText(before).Trim())throw new InvalidDataException("The guided undo backup changed or is incomplete.");
        JsonFiles.Read<AssetProject>(backup);
        var temporary=Engine.SafePath(folder,$"guided/undo-{Guid.NewGuid():N}.json");Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        File.Copy(backup,temporary);File.Move(temporary,manifest,true);
        return new GuidedChangeResult {Message="Restored the project manifest from before the last guided change. Generated files remain on disk, but are no longer part of this project.",ReplacedUses=1};
    }

    private sealed class Context:IDisposable
    {
        public readonly Engine Reader;public readonly AssetProject Project;public readonly string Folder;
        private readonly string operation=$"guided/{Guid.NewGuid():N}";
        private readonly Dictionary<uint,AssetRecord> records;
        private readonly Dictionary<uint,AssetRecord> duplicates=[];
        private readonly Dictionary<uint,uint> nextStagingIds=[];
        private readonly string originalManifestHash;
        public readonly List<string> AddedIds=[];
        public Context(string source,string folder)
        {
            Folder=Path.GetFullPath(folder);var manifest=Path.Combine(Folder,"project.json");originalManifestHash=Engine.Hash(manifest);Project=JsonFiles.Read<AssetProject>(manifest);
            if(Project.RecordWorkspace)throw new InvalidDataException("Guided imports need an exported setup/clothing asset project, not a raw record workspace.");
            records=Project.Records.ToDictionary(r=>JsonFiles.Id(r.Id));Reader=new Engine(source);
            foreach(var name in Engine.DatNames.Take(2))if(!Project.SourceHashes.TryGetValue(name,out var hash)||Engine.Hash(Path.Combine(Reader.Source,name))!=hash){Reader.Dispose();throw new InvalidDataException("The project was exported from a different source DAT set. Re-export before attaching assets.");}
        }
        public void Dispose()=>Reader.Dispose();
        public void BeginIsolationScope()=>duplicates.Clear();
        public string RelativeFile(string file)
        {
            var relative=operation+"/"+file;var path=Engine.SafePath(Folder,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);return relative;
        }
        public string NewFile(string file)=>Engine.SafePath(Folder,RelativeFile(file));
        public AssetRecord Require(uint id,string? kind=null)
        {
            if(!records.TryGetValue(id,out var record))throw new InvalidDataException($"Project record {id:X8} is missing. Export the root and its related assets first.");
            if(kind!=null&&record.Kind!=kind)throw new InvalidDataException($"Expected {kind}, got {record.Kind} at {id:X8}.");return record;
        }
        public DBObj Read(AssetRecord record,bool editedTexture=true)
        {
            var source=Reader.Read(JsonFiles.Id(record.SourceId??record.Id));
            var value=(DBObj)Activator.CreateInstance(source.GetType())!;
            var binary=Engine.SafePath(Folder,record.Binary);if(Engine.Hash(binary)!=record.BinaryHash)throw new InvalidDataException("A preserved record binary changed; restore it before guided editing.");
            value.Unpack(new DatBinReader(File.ReadAllBytes(binary)));value.Id=JsonFiles.Id(record.Id);
            uint id=JsonFiles.Id(record.Id),sourceId=JsonFiles.Id(record.SourceId??record.Id);
            MountAssets.ValidateRecord(record,id!=sourceId&&!Reader.Dats.Portal.Tree.HasFile(id)&&!Reader.Dats.HighRes.Tree.HasFile(id));
            Reader.ApplyEdits(value,record,Folder,Project,editedTexture);
            return value;
        }
        public AssetRecord Ensure(uint id)
        {
            if(records.TryGetValue(id,out var record))return record;
            var obj=Reader.Read(id);record=new AssetRecord {Id=JsonFiles.Hex(id),Kind=obj.GetType().Name,Binary=RelativeFile($"source_{id:X8}.bin")};
            byte[] raw;if(!Reader.Dats.Portal.TryGetFileBytes(id,out raw!)&&!Reader.Dats.HighRes.TryGetFileBytes(id,out raw!))throw new InvalidDataException($"Missing source template {id:X8}.");
            File.WriteAllBytes(Engine.SafePath(Folder,record.Binary),raw);record.BinaryHash=Engine.Hash(Engine.SafePath(Folder,record.Binary));
            if(obj is Surface surface)record.Material=new MaterialEdit {TextureId=JsonFiles.Hex(surface.OrigTextureId),PaletteId=JsonFiles.Hex(surface.OrigPaletteId),Translucency=surface.Translucency,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse};
            if(obj is Palette palette)record.Palette=new PaletteEdit {Colors=palette.Colors.Select(PaletteEditing.FormatColor).ToList()};
            ParticleEditing.Export(obj,record);
            if(obj is GfxObj mesh){record.Mesh=RelativeFile($"source_{id:X8}.obj");Meshes.Export(mesh,Engine.SafePath(Folder,record.Mesh));record.MeshHash=Engine.Hash(Engine.SafePath(Folder,record.Mesh));}
            records.Add(id,record);Project.Records.Add(record);AddedIds.Add(record.Id);return record;
        }
        public AssetRecord Duplicate(AssetRecord original)
        {
            uint originalId=JsonFiles.Id(original.Id);if(duplicates.TryGetValue(originalId,out var existing))return existing;
            uint type=originalId>>24,first=type<<24,mask=type is 5 or 6 or 7?0x00FFFFFFu:0x0000FFFFu;
            uint id=nextStagingIds.TryGetValue(type,out var next)?next:first|mask;
            while(id>first&&(records.ContainsKey(id)||Reader.Dats.Portal.Tree.HasFile(id)||Reader.Dats.HighRes.Tree.HasFile(id)))id--;
            if(id==first)throw new InvalidDataException("There are no unused staging IDs for this asset type.");
            var clone=JsonSerializer.Deserialize<AssetRecord>(JsonSerializer.Serialize(original,JsonFiles.Options),JsonFiles.Options)!;
            clone.Id=JsonFiles.Hex(id);clone.SourceId=original.SourceId??original.Id;clone.Binary=RelativeFile($"{id:X8}.bin");
            File.Copy(Engine.SafePath(Folder,original.Binary),Engine.SafePath(Folder,clone.Binary));clone.RecordJson=null;clone.RecordJsonHash=null;clone.AllowBinaryEdit=false;
            clone.TextureAliases=[];
            for(int i=0;i<original.TextureAliases.Count;i++)
            {
                var alias=original.TextureAliases[i];var file=RelativeFile($"{id:X8}-alias-{i}.png");
                File.Copy(Engine.SafePath(Folder,alias.File),Engine.SafePath(Folder,file));
                clone.TextureAliases.Add(new TextureAlias {File=file,Hash=alias.Hash,PaletteId=alias.PaletteId});
            }
            if(original.Mesh!=null){clone.Mesh=RelativeFile($"{id:X8}.obj");File.Copy(Engine.SafePath(Folder,original.Mesh),Engine.SafePath(Folder,clone.Mesh));}
            if(original.Texture!=null){clone.Texture=RelativeFile($"{id:X8}.png");File.Copy(Engine.SafePath(Folder,original.Texture),Engine.SafePath(Folder,clone.Texture));}
            if(original.Animation?.FrameDocument is { } frameDocument){clone.Animation!.FrameDocument=RelativeFile($"{id:X8}.animation.json");File.Copy(Engine.SafePath(Folder,frameDocument),Engine.SafePath(Folder,clone.Animation.FrameDocument));clone.Animation.FrameDocumentHash=Engine.Hash(Engine.SafePath(Folder,clone.Animation.FrameDocument));}
            duplicates.Add(originalId,clone);records.Add(id,clone);Project.Records.Add(clone);AddedIds.Add(clone.Id);nextStagingIds[type]=id-1;return clone;
        }
        public AssetRecord CloneSurface(AssetRecord template,string? png,bool preserveDye)
        {
            var material=(Surface)Read(template);var clone=Duplicate(template);clone.Material??=new MaterialEdit {Diffuse=1};
            uint textureId=material.OrigTextureId;
            if(textureId==0&&png!=null)textureId=Reader.Dats.Portal.GetAllIdsOfType<SurfaceTexture>().First(id=>Reader.Dats.Get<SurfaceTexture>(id)!.Textures.Count>0);
            if(textureId!=0)
            {
                var texture=CloneTexture(Ensure(textureId),png==null?null:PixelImage.LoadPng(png),preserveDye,material.OrigPaletteId);
                clone.Material.TextureId=texture.Id;
            }
            uint palette=material.OrigPaletteId;
            clone.Material.PaletteId=palette==0||!preserveDye&&png!=null?JsonFiles.Hex(0):Duplicate(Ensure(palette)).Id;
            if(png!=null)
            {
                clone.GuidedSurfaceType=(uint)((material.Type&~(SurfaceType.Base1Solid|SurfaceType.Base1ClipMap))|SurfaceType.Base1Image);
                clone.Material.Translucency=0;clone.Material.Diffuse=1;
            }
            return clone;
        }
        public AssetRecord CloneTexture(AssetRecord template,PixelImage? input,bool preserveDye,uint materialPalette=0)
        {
            var original=(SurfaceTexture)Read(template);var clone=Duplicate(template);var imageIds=new List<string>();
            foreach(var imageId in original.Textures)
            {
                var imageTemplate=Ensure(imageId);var image=(RenderSurface)Read(imageTemplate,editedTexture:false);var newImage=Duplicate(imageTemplate);
                uint palette=image.DefaultPaletteId!=0?image.DefaultPaletteId:materialPalette;
                if(palette!=0)newImage.GuidedPaletteId=Duplicate(Ensure(palette)).Id;
                foreach(var alias in newImage.TextureAliases)
                {
                    uint overridePalette=JsonFiles.Id(alias.PaletteId);
                    if(overridePalette!=0)alias.PaletteId=Duplicate(Ensure(overridePalette)).Id;
                }
                if(input!=null)
                {
                    if(preserveDye&&image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16&&palette==0)throw new InvalidDataException($"Indexed texture {image.Id:X8} has no known palette. Choose full-color import or a different template.");
                    var resized=Resize(input,image.Width,image.Height);newImage.Texture=RelativeFile($"{JsonFiles.Id(newImage.Id):X8}.png");resized.SavePng(Engine.SafePath(Folder,newImage.Texture));newImage.TextureHash=null;newImage.GuidedTrueColor=!preserveDye;newImage.TextureAliases=[];
                }
                imageIds.Add(newImage.Id);
            }
            clone.GuidedImages=imageIds;return clone;
        }
        public void Commit(string note)
        {
            var manifest=Path.Combine(Folder,"project.json");
            if(Engine.Hash(manifest)!=originalManifestHash)throw new InvalidDataException("The project changed while the guided operation was running. Reload it and try again; no manifest edits were overwritten.");
            var backupRelative=RelativeFile("before-change.json");var backup=Engine.SafePath(Folder,backupRelative);File.Copy(manifest,backup);
            File.WriteAllText(NewFile("before-change.sha256"),Engine.Hash(backup));
            Project.GuidedUndoFile=backupRelative;Project.Notes.Add(note);var pending=NewFile("project.pending.json");JsonFiles.Write(pending,Project);
            File.WriteAllText(NewFile("after-change.sha256"),Engine.Hash(pending));File.Move(pending,manifest,true);
        }
    }

    private sealed record PreparedObj(string Text,List<string> Names,Dictionary<string,string> MaterialPngs,List<string> Warnings);
    private static PreparedObj PrepareObj(string path,GfxObj reference,ObjImportOptions options,string? explicitPng)
    {
        if(!File.Exists(path)||!Path.GetExtension(path).Equals(".obj",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a Wavefront .obj file.");
        if(new FileInfo(path).Length>32*1024*1024)throw new InvalidDataException("OBJ is larger than 32 MB. Reduce or split this rigid part before importing.");
        var numbers=new[]{options.Scale,options.RotationX,options.RotationY,options.RotationZ,options.OffsetX,options.OffsetY,options.OffsetZ};
        if(numbers.Any(n=>!float.IsFinite(n))||options.Scale<=0)throw new InvalidDataException("Scale must be positive; scale, rotations, and offsets must be finite numbers.");
        if(explicitPng!=null)PixelImage.LoadPng(explicitPng);
        var lines=File.ReadAllLines(path);var points=new List<Vector3>();var names=new List<string>();var slots=new Dictionary<string,int>();var warnings=new List<string>();var mtlFiles=new List<string>();
        var rotation=Matrix4x4.CreateRotationX(options.RotationX*MathF.PI/180)*Matrix4x4.CreateRotationY(options.RotationY*MathF.PI/180)*Matrix4x4.CreateRotationZ(options.RotationZ*MathF.PI/180);
        foreach(var line in lines)
        {
            var trimmed=line.Split('#')[0].Trim();var split=trimmed.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(split.Length==0)continue;
            if(split[0]=="v"){if(split.Length<4)throw new InvalidDataException("OBJ has an incomplete vertex.");points.Add(Vector3.Transform(new Vector3(N(split[1]),N(split[2]),N(split[3])),rotation));}
            if(split[0]=="usemtl"){var name=trimmed[6..].Trim();if(!slots.ContainsKey(name)){slots[name]=names.Count;names.Add(name);}}
            if(split[0]=="mtllib")mtlFiles.Add(trimmed[6..].Trim().Trim('"'));
        }
        if(points.Count==0)throw new InvalidDataException("OBJ has no vertex positions.");
        if(names.Count==0){names.Add("default");slots["default"]=0;}
        if(names.Count>256)throw new InvalidDataException("This rigid part has more than 256 materials. Combine materials or split it first.");
        var imported=Bounds(points);var target=Bounds(reference.VertexArray.Vertices.Values.Select(v=>v.Origin));
        float scale=options.Scale;var center=Vector3.Zero;var targetCenter=Vector3.Zero;
        if(options.FitToReference)
        {
            var from=imported.Max-imported.Min;var to=target.Max-target.Min;
            var ratios=new List<float>();for(int i=0;i<3;i++){float f=i==0?from.X:i==1?from.Y:from.Z,t=i==0?to.X:i==1?to.Y:to.Z;if(f>0.000001f&&t>0.000001f)ratios.Add(t/f);}
            if(ratios.Count==0)throw new InvalidDataException("The reference/imported part has no usable size for automatic fitting.");
            scale*=ratios.Min();center=(imported.Min+imported.Max)/2;targetCenter=(target.Min+target.Max)/2;
        }
        var offset=new Vector3(options.OffsetX,options.OffsetY,options.OffsetZ);var output=new StringBuilder("# Guided import: baked local AC coordinates; Z up.\n");int vertexIndex=0;
        output.AppendLine("usemtl ac_slot_0");
        foreach(var line in lines)
        {
            var trimmed=line.Split('#')[0].Trim();var split=trimmed.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);if(split.Length==0)continue;
            if(split[0]=="v"){var p=(points[vertexIndex++]-center)*scale+targetCenter+offset;output.AppendLine(FormattableString.Invariant($"v {p.X:R} {p.Y:R} {p.Z:R}"));}
            else if(split[0]=="vn"){var n=Vector3.TransformNormal(new Vector3(N(split[1]),N(split[2]),N(split[3])),rotation);if(n.LengthSquared()>1e-12)n=Vector3.Normalize(n);output.AppendLine(FormattableString.Invariant($"vn {n.X:R} {n.Y:R} {n.Z:R}"));}
            else if(split[0]=="usemtl")output.AppendLine($"usemtl ac_slot_{slots[trimmed[6..].Trim()]}");
            else if(split[0] is "f" or "vt")output.AppendLine(trimmed);
        }
        var images=new Dictionary<string,string>();
        if(options.UseMtlTextures&&explicitPng==null)
        foreach(var mtl in mtlFiles)
        {
            var mtlPath=RelatedPath(Path.GetDirectoryName(Path.GetFullPath(path))!,mtl);
            if(mtlPath==null||!File.Exists(mtlPath)){warnings.Add($"MTL file unavailable: {mtl}. Template material textures will be retained unless you choose a PNG.");continue;}
            string? current=null;
            foreach(var line in File.ReadLines(mtlPath))
            {
                var text=line.Split('#')[0].Trim();if(text.StartsWith("newmtl ",StringComparison.Ordinal))current=text[7..].Trim();
                if(current==null||!text.StartsWith("map_Kd ",StringComparison.Ordinal))continue;
                var asset=text[7..].Trim().Trim('"');var png=RelatedPath(Path.GetDirectoryName(mtlPath)!,asset);
                if(png==null||!File.Exists(png)||!Path.GetExtension(png).Equals(".png",StringComparison.OrdinalIgnoreCase)){warnings.Add($"Material {current}: map_Kd must point to an existing local PNG without MTL map options. Choose an explicit PNG if needed.");continue;}
                PixelImage.LoadPng(png);images[current]=png;
            }
        }
        return new(output.ToString(),names,images,warnings);
    }
    private static string? RelatedPath(string root,string relative)
    {
        if(Path.IsPathRooted(relative))return null;var full=Path.GetFullPath(Path.Combine(root,relative));
        return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?full:null;
    }
    private static PixelImage Resize(PixelImage source,int width,int height)
    {
        if(width<1||height<1||width>2048||height>2048)throw new InvalidDataException("Template texture dimensions must be 1–2048 pixels for guided imports.");
        if(width==source.Width&&height==source.Height)return new(width,height,(byte[])source.Bgra.Clone());
        var bytes=new byte[width*height*4];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            float sx=Math.Clamp((x+0.5f)*source.Width/width-0.5f,0,source.Width-1),sy=Math.Clamp((y+0.5f)*source.Height/height-0.5f,0,source.Height-1);
            int x0=(int)sx,y0=(int)sy,x1=Math.Min(x0+1,source.Width-1),y1=Math.Min(y0+1,source.Height-1);float fx=sx-x0,fy=sy-y0;
            int[] indices=[(y0*source.Width+x0)*4,(y0*source.Width+x1)*4,(y1*source.Width+x0)*4,(y1*source.Width+x1)*4];float[] weights=[(1-fx)*(1-fy),fx*(1-fy),(1-fx)*fy,fx*fy];
            float alpha=0;for(int i=0;i<4;i++)alpha+=source.Bgra[indices[i]+3]*weights[i];int dest=(y*width+x)*4;
            bytes[dest+3]=(byte)Math.Clamp((int)MathF.Round(alpha),0,255);
            for(int c=0;c<3;c++){float sum=0;for(int i=0;i<4;i++)sum+=source.Bgra[indices[i]+c]*source.Bgra[indices[i]+3]*weights[i];bytes[dest+c]=alpha>0?(byte)Math.Clamp((int)MathF.Round(sum/alpha),0,255):(byte)0;}
        }
        return new(width,height,bytes);
    }
    private static (Vector3 Min,Vector3 Max) Bounds(IEnumerable<Vector3> vertices)
    {
        var points=vertices.ToArray();if(points.Length==0)throw new InvalidDataException("Reference mesh has no vertices.");return(points.Aggregate(Vector3.Min),points.Aggregate(Vector3.Max));
    }
    private static float[] Size((Vector3 Min,Vector3 Max) b)=>[b.Max.X-b.Min.X,b.Max.Y-b.Min.Y,b.Max.Z-b.Min.Z];
    private static float N(string s){if(!float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var f)||!float.IsFinite(f))throw new InvalidDataException("OBJ contains an invalid coordinate.");return f;}
    private static uint Typed(string text,uint type,bool zero=false){uint id=JsonFiles.Id(text);if(id==0&&zero)return 0;if(id>>24!=type)throw new InvalidDataException($"Expected a type {type:X2} asset ID, got {id:X8}.");return id;}
    private static uint ImageId(string text){uint id=JsonFiles.Id(text);if(id>>24 is not (6 or 7))throw new InvalidDataException("Expected a render image ID (06/07xxxxxx).");return id;}
    private static T Clone<T>(DBObj obj)where T:DBObj,new(){var copy=new T();copy.Unpack(new DatBinReader(Engine.Pack(obj)));copy.Id=obj.Id;return copy;}
}

