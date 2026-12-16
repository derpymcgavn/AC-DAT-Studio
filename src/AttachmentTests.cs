using System.Numerics;
using DatReaderWriter;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class AttachmentTests
{
    public static IReadOnlyList<string> Run(string source,string folder,bool build=false)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new attachment-test folder.");Directory.CreateDirectory(folder);
        var passed=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidDataException("Attachment test failed: "+label);passed.Add(label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(InvalidDataException){rejected=true;}Check(rejected,label);}
        using var engine=new Engine(source);
        var target=engine.Dats.Get<Setup>(0x02000240u)??throw new InvalidDataException("Missing attachment setup fixture02000240.");
        var parent=engine.Dats.Get<GfxObj>(target.Parts[0])!;
        var accessory=engine.Dats.Get<GfxObj>(target.Parts[1])!;
        if(parent.Surfaces.Count==0||accessory.Surfaces.Count==0)throw new InvalidDataException("Attachment fixtures need material slots.");
        var existingFolder=Path.Combine(folder,"existing-asset-project");engine.Export(target.Id,existingFolder);
        var originalProject=JsonFiles.Read<AssetProject>(Path.Combine(existingFolder,"project.json"));
        var originalRig=System.Text.Json.JsonSerializer.Serialize(originalProject.Records.Single(r=>JsonFiles.Id(r.Id)==target.Id).Rig,JsonFiles.Options);
        var options=new ObjImportOptions {OffsetX=1.4f,OffsetZ=0.3f,UseMtlTextures=false};
        var preview=AttachmentAssets.PreviewAttachment(source,existingFolder,target.Id,0,null,options,existingAssetId:accessory.Id);
        Check(RenderPoints(parent).All(p=>Contains(preview.Mesh,p)),"Preview retains every parent drawing vertex");
        Check(RenderPoints(accessory).All(p=>Contains(preview.Mesh,p+new Vector3(1.4f,0,0.3f))),"Preview includes transformed source graphics-object geometry");
        var before=File.ReadAllText(Path.Combine(existingFolder,"project.json"));
        Reject(()=>AttachmentAssets.PreviewAttachment(source,existingFolder,target.Id,0,null,options,existingAssetId:target.Id,sourcePartIndex:target.Parts.Count),"Out-of-range source setup part is rejected");
        Check(before==File.ReadAllText(Path.Combine(existingFolder,"project.json")),"Invalid source selection leaves the project unchanged");
        var first=AttachmentAssets.Attach(source,existingFolder,target.Id,0,null,options,existingAssetId:accessory.Id);
        var staged=engine.PreviewObjects(existingFolder);var combinedSetup=(Setup)staged[target.Id];var combined=(GfxObj)staged[JsonFiles.Id(first.NewModelId!)];
        Check(combinedSetup.Parts.Count==target.Parts.Count,"Existing AC accessory does not add animation part slots");
        Check(RenderPoints(parent).All(p=>Contains(combined,p))&&RenderPoints(accessory).All(p=>Contains(combined,p+new Vector3(1.4f,0,0.3f))),"Applied AC accessory retains parent and transformed accessory geometry");
        Check(combinedSetup.Parts.Skip(1).Select(p=>p.DataId).SequenceEqual(target.Parts.Skip(1).Select(p=>p.DataId)),"Other animated part slots retain their original model bindings");
        var currentProject=JsonFiles.Read<AssetProject>(Path.Combine(existingFolder,"project.json"));
        Check(System.Text.Json.JsonSerializer.Serialize(currentProject.Records.Single(r=>JsonFiles.Id(r.Id)==target.Id).Rig,JsonFiles.Options)==originalRig,"Hierarchy, placements, attachments, and animation references remain unchanged");
        var normalized=Copy<Setup>(combinedSetup);normalized.Parts[0]=target.Parts[0];
        Check(Engine.Pack(normalized).SequenceEqual(Engine.Pack(target)),"Setup transforms, scales, collision, dimensions, and rig data remain byte-identical apart from the selected part ID");
        var combinedRecord=currentProject.Records.Single(r=>r.Id==first.NewModelId);
        var sourceSlots=EncounterSlots(accessory).ToArray();
        Check(combinedRecord.GuidedSurfaces!.Count==parent.Surfaces.Count+sourceSlots.Length,"Source AC material slots are compacted without dropping parent slots");
        for(int i=0;i<sourceSlots.Length;i++)
        {
            var clonedMaterial=currentProject.Records.Single(r=>r.Id==combinedRecord.GuidedSurfaces![parent.Surfaces.Count+i]);
            Check(JsonFiles.Id(clonedMaterial.SourceId??clonedMaterial.Id)==accessory.Surfaces[sourceSlots[i]].DataId,"AC accessory material encounter order maps back to its correct source surface");
        }
        Check(combinedRecord.GuidedSurfaces!.Distinct().Count()>=parent.Surfaces.Select(p=>p.DataId).Distinct().Count()+sourceSlots.Length,"Accessory materials are isolated from parent materials");

        // Existing setup attachments select mesh-local geometry, not the source rig pose.
        var secondOptions=new ObjImportOptions {OffsetY=1.1f,UseMtlTextures=false};
        var secondPreview=AttachmentAssets.PreviewAttachment(source,existingFolder,target.Id,0,null,secondOptions,existingAssetId:target.Id,sourcePartIndex:1);
        Check(RenderPoints(accessory).All(p=>Contains(secondPreview.Mesh,p+new Vector3(0,1.1f,0))),"A source setup part is extracted and transformed in mesh-local coordinates");
        var second=AttachmentAssets.Attach(source,existingFolder,target.Id,0,null,secondOptions,existingAssetId:target.Id,sourcePartIndex:1);
        var twice=engine.PreviewObjects(existingFolder);var twiceSetup=(Setup)twice[target.Id];var twiceMesh=(GfxObj)twice[JsonFiles.Id(second.NewModelId!)];
        Check(RenderPoints(combined).All(p=>Contains(twiceMesh,p)),"Attaching a second accessory preserves the first staged attachment");
        Check(twiceSetup.Parts.Count==target.Parts.Count,"A second accessory still uses the same animation part count");

        var objFolder=Path.Combine(folder,"obj-project");engine.Export(target.Id,objFolder);
        var inputFolder=Path.Combine(folder,"input");Directory.CreateDirectory(inputFolder);
        var red=Solid(255,20,40);var blue=Solid(30,70,255);red.SavePng(Path.Combine(inputFolder,"red.png"));blue.SavePng(Path.Combine(inputFolder,"blue.png"));
        File.WriteAllText(Path.Combine(inputFolder,"accessory.mtl"),"newmtl red\nmap_Kd red.png\nnewmtl blue\nmap_Kd blue.png\n");
        var objPath=Path.Combine(inputFolder,"accessory.obj");
        File.WriteAllText(objPath,"mtllib accessory.mtl\nv 0 0 0.3\nv -0.1 -0.1 0\nv 0.1 -0.1 0\nv 0 0.1 0\nvt 0.5 1\nvt 0 0\nvt 1 0\nvt 0.5 0.5\nusemtl red\nf 1/1 2/2 3/3\nf 1/1 3/3 4/4\nusemtl blue\nf 1/1 4/4 2/2\nf 2/2 4/4 3/3\n");
        var objOptions=new ObjImportOptions {OffsetX=1.8f,UseMtlTextures=true,UseTrueColorTextures=true};
        var objPreview=AttachmentAssets.PreviewAttachment(source,objFolder,target.Id,0,objPath,objOptions);
        Check(objPreview.MaterialCount==parent.Surfaces.Count+2,"OBJ preview appends two new material slots to all parent slots");
        var imported=AttachmentAssets.Attach(source,objFolder,target.Id,0,objPath,objOptions);
        var objState=engine.PreviewObjects(objFolder);var newSetup=(Setup)objState[target.Id];var newMesh=(GfxObj)objState[JsonFiles.Id(imported.NewModelId!)];
        Check(RenderPoints(parent).All(p=>Contains(newMesh,p)),"OBJ accessory import retains parent geometry");
        Check(Contains(newMesh,new Vector3(1.8f,0,0.3f)),"OBJ accessory transform is baked into the selected part's local geometry");
        Check(newSetup.Parts.Count==target.Parts.Count,"OBJ accessory import preserves animation part count");
        var materialIds=newMesh.Surfaces.Select(p=>p.DataId).ToArray();
        Check(!materialIds.Take(parent.Surfaces.Count).Intersect(materialIds.Skip(parent.Surfaces.Count)).Any(),"OBJ accessory material records do not share parent material IDs");
        for(int i=0;i<2;i++)
        {
            var material=(Surface)objState[materialIds[parent.Surfaces.Count+i]];
            var texture=(SurfaceTexture)objState[material.OrigTextureId];
            byte[] expected=i==0?[40,20,255,255]:[255,70,30,255];
            Check(texture.Textures.All(id=>objState[id] is RenderSurface image&&image.Format==PixelFormat.PFID_A8R8G8B8&&image.SourceData.Take(4).SequenceEqual(expected)),"Each OBJ accessory material retains its own PNG through every resolution entry");
        }
        if(build)
        {
            var built=Path.Combine(folder,"obj-build");var map=engine.Build(objFolder,built);
            using var verify=new DatCollection(built,DatAccessType.Read);var builtSetup=verify.Get<Setup>(JsonFiles.Id(map[JsonFiles.Hex(target.Id)]))!;
            var builtMesh=verify.Get<GfxObj>(builtSetup.Parts[0])!;
            Check(builtSetup.Parts.Count==target.Parts.Count&&Contains(builtMesh,new Vector3(1.8f,0,0.3f)),"Built DAT readback retains the combined accessory mesh and animation part count");
        }
        JsonFiles.Write(Path.Combine(folder,"attachment-test-results.json"),new {Passed=true,Checks=passed,DatBuildChecked=build,Limits="Rigid attachment uses an existing part slot. It does not create new bones, source setup placement bindings, or independent accessory physics."});
        return passed;
    }
    private static IEnumerable<Vector3> RenderPoints(GfxObj mesh)=>mesh.Polygons.Values.SelectMany(p=>p.VertexIds).Select(id=>mesh.VertexArray.Vertices[unchecked((ushort)id)].Origin).Distinct();
    private static bool Contains(GfxObj mesh,Vector3 point)=>mesh.VertexArray.Vertices.Values.Any(v=>Vector3.DistanceSquared(v.Origin,point)<0.00000001f);
    private static IEnumerable<int> EncounterSlots(GfxObj mesh)
    {
        var seen=new HashSet<int>();
        foreach(var polygon in mesh.Polygons.Values)
        {
            if(!polygon.Stippling.HasFlag(StipplingType.NoPos)&&seen.Add(polygon.PosSurface))yield return polygon.PosSurface;
            if(polygon.SidesType==CullMode.Clockwise&&!polygon.Stippling.HasFlag(StipplingType.NoNeg)&&seen.Add(polygon.NegSurface))yield return polygon.NegSurface;
        }
    }
    private static PixelImage Solid(byte r,byte g,byte b)
    {var data=new byte[4*4*4];for(int i=0;i<data.Length;i+=4){data[i]=b;data[i+1]=g;data[i+2]=r;data[i+3]=255;}return new(4,4,data);}
    private static T Copy<T>(DBObj source)where T:DBObj,new(){var value=new T();value.Unpack(new DatBinReader(Engine.Pack(source)));value.Id=source.Id;return value;}
}
