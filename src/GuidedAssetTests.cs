using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;

namespace ACAssetTool;

public static class GuidedAssetTests
{
    public static IReadOnlyList<string> RunAliasRegression(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new alias-test folder.");Directory.CreateDirectory(folder);
        var results=new List<string>();using var engine=new Engine(source);
        var setup=engine.Dats.Portal.GetAllIdsOfType<Setup>().Select(id=>engine.Dats.Get<Setup>(id)).First(s=>s!.Parts.Count==1)!;
        var projectFolder=Path.Combine(folder,"project");var project=engine.Export(setup.Id,projectFolder);
        var imageRecord=project.Records.First(r=>r.TextureAliases.Count>0);var alias=imageRecord.TextureAliases[0];
        var painted=PixelImage.LoadPng(Engine.SafePath(projectFolder,alias.File));
        var original=(RenderSurface)engine.Read(JsonFiles.Id(imageRecord.Id));
        byte b=(byte)(painted.Bgra[0]^255),g=(byte)(painted.Bgra[1]^255),r=(byte)(painted.Bgra[2]^255),a=255;
        if(original.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
        {
            uint pal=JsonFiles.Id(alias.PaletteId);if(pal==0)pal=original.DefaultPaletteId;
            var color=engine.Dats.Get<Palette>(pal)!.Colors.First(c=>c.Blue!=painted.Bgra[0]||c.Green!=painted.Bgra[1]||c.Red!=painted.Bgra[2]||c.Alpha!=painted.Bgra[3]);
            b=color.Blue;g=color.Green;r=color.Red;a=color.Alpha;
        }
        for(int i=0;i<painted.Bgra.Length;i+=4){painted.Bgra[i]=b;painted.Bgra[i+1]=g;painted.Bgra[i+2]=r;painted.Bgra[i+3]=a;}painted.SavePng(Engine.SafePath(projectFolder,alias.File));
        var expected=(RenderSurface)engine.PreviewObjects(projectFolder)[JsonFiles.Id(imageRecord.Id)];
        Check(!expected.SourceData.SequenceEqual(original.SourceData),"Alias fixture changes actual indexed/color pixel data");
        var assigned=GuidedAssets.AssignExistingSetupPart(source,projectFolder,setup.Id,0,setup.Parts[0]);
        var after=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));
        var clonedImages=after.Records.Where(rec=>rec.Kind==nameof(RenderSurface)&&rec.SourceId==imageRecord.Id).ToArray();
        Check(clonedImages.Length>0&&clonedImages.All(rec=>rec.TextureAliases.Count>0),"Isolated cloned image retains material PNG aliases");
        Check(clonedImages.All(rec=>rec.TextureAliases.All(alias=>alias.File.StartsWith("guided/",StringComparison.Ordinal))),"Cloned aliases use private project paths");
        var staged=engine.PreviewObjects(projectFolder);
        Check(clonedImages.All(rec=>((RenderSurface)staged[JsonFiles.Id(rec.Id)]).SourceData.SequenceEqual(expected.SourceData)),"Alias-only paint survives isolated mesh/material preview");
        var map=engine.Build(projectFolder,Path.Combine(folder,"build"));
        using(var built=new Engine(Path.Combine(folder,"build")))Check(clonedImages.All(rec=>((RenderSurface)built.Read(JsonFiles.Id(map[rec.Id]))).SourceData.SequenceEqual(expected.SourceData)),"Alias-only paint survives isolated DAT publishing");

