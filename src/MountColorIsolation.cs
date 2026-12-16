using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public bool MountPaletteIndependentMesh {get;set;}
    public MountColorIsolationEdit? MountColorIsolation {get;set;}
}

public sealed class MountColorIsolationEdit
{
    public int Version {get;set;}=1;
    public int RiderPartCount {get;set;}
    public List<string> PrefixParts {get;set;}=[];
    public List<float[]> PrefixScales {get;set;}=[];
    public List<string> SuffixParts {get;set;}=[];
    public string AuditFile {get;set;}="";
}

public sealed class MountColorIsolationReport
{
    public bool Changed {get;set;}
    public int SetupCount {get;set;}
    public int MeshCount {get;set;}
    public int SurfaceCount {get;set;}
    public int ImageCount {get;set;}
    public string AuditFile {get;set;}="";
}

/// <summary>Object-wide player palettes must never recolor a mount's indexed textures.</summary>
public static class MountColorIsolation
{
    public static MountColorIsolationReport Apply(string source,string projectFolder)=>GuidedAssets.IsolateMountColors(source,projectFolder);
    public static void ApplyRecordEdits(DBObj obj,AssetRecord record)
    {
        if(record.MountPaletteIndependentMesh)
        {
            if(obj is not GfxObj mesh)throw new InvalidDataException("Palette-independent mount mesh metadata has the wrong record type.");
            mesh.DIDDegrade=0; // Source degrade tables would select unisolated native meshes at a distance.
            mesh.Flags&=~GfxObjFlags.HasDIDDegrade;
        }
    }
}

public static partial class GuidedAssets
{
    internal static MountColorIsolationReport IsolateMountColors(string source,string projectFolder)
    {
        using var context=new Context(source,projectFolder);
        var original=context.Reader.PreviewObjects(context.Folder);
        var roots=context.Project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).ToArray();
        if(roots.Length==0)throw new InvalidDataException("The project has no generated mount setups.");
        var report=new MountColorIsolationReport {SetupCount=roots.Length};
        var meshCopies=new Dictionary<uint,string>();var surfaceCopies=new Dictionary<uint,string>();
        var audit=new List<object>();var updated=new List<(AssetRecord Record,int Prefix)>();
        string auditRelative="";

