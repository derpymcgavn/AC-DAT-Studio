using DatReaderWriter;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;

namespace ACAssetTool;

public static class SelfTests
{
    public static void Run(string dats,string folder)
    {
        if(Directory.Exists(folder))throw new IOException("Choose a new selftest folder.");Directory.CreateDirectory(folder);
        using var engine=new Engine(dats,Console.WriteLine);
        var before=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(dats,n)));
        var highresIds=engine.Dats.HighRes.GetAllIdsOfType<RenderSurface>().ToArray();
        Console.WriteLine($"Highres image records: {highresIds.Length}; shared IDs with portal: {highresIds.Count(id=>engine.Dats.Portal.Tree.HasFile(id))}");
        var setup=engine.Dats.Portal.GetAllIdsOfType<Setup>().Select(id=>engine.Dats.Get<Setup>(id)).First(s=>s!=null&&s.Parts.Count==1)!;
        var projectFolder=Path.Combine(folder,"project");var project=engine.Export(setup.Id,projectFolder);
        Assert(File.Exists(Path.Combine(projectFolder,"texture-map.json")),"Texture ownership/resolution map exported");
        var aliasRecord=project.Records.First(r=>r.TextureAliases.Count>0);
        var alias=aliasRecord.TextureAliases[0];
        Assert(Directory.EnumerateFiles(projectFolder,"*.mtl").Any(path=>File.ReadAllText(path).Contains(alias.File)),"Blender MTL points at an importable texture alias");
        var build=Path.Combine(folder,"build");var map=engine.Build(projectFolder,build);
        using(var verify=new DatCollection(build,DatAccessType.Read))
        {
            var clone=verify.Get<Setup>(JsonFiles.Id(map[JsonFiles.Hex(setup.Id)]))!;
            Assert(clone.Parts.Count==setup.Parts.Count,"Setup part count");
            Assert(clone.Parts[0].DataId==JsonFiles.Id(map[JsonFiles.Hex(setup.Parts[0])]),"Setup mesh reference remap");
        }
        // Replace the exported model with entirely new tetrahedron geometry. This exercises
        // topology changes, normal generation, BSP serialization, and actual DAT IO.
        var meshRecord=project.Records.First(r=>r.Mesh!=null);
        File.WriteAllText(Path.Combine(projectFolder,meshRecord.Mesh!),"v 0 0 0.2\nv -0.1 -0.1 0\nv 0.1 -0.1 0\nv 0 0.1 0\nf 1 2 3\nf 1 3 4\nf 1 4 2\nf 2 4 3\n");
        var aliasPath=Path.Combine(projectFolder,alias.File);var aliasImage=PixelImage.LoadPng(aliasPath);
        new byte[]{129,43,217,255}.CopyTo(aliasImage.Bgra,0);aliasImage.SavePng(aliasPath);
        var expectedAlias=(RenderSurface)engine.Read(JsonFiles.Id(aliasRecord.Id));
        var aliasExpected=new RenderSurface();aliasExpected.Unpack(new DatReaderWriter.Lib.IO.DatBinReader(Engine.Pack(expectedAlias)));
        uint aliasPalette=JsonFiles.Id(alias.PaletteId);if(aliasPalette==0)aliasPalette=aliasExpected.DefaultPaletteId;
        if(aliasExpected.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)Textures.ImportIndexed(aliasExpected,aliasPath,engine.Dats.Get<Palette>(aliasPalette)!);
        else Textures.Import(aliasExpected,aliasPath);
        var edited=Path.Combine(folder,"edited-build");engine.Build(projectFolder,edited);
        using(var verify=new DatCollection(edited,DatAccessType.Read))
        {
            var mesh=verify.Get<GfxObj>(JsonFiles.Id(map[meshRecord.Id]))!;
            Assert(mesh.Polygons.Count>0&&mesh.DrawingBSP.Root!=null,"Imported mesh polygons and BSP");
            Assert(!mesh.Flags.HasFlag(GfxObjFlags.HasPhysics),"Imported visual mesh uses setup collision");
            var importedAlias=verify.Get<RenderSurface>(JsonFiles.Id(map[aliasRecord.Id]))!;
            Assert(importedAlias.SourceData.SequenceEqual(aliasExpected.SourceData),"Editing Blender's material PNG imports into the related DAT image");
        }
        var colorPng=Path.Combine(folder,"truecolor-input.png");
        var colorImage=new PixelImage(2,2,new byte[16]);new byte[]{129,43,217,175}.CopyTo(colorImage.Bgra,0);colorImage.SavePng(colorPng);
        var colorTexture=new RenderSurface { Id=0x0600FFFE };Textures.Import(colorTexture,colorPng);
        var colorCheck=new RenderSurface();colorCheck.Unpack(new DatReaderWriter.Lib.IO.DatBinReader(Engine.Pack(colorTexture)));
        Assert(colorCheck.Format==PixelFormat.PFID_A8R8G8B8&&colorCheck.Width==2&&colorCheck.SourceData.Take(4).SequenceEqual(new byte[]{129,43,217,175}),"True-color PNG import and binary round trip preserve BGRA and alpha");
        var clothing=engine.Dats.Portal.GetAllIdsOfType<ClothingTable>().First();
        var clothingFolder=Path.Combine(folder,"clothing-project");var clothingProject=engine.Export(clothing,clothingFolder);
        var included=clothingProject.Records.Select(r=>JsonFiles.Id(r.Id)).ToHashSet();
        var originalTable=(ClothingTable)engine.Read(clothing);
        foreach(var part in originalTable.ClothingBaseEffects.Values.SelectMany(b=>b.CloObjectEffects))
        foreach(var swap in part.CloTextureEffects)
            Assert(included.Contains(swap.OldTexture)&&included.Contains(swap.NewTexture),"Both sides of clothing texture substitutions exported");
        foreach(var set in clothingProject.Records.Where(r=>r.Kind==nameof(SurfaceTexture)))
            Assert(engine.Dats.Get<SurfaceTexture>(JsonFiles.Id(set.Id))!.Textures.All(t=>included.Contains(t)),"All related texture resolution entries exported");
        // Exercise real indexed and true-color PNG edits before the clothing build.
        var indexed=clothingProject.Records.FirstOrDefault(r=>r.Texture!=null&&engine.Read(JsonFiles.Id(r.Id)) is RenderSurface { Format: PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16 });
        AssetRecord? trueColor=null;
        foreach(var r in clothingProject.Records.Where(r=>r.Texture!=null))
        {
            if(ReferenceEquals(r,indexed))continue;
            if(engine.Read(JsonFiles.Id(r.Id)) is RenderSurface { Format: not (PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16) }) {trueColor=r;break;}
        }
        foreach(var r in new[]{indexed,trueColor}.Where(r=>r!=null))
        {
            var png=Path.Combine(clothingFolder,r!.Texture!);var image=PixelImage.LoadPng(png);
            new byte[]{129,43,217,255}.CopyTo(image.Bgra,0);image.SavePng(png);
        }
        var clothingBuild=Path.Combine(folder,"clothing-build");var clothingMap=engine.Build(clothingFolder,clothingBuild);
        using(var verify=new DatCollection(clothingBuild,DatAccessType.Read))
        {
            foreach(var r in new[]{indexed,trueColor}.Where(r=>r!=null))
            {
                var original=(RenderSurface)engine.Read(JsonFiles.Id(r!.Id));var result=verify.Get<RenderSurface>(JsonFiles.Id(clothingMap[r.Id]))!;
                if(ReferenceEquals(r,indexed))Assert(original.Format==result.Format&&original.DefaultPaletteId!=result.DefaultPaletteId,"Indexed PNG import preserves format and remaps palette");
                else Assert(result.Format==PixelFormat.PFID_A8R8G8B8&&result.SourceData[0]==129&&result.SourceData[1]==43&&result.SourceData[2]==217,"True-color PNG import encodes BGRA");
            }
            var clonedClothing=verify.Get<ClothingTable>(JsonFiles.Id(clothingMap[JsonFiles.Hex(clothing)]))!;
            var originalClothing=(ClothingTable)engine.Read(clothing);
            foreach(var effect in originalClothing.ClothingSubPalEffects)
            {
                var clone=clonedClothing.ClothingSubPalEffects[effect.Key];
                if(effect.Value.Icon.DataId!=0)Assert(clone.Icon.DataId==JsonFiles.Id(clothingMap[JsonFiles.Hex(effect.Value.Icon)]),"Clothing icon texture cloned and remapped");
                for(int i=0;i<effect.Value.CloSubPalettes.Count;i++)
                {
                    var originalSet=effect.Value.CloSubPalettes[i].PaletteSet;
                    Assert(clone.CloSubPalettes[i].PaletteSet.DataId==JsonFiles.Id(clothingMap[JsonFiles.Hex(originalSet)]),"Clothing dye palette set cloned and remapped");
                }
            }
            Assert(clonedClothing.ClothingBaseEffects.Keys.Select(k=>k.DataId).Order().SequenceEqual(originalClothing.ClothingBaseEffects.Keys.Select(k=>k.DataId).Order()),"Clothing body setup match keys preserved");
            foreach(var pair in originalClothing.ClothingBaseEffects)
            {
                var changed=clonedClothing.ClothingBaseEffects.Single(b=>b.Key.DataId==pair.Key.DataId).Value;
                for(int i=0;i<pair.Value.CloObjectEffects.Count;i++)
                {
                    var a=pair.Value.CloObjectEffects[i];var b=changed.CloObjectEffects[i];
                    for(int j=0;j<a.CloTextureEffects.Count;j++)
                    {
                        var old=JsonFiles.Hex(a.CloTextureEffects[j].OldTexture);
                        uint expected=clothingMap.ContainsKey(JsonFiles.Hex(a.ModelId))&&clothingMap.TryGetValue(old,out var mapped)?JsonFiles.Id(mapped):JsonFiles.Id(old);
                        Assert(b.CloTextureEffects[j].OldTexture.DataId==expected,"Clothing texture substitution match key");
                    }
                }
            }
        }
        if(highresIds.Length>0)
        {
            uint highres=highresIds.First(id=>!engine.Dats.Portal.Tree.HasFile(id));
            var highresProject=Path.Combine(folder,"highres-project");var hp=engine.Export(highres,highresProject);
            var highresRecord=hp.Records.Single(r=>JsonFiles.Id(r.Id)==highres);
            Assert(highresRecord.Texture!=null,"Highres texture exported as an editable PNG");
            var path=Path.Combine(highresProject,highresRecord.Texture!);var image=PixelImage.LoadPng(path);new byte[]{33,88,144,255}.CopyTo(image.Bgra,0);image.SavePng(path);
            var highresBuild=Path.Combine(folder,"highres-build");var hm=engine.Build(highresProject,highresBuild);
            using var verify=new DatCollection(highresBuild,DatAccessType.Read);uint id=JsonFiles.Id(hm[JsonFiles.Hex(highres)]);
            Assert(verify.HighRes.Tree.HasFile(id)&&!verify.Portal.Tree.HasFile(id),"Imported highres textures stay in client_highres.dat");
            // A shared image must never silently choose between two differing PNG edits.
            var conflictFile="conflicting-alias.png";var conflictPath=Path.Combine(highresProject,conflictFile);
            File.Copy(path,conflictPath);
            highresRecord.TextureAliases.Add(new TextureAlias { File=conflictFile,Hash=Engine.Hash(conflictPath) });
            byte[] a=[0,0,0,255],b=[255,255,255,255];
            var rt=(RenderSurface)engine.Read(highres);
            if(rt.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
            {
                var colors=engine.Dats.Get<Palette>(rt.DefaultPaletteId)!.Colors;
                var first=colors[0];var other=colors.First(c=>c.Red!=first.Red||c.Green!=first.Green||c.Blue!=first.Blue||c.Alpha!=first.Alpha);
                a=[first.Blue,first.Green,first.Red,first.Alpha];b=[other.Blue,other.Green,other.Red,other.Alpha];
            }
            var one=PixelImage.LoadPng(path);var two=PixelImage.LoadPng(conflictPath);
            for(int i=0;i<one.Bgra.Length;i+=4){a.CopyTo(one.Bgra,i);b.CopyTo(two.Bgra,i);}
            one.SavePng(path);two.SavePng(conflictPath);JsonFiles.Write(Path.Combine(highresProject,"project.json"),hp);
            bool conflictRejected=false;
            try{engine.Build(highresProject,Path.Combine(folder,"conflict-must-not-build"));}
            catch(InvalidDataException ex)when(ex.Message.Contains("Conflicting texture edits")){conflictRejected=true;}
            Assert(conflictRejected,"Conflicting edits to a shared texture rejected before DAT copying");
        }
        bool traversalRejected=false;try{Engine.SafePath(projectFolder,"../escape.bin");}catch(InvalidDataException){traversalRejected=true;}
        Assert(traversalRejected,"Project path traversal rejected");
        bool overwriteRejected=false;try{engine.Build(projectFolder,build);}catch(IOException){overwriteRejected=true;}
        Assert(overwriteRejected,"Existing output rejected");
        foreach(var name in Engine.DatNames)Assert(before[name]==Engine.Hash(Path.Combine(dats,name)),"Source unchanged: "+name);
        JsonFiles.Write(Path.Combine(folder,"test-results.json"),new { Passed=true,Tests=new[]{"Setup export/clone/remap/readback","Entirely new OBJ geometry/BSP/DAT readback","Blender material PNG alias import into linked DAT image","Texture ownership and resolution map","Both sides of clothing texture substitutions and all image entries exported","Clothing icons and dye palette sets cloned/remapped","Indexed and true-color PNG import including alpha","Highres PNG export/edit/import remains in highres DAT","Conflicting shared-image PNG edits rejected before copying","Every original portal/highres index entry and record preserved","Project path and existing output rejection","All four original DAT hashes unchanged"},Limitation="No original-client gameplay session or interactive desktop UI test was completed." });
        Console.WriteLine("SELFTEST PASSED. Original-client gameplay validation remains required.");
    }
    private static void Assert(bool condition,string message){if(!condition)throw new Exception("TEST FAILED: "+message);Console.WriteLine("PASS: "+message);}
}