        var obj=Path.Combine(folder,"override.obj");File.WriteAllText(obj,"v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        var png=Path.Combine(folder,"override.png");Solid(png,16,16,0,0,255);
        var replaced=GuidedAssets.ReplaceSetupPart(source,projectFolder,setup.Id,0,obj,new ObjImportOptions(),png);
        var overridden=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));
        var mesh=overridden.Records.Single(rec=>rec.Id==replaced.NewModelId);
        var images=mesh.GuidedSurfaces!.Select(id=>overridden.Records.Single(rec=>rec.Id==id).Material!.TextureId)
            .SelectMany(id=>overridden.Records.Single(rec=>rec.Id==id).GuidedImages!).Distinct().Select(id=>overridden.Records.Single(rec=>rec.Id==id)).ToArray();
        Check(images.All(rec=>rec.TextureAliases.Count==0),"Explicit PNG override clears inherited painted aliases");
        var preview=engine.PreviewObjects(projectFolder);
        Check(images.All(rec=>preview[JsonFiles.Id(rec.Id)] is RenderSurface {Format:PixelFormat.PFID_A8R8G8B8} image&&image.SourceData[0]==0&&image.SourceData[1]==0&&image.SourceData[2]==255),"Explicit PNG override wins without alias conflicts");
        return results;

        void Check(bool passed,string message){if(!passed)throw new InvalidDataException("Alias regression failed: "+message);results.Add(message);Console.WriteLine("PASS: "+message);}
    }

    public static IReadOnlyList<string> Run(string source,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new guided-test folder.");Directory.CreateDirectory(folder);
        var results=new List<string>();using var engine=new Engine(source);
        var setup=engine.Dats.Portal.GetAllIdsOfType<Setup>().Select(id=>engine.Dats.Get<Setup>(id)).First(s=>s!.Parts.Count is >=2 and <=4)!;
        var mesh=engine.Dats.Portal.GetAllIdsOfType<GfxObj>().Select(id=>engine.Dats.Get<GfxObj>(id)).First(m=>m!.Surfaces.Count==1&&m.Polygons.Count>0)!;
        var projectFolder=Path.Combine(folder,"setup-project");var project=engine.Export([setup.Id,mesh.Id],projectFolder);
        var setupRecord=project.Records.Single(r=>JsonFiles.Id(r.Id)==setup.Id);
        setupRecord.Setup!.Parts[0]=JsonFiles.Hex(mesh.Id);setupRecord.Setup.Parts[1]=JsonFiles.Hex(mesh.Id);
        JsonFiles.Write(Path.Combine(projectFolder,"project.json"),project);
        var manifestBefore=Engine.Hash(Path.Combine(projectFolder,"project.json"));
        var meshRecord=project.Records.Single(r=>JsonFiles.Id(r.Id)==mesh.Id);var sourceObjHash=Engine.Hash(Engine.SafePath(projectFolder,meshRecord.Mesh!));
        Solid(Path.Combine(folder,"red.png"),32,32,0,0,255);Solid(Path.Combine(folder,"blue.png"),32,32,255,0,0);
        File.WriteAllText(Path.Combine(folder,"two.mtl"),"newmtl red\nmap_Kd red.png\nnewmtl blue\nmap_Kd blue.png\n");
        var obj=Path.Combine(folder,"two.obj");File.WriteAllText(obj,"mtllib two.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nusemtl red\nf 1 2 3\nusemtl blue\nf 1 4 2\n");
        var options=new ObjImportOptions {Scale=2,RotationZ=90,OffsetX=1};
        var preview=GuidedAssets.PreviewSetupPart(source,projectFolder,setup.Id,0,obj,options);
        Assert(preview.MaterialCount==2,"OBJ material names automatically map to two AC slots");
        Assert(preview.Mesh.VertexArray.Vertices.Values.Any(v=>Math.Abs(v.Origin.X-1)<0.0001f&&Math.Abs(v.Origin.Y-2)<0.0001f),"OBJ scale/rotation/offset are baked into vertices");
        var result=GuidedAssets.ReplaceSetupPart(source,projectFolder,setup.Id,0,obj,options);
        var after=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));
        var editedSetup=after.Records.Single(r=>JsonFiles.Id(r.Id)==setup.Id).Setup!;
        Assert(editedSetup.Parts[0]!=JsonFiles.Hex(mesh.Id)&&editedSetup.Parts[1]==JsonFiles.Hex(mesh.Id),"Replacing one shared setup part leaves the other slot unchanged");
        var stagedMesh=after.Records.Single(r=>r.Id==result.NewModelId);
        Assert(stagedMesh.GuidedSurfaces!.Count==2&&stagedMesh.GuidedSurfaces.Distinct().Count()==2,"Different imported materials receive isolated surface branches");
        var stagedImages=stagedMesh.GuidedSurfaces.Select(id=>after.Records.Single(r=>r.Id==id).Material!.TextureId)
            .Select(id=>after.Records.Single(r=>r.Id==id).GuidedImages![0]).ToArray();
        Assert(stagedImages.Distinct().Count()==2,"Two PNG materials based on one template retain independent image records");
        Assert(sourceObjHash==Engine.Hash(Engine.SafePath(projectFolder,meshRecord.Mesh!)),"Original shared OBJ file remains untouched");
        var built=Path.Combine(folder,"setup-build");var map=engine.Build(projectFolder,built);
        using(var verify=new Engine(built))
        {
            var builtSetup=(Setup)verify.Read(JsonFiles.Id(map[JsonFiles.Hex(setup.Id)]));
            Assert(builtSetup.Parts[0].DataId==JsonFiles.Id(map[result.NewModelId!])&&builtSetup.Parts[1].DataId==JsonFiles.Id(map[JsonFiles.Hex(mesh.Id)]),"Built DAT preserves selected-part isolation");
            var first=(RenderSurface)verify.Read(JsonFiles.Id(map[stagedImages[0]]));var second=(RenderSurface)verify.Read(JsonFiles.Id(map[stagedImages[1]]));
            Assert(first.Format==PixelFormat.PFID_A8R8G8B8&&second.Format==PixelFormat.PFID_A8R8G8B8&&first.SourceData[2]==255&&first.SourceData[0]==0&&second.SourceData[0]==255&&second.SourceData[2]==0,"Red and blue material PNGs remain distinct after DAT import");
        }
        GuidedAssets.UndoLastChange(projectFolder);
        Assert(manifestBefore==Engine.Hash(Path.Combine(projectFolder,"project.json")),"Guided undo restores the exact previous manifest bytes");
        GuidedAssets.AssignExistingSetupPart(source,projectFolder,setup.Id,0,mesh.Id);
        File.AppendAllText(Path.Combine(projectFolder,"project.json"),"\n");bool undoConflict=false;
        try{GuidedAssets.UndoLastChange(projectFolder);}catch(InvalidDataException){undoConflict=true;}
        Assert(undoConflict,"Undo refuses to overwrite subsequent manual project edits");

        uint clothingId=engine.Dats.Portal.GetAllIdsOfType<ClothingTable>().First();var clothingFolder=Path.Combine(folder,"clothing-project");engine.Export(clothingId,clothingFolder);
        var slots=GuidedAssets.GetClothingTextures(source,clothingFolder,clothingId);var selected=slots.First();
        var originalClothing=JsonFiles.Read<AssetProject>(Path.Combine(clothingFolder,"project.json"));var beforeClothingHash=Engine.Hash(Path.Combine(clothingFolder,"project.json"));
        var green=Path.Combine(folder,"green.png");Solid(green,37,19,0,255,0);
        var changed=GuidedAssets.ReplaceClothingTexture(source,clothingFolder,clothingId,JsonFiles.Id(selected.OldTextureId),green,false,JsonFiles.Id(selected.BodySetupId),selected.PartIndex,true);
        var changedSlots=GuidedAssets.GetClothingTextures(source,clothingFolder,clothingId);
        Assert(changed.ReplacedUses>0&&changedSlots.Where(s=>s.BodySetupId==selected.BodySetupId&&s.PartIndex==selected.PartIndex&&s.OldTextureId==selected.OldTextureId).All(s=>s.TextureId!=selected.TextureId),"Selected clothing substitution points to an isolated texture chain");
        Assert(slots.Where(s=>s.BodySetupId!=selected.BodySetupId||s.PartIndex!=selected.PartIndex).All(s=>changedSlots.Any(c=>c.BodySetupId==s.BodySetupId&&c.PartIndex==s.PartIndex&&c.OldTextureId==s.OldTextureId&&c.TextureId==s.TextureId)),"Other clothing body/part substitutions remain untouched");
        var changedProject=JsonFiles.Read<AssetProject>(Path.Combine(clothingFolder,"project.json"));
        var images=changedProject.Records.Where(r=>r.SourceId!=null&&r.Kind==nameof(RenderSurface)).ToArray();
        Assert(images.Length>0&&images.All(r=>!r.GuidedTrueColor),"Clothing imports preserve indexed/dye encoding by default");
        foreach(var image in images)
        {
            var original=(RenderSurface)engine.Read(JsonFiles.Id(image.SourceId!));var png=PixelImage.LoadPng(Engine.SafePath(clothingFolder,image.Texture!));
            Assert(png.Width==original.Width&&png.Height==original.Height,"Clothing PNG automatically resizes each resolution entry");
        }
        GuidedAssets.PreviewClothingTexture(source,clothingFolder,clothingId,JsonFiles.Id(selected.OldTextureId),green,true,null,selected.PartIndex,true);
        GuidedAssets.UndoLastChange(clothingFolder);
        Assert(beforeClothingHash==Engine.Hash(Path.Combine(clothingFolder,"project.json")),"Clothing workflow undo restores all substitution references");
        return results;

        void Assert(bool passed,string message){if(!passed)throw new InvalidDataException("Guided asset test failed: "+message);results.Add(message);Console.WriteLine("PASS: "+message);}
    }
    private static void Solid(string file,int width,int height,byte b,byte g,byte r)
    {
        var bytes=new byte[width*height*4];for(int i=0;i<bytes.Length;i+=4){bytes[i]=b;bytes[i+1]=g;bytes[i+2]=r;bytes[i+3]=255;}new PixelImage(width,height,bytes).SavePng(file);
    }
}