        T Read<T>(uint id)where T:DBObj=>original.TryGetValue(id,out var value)?value as T??throw new InvalidDataException($"Unexpected mount asset type {id:X8}."):context.Reader.Read(id) as T??throw new InvalidDataException($"Missing mount asset {id:X8}.");
        bool Safe(uint meshId)
        {
            var record=context.Require(meshId,nameof(GfxObj));if(record.MountHiddenMesh)return true;
            if(!record.MountPaletteIndependentMesh)return false;var mesh=Read<GfxObj>(meshId);if(mesh.DIDDegrade!=0)return false;
            foreach(var surfaceId in mesh.Surfaces)
            {
                var surface=Read<Surface>(surfaceId);if(surface.OrigPaletteId.DataId!=0)return false;
                if(surface.OrigTextureId.DataId==0)continue;
                foreach(var imageId in Read<SurfaceTexture>(surface.OrigTextureId).Textures)
                {var image=Read<RenderSurface>(imageId);if(image.Format!=PixelFormat.PFID_A8R8G8B8||image.DefaultPaletteId!=0)return false;}
            }
            return true;
        }
        string SurfaceCopy(uint id)
        {
            if(surfaceCopies.TryGetValue(id,out var cached))return cached;
            context.BeginIsolationScope();var surface=Read<Surface>(id);var copy=context.Duplicate(context.Ensure(id));
            copy.Material=new MaterialEdit {TextureId=JsonFiles.Hex(0),PaletteId=JsonFiles.Hex(0),Translucency=surface.Translucency,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse};
            if(surface.OrigTextureId.DataId!=0)
            {
                var texture=Read<SurfaceTexture>(surface.OrigTextureId);var textureCopy=context.Duplicate(context.Ensure(surface.OrigTextureId));var images=new List<string>();
                foreach(var imageId in texture.Textures)
                {
                    var image=Read<RenderSurface>(imageId);var imageCopy=context.Duplicate(context.Ensure(imageId));
                    uint palette=surface.OrigPaletteId.DataId!=0?surface.OrigPaletteId.DataId:image.DefaultPaletteId;
                    var paletteObject=palette!=0&&original.TryGetValue(palette,out var paletteValue)?paletteValue as Palette:null;
                    string relative=context.RelativeFile($"rgba-{JsonFiles.Id(imageCopy.Id):X8}.png"),file=Engine.SafePath(context.Folder,relative);
                    Textures.Export(image,context.Reader.Dats,file,palette,paletteObject);
                    if(surface.Type.HasFlag(SurfaceType.Base1ClipMap)&&image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
                    {
                        var pixels=PixelImage.LoadPng(file);bool changed=false;
                        for(int i=0;i<image.Width*image.Height;i++)
                        {
                            int index=image.Format==PixelFormat.PFID_P8?image.SourceData[i]:BitConverter.ToUInt16(image.SourceData,i*2);
                            if(index==0&&pixels.Bgra[i*4+3]!=0){pixels.Bgra[i*4+3]=0;changed=true;}
                        }
                        if(changed)pixels.SavePng(file);
                    }
                    var verified=new RenderSurface();Textures.Import(verified,file); // Reject unsupported dimensions before committing anything.
                    imageCopy.Texture=relative;imageCopy.TextureHash=null;imageCopy.GuidedTrueColor=true;imageCopy.GuidedPaletteId=JsonFiles.Hex(0);
                    imageCopy.TextureAliases=[]; // The private canonical PNG contains all staged alias edits and is authoritative.
                    images.Add(imageCopy.Id);report.ImageCount++;
                    audit.Add(new {SourceImage=JsonFiles.Hex(imageId),Image=imageCopy.Id,Surface=JsonFiles.Hex(id),Palette=JsonFiles.Hex(palette),Png=relative,verified.Width,verified.Height,Format=nameof(PixelFormat.PFID_A8R8G8B8)});
                }
                textureCopy.GuidedImages=images;copy.Material.TextureId=textureCopy.Id;
            }
            surfaceCopies[id]=copy.Id;report.SurfaceCount++;return copy.Id;
        }
        string MeshCopy(uint id)
        {
            if(Safe(id))return JsonFiles.Hex(id);if(meshCopies.TryGetValue(id,out var cached))return cached;
            context.BeginIsolationScope();var mesh=Read<GfxObj>(id);var copy=context.Duplicate(context.Require(id,nameof(GfxObj)));copy.MountPaletteIndependentMesh=true;
            copy.GuidedSurfaces=mesh.Surfaces.Select(s=>SurfaceCopy(s.DataId)).ToList();meshCopies[id]=copy.Id;report.MeshCount++;return copy.Id;
        }
        foreach(var root in roots)
        {
            int prefix=Read<Setup>(root.GeneratedTopology!.RiderSetupId).Parts.Count;var setup=Read<Setup>(JsonFiles.Id(root.Id));
            if(prefix<1||prefix>=setup.Parts.Count||root.Setup?.Parts.Count!=setup.Parts.Count)throw new InvalidDataException("The generated mount has an invalid rider prefix.");
            var suffix=setup.Parts.Skip(prefix).Select(p=>JsonFiles.Hex(p.DataId)).ToList();
            if(root.MountColorIsolation is {Version:1} marker&&marker.RiderPartCount==prefix&&marker.PrefixParts.Count==prefix&&marker.PrefixScales.Count==prefix&&marker.SuffixParts.SequenceEqual(suffix)&&setup.Parts.Skip(prefix).All(p=>Safe(p.DataId)))
            {if(report.AuditFile.Length==0)report.AuditFile=marker.AuditFile;continue;}
            for(int part=prefix;part<setup.Parts.Count;part++)root.Setup!.Parts[part]=MeshCopy(setup.Parts[part].DataId);
            updated.Add((root,prefix));
        }
        if(updated.Count==0)return report;
        auditRelative=context.RelativeFile("mount-color-isolation.json");
        foreach(var entry in updated)entry.Record.MountColorIsolation=new MountColorIsolationEdit {RiderPartCount=entry.Prefix,PrefixParts=entry.Record.Setup!.Parts.Take(entry.Prefix).ToList(),PrefixScales=entry.Record.Setup.DefaultScales.Take(entry.Prefix).Select(s=>s.ToArray()).ToList(),SuffixParts=entry.Record.Setup.Parts.Skip(entry.Prefix).ToList(),AuditFile=auditRelative};
        report.Changed=true;report.AuditFile=auditRelative;
        var proof=context.Project.Records.ToDictionary(r=>JsonFiles.Id(r.Id),r=>context.Read(r));
        foreach(var record in context.Project.Records)MountColorIsolation.ApplyRecordEdits(proof[JsonFiles.Id(record.Id)],record);
        MountAssets.ValidateProject(context.Project,proof,context.Reader);
        foreach(var entry in updated)
        foreach(uint meshId in entry.Record.Setup!.Parts.Skip(entry.Prefix).Select(JsonFiles.Id))
        {
            var mesh=(GfxObj)proof[meshId];if(context.Require(meshId).MountHiddenMesh)continue;
            if(mesh.DIDDegrade!=0)throw new InvalidDataException("A mount color isolation LOD remained active.");
            foreach(var materialId in mesh.Surfaces)
            {
                var material=(Surface)proof[materialId];if(material.OrigPaletteId.DataId!=0)throw new InvalidDataException("A mount material still has a palette override.");
                if(material.OrigTextureId.DataId==0)continue;
                foreach(var imageId in ((SurfaceTexture)proof[material.OrigTextureId]).Textures)
                {var image=(RenderSurface)proof[imageId];if(image.Format!=PixelFormat.PFID_A8R8G8B8||image.DefaultPaletteId!=0)throw new InvalidDataException("A mount image is not palette-independent RGBA.");}
            }
        }
        JsonFiles.Write(Engine.SafePath(context.Folder,auditRelative),new {Version=1,report.SetupCount,report.MeshCount,report.SurfaceCount,report.ImageCount,Images=audit,Note="Human prefix untouched; suffix palettes baked per material; source LOD disabled; private canonical PNGs include staged aliases."});
        context.Commit("Isolated mount suffix materials as RGBA so player skin, hair and clothing palettes cannot recolor them; source LOD is disabled on those private meshes.");
        return report;
    }
}
