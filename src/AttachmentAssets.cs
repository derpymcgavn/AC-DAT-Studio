using System.Globalization;
using System.Numerics;
using System.Text;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

/// <summary>Rigid accessories are baked into a private mesh for an existing animated part.</summary>
public static class AttachmentAssets
{
    public static GuidedObjPreview PreviewAttachment(string source,string projectFolder,uint setupId,int partIndex,string? objFile,ObjImportOptions options,string? texturePng=null,uint? existingAssetId=null,int sourcePartIndex=0)
        =>GuidedAssets.PreviewAttachmentCore(source,projectFolder,setupId,partIndex,objFile,options,texturePng,existingAssetId,sourcePartIndex);
    public static GuidedChangeResult Attach(string source,string projectFolder,uint setupId,int partIndex,string? objFile,ObjImportOptions options,string? texturePng=null,uint? existingAssetId=null,int sourcePartIndex=0)
        =>GuidedAssets.AttachCore(source,projectFolder,setupId,partIndex,objFile,options,texturePng,existingAssetId,sourcePartIndex);
}

public static partial class GuidedAssets
{
    private sealed record AttachmentPlan(AssetRecord ParentRecord,GfxObj Parent,GfxObj Accessory,PreparedObj Prepared,string Combined,GuidedObjPreview Preview);

    internal static GuidedObjPreview PreviewAttachmentCore(string source,string projectFolder,uint setupId,int partIndex,string? objFile,ObjImportOptions options,string? texturePng,uint? existingAssetId,int sourcePartIndex)
    {
        using var context=new Context(source,projectFolder);
        return PrepareAttachment(context,setupId,partIndex,objFile,options,texturePng,existingAssetId,sourcePartIndex).Preview;
    }

    internal static GuidedChangeResult AttachCore(string source,string projectFolder,uint setupId,int partIndex,string? objFile,ObjImportOptions options,string? texturePng,uint? existingAssetId,int sourcePartIndex)
    {
        using var context=new Context(source,projectFolder);
        var plan=PrepareAttachment(context,setupId,partIndex,objFile,options,texturePng,existingAssetId,sourcePartIndex);
        var cloned=context.Duplicate(plan.ParentRecord);var surfaces=new List<string>();
        foreach(var id in plan.Parent.Surfaces)
            surfaces.Add(context.CloneSurface(context.Ensure(id),null,true).Id);
        for(int i=0;i<plan.Prepared.Names.Count;i++)
        {
            context.BeginIsolationScope();
            var material=context.Ensure(plan.Accessory.Surfaces[Math.Min(i,plan.Accessory.Surfaces.Count-1)]);
            string? png=texturePng;if(png==null)plan.Prepared.MaterialPngs.TryGetValue(plan.Prepared.Names[i],out png);
            surfaces.Add(context.CloneSurface(material,png,!options.UseTrueColorTextures).Id);
        }
        cloned.GuidedSurfaces=surfaces;cloned.Mesh=context.RelativeFile($"{JsonFiles.Id(cloned.Id):X8}-accessory.obj");cloned.MeshHash=null;
        File.WriteAllText(Engine.SafePath(context.Folder,cloned.Mesh),plan.Combined,new UTF8Encoding(false));
        context.Require(setupId,nameof(Setup)).Setup!.Parts[partIndex]=cloned.Id;
        context.Commit($"Attached rigid accessory to setup {setupId:X8}, part {partIndex}, preserving part count and animation bindings.");
        return new GuidedChangeResult {Message=plan.Preview.Summary,NewModelId=cloned.Id,ReplacedUses=1,ChangedRecords=context.AddedIds,Warnings=plan.Preview.Warnings};
    }

    private static AttachmentPlan PrepareAttachment(Context context,uint setupId,int partIndex,string? objFile,ObjImportOptions options,string? texturePng,uint? existingAssetId,int sourcePartIndex)
    {
        if(string.IsNullOrWhiteSpace(objFile)==!existingAssetId.HasValue)throw new InvalidDataException("Choose either a Wavefront OBJ or an existing AC mesh/setup part as the accessory.");
        var setup=context.Require(setupId,nameof(Setup));var parts=setup.Setup?.Parts??throw new InvalidDataException("Export the target setup as an asset project first.");
        if(partIndex<0||partIndex>=parts.Count)throw new InvalidDataException("Choose an existing target part. Accessories move rigidly with that part.");
        var parentRecord=context.Require(JsonFiles.Id(parts[partIndex]),nameof(GfxObj));var parent=(GfxObj)context.Read(parentRecord);
        if(parent.Surfaces.Count==0)throw new InvalidDataException("The selected target part has no material template.");
        GfxObj accessory=parent;PreparedObj prepared;
        if(existingAssetId.HasValue)
        {
            var record=context.Ensure(existingAssetId.Value);
            if(record.Kind==nameof(Setup))
            {
                var sourceSetup=(Setup)context.Read(record);
                var sourceParts=record.Setup?.Parts.Select(JsonFiles.Id).ToArray()??sourceSetup.Parts.Select(p=>p.DataId).ToArray();
                if(sourcePartIndex<0||sourcePartIndex>=sourceParts.Length)throw new InvalidDataException($"Choose a source setup part from 0 to {sourceParts.Length-1}.");
                record=context.Ensure(sourceParts[sourcePartIndex]);
            }
            if(record.Kind!=nameof(GfxObj))throw new InvalidDataException("An accessory must be a graphics mesh (01) or a selected part from a setup (02).");
            accessory=(GfxObj)context.Read(record);
            if(accessory.Surfaces.Count==0)throw new InvalidDataException("The accessory mesh has no materials.");
            var exported=context.NewFile("accessory-source.obj");
            try{Meshes.Export(accessory,exported);prepared=PrepareObj(exported,parent,options,texturePng);}
            finally{if(File.Exists(exported))File.Delete(exported);}
            // PrepareObj assigns compact material slots in face encounter order. Bind them back to the source slots.
            var selected=prepared.Names.Select(name=>name.StartsWith("ac_slot_",StringComparison.Ordinal)&&int.TryParse(name[8..],out var slot)&&slot>=0&&slot<accessory.Surfaces.Count?accessory.Surfaces[slot]:throw new InvalidDataException("The source accessory has an invalid material slot.")).ToList();
            accessory=Clone<GfxObj>(accessory);accessory.Surfaces=selected;
        }
        else prepared=PrepareObj(objFile!,parent,options,texturePng);
        if(parent.Surfaces.Count+prepared.Names.Count>32767)throw new InvalidDataException("The combined part has too many materials.");
        var parentPath=context.NewFile("parent-geometry.obj");var accessoryPath=context.NewFile("accessory-geometry.obj");var combinedPath=context.NewFile("combined-preview.obj");
        GfxObj combined;string text;
        try
        {
            Meshes.Export(parent,parentPath);File.WriteAllText(accessoryPath,prepared.Text);
            var faces=Meshes.Parse(parentPath,parent.Surfaces.Count).Concat(Meshes.Parse(accessoryPath,prepared.Names.Count).Select(f=>f with {Material=checked((short)(f.Material+parent.Surfaces.Count))})).ToList();
            if(faces.Count>10000||faces.Sum(f=>f.Corners.Count)>32767)throw new InvalidDataException("The parent and accessory together exceed the import limit (10,000 triangles / 32,767 corners). Choose a simpler accessory or target part.");
            text=AttachmentObj(faces);File.WriteAllText(combinedPath,text);
            combined=Clone<GfxObj>(parent);combined.Surfaces=parent.Surfaces.Concat(Enumerable.Range(0,prepared.Names.Count).Select(i=>accessory.Surfaces[Math.Min(i,accessory.Surfaces.Count-1)])).ToList();
            Meshes.Import(combined,combinedPath);DatValidation.Validate(combined,parent);
        }
        finally{foreach(var path in new[]{parentPath,accessoryPath,combinedPath})if(File.Exists(path))File.Delete(path);}
        var warnings=prepared.Warnings.ToList();
        warnings.Add("The accessory follows the selected part rigidly. Setup part count, animation bindings and setup collision primitives are retained.");
        warnings.Add("The combined drawing mesh is rebuilt; original per-mesh physics is not retained. This does not add a movable bone or independent accessory physics.");
        warnings.Add("The quick preview uses one accessory texture on the combined mesh. Use Studio's Preview project after Apply to review the actual materials.");
        if(existingAssetId.HasValue)warnings.Add("Only the selected source part is attached, in its mesh-local coordinates; the source setup's rig and world placement are not copied.");
        PixelImage? image=texturePng!=null?PixelImage.LoadPng(texturePng):prepared.MaterialPngs.Count>0?PixelImage.LoadPng(prepared.MaterialPngs.Values.First()):null;
        var size=Size(Bounds(combined.VertexArray.Vertices.Values.Select(v=>v.Origin)));
        var preview=new GuidedObjPreview {Mesh=combined,TexturePreview=image,ReferenceSize=Size(Bounds(parent.VertexArray.Vertices.Values.Select(v=>v.Origin))),ImportedSize=size,MaterialCount=combined.Surfaces.Count,
            Summary=$"Attach accessory to setup {setupId:X8}, part {partIndex}, keeping the original part geometry. Combined result: {combined.VertexArray.Vertices.Count:N0} vertices, {combined.Polygons.Count:N0} polygons, {combined.Surfaces.Count} materials. The setup keeps its {parts.Count} animated part slots.",
            Warnings=warnings,ObjText=text,MaterialNames=prepared.Names,MaterialPngs=prepared.MaterialPngs};
        return new(parentRecord,parent,accessory,prepared,text,preview);
    }

    private static string AttachmentObj(IEnumerable<Meshes.Face> faces)
    {
        var output=new StringBuilder("# Rigid attachment: parent geometry plus transformed accessory; AC local coordinates, Z up.\n");int index=1;
        string F(float n)=>n.ToString("R",CultureInfo.InvariantCulture);
        foreach(var face in faces)
        {
            var ids=new List<int>();
            foreach(var c in face.Corners)
            {
                output.AppendLine($"v {F(c.Position.X)} {F(c.Position.Y)} {F(c.Position.Z)}");output.AppendLine($"vt {F(c.UV.X)} {F(1-c.UV.Y)}");output.AppendLine($"vn {F(c.Normal.X)} {F(c.Normal.Y)} {F(c.Normal.Z)}");ids.Add(index++);
            }
            output.AppendLine($"usemtl ac_slot_{face.Material}");output.AppendLine("f "+string.Join(" ",ids.Select(i=>$"{i}/{i}/{i}")));
        }
        return output.ToString();
    }
}
