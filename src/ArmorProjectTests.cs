using System.Buffers.Binary;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

/// <summary>Actual native project/export tests. The caller owns the single optional DAT build.</summary>
public static class ArmorProjectTests
{
    private static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException("Armor project test: "+reason);}
    private static T Copy<T>(T obj)where T:DBObj,new(){var c=new T();c.Unpack(new DatBinReader(Engine.Pack(obj)));return c;}
    public static object CreateNativeIntegration(Engine engine,string newTestFolder)
    {
        Need(!Directory.Exists(newTestFolder)&&!File.Exists(newTestFolder),"new test folder required");Directory.CreateDirectory(newTestFolder);var checks=new List<string>();
        void Check(bool ok,string name){Need(ok,name);checks.Add(name);}
        var donors=ArmorProjects.GetDonors(engine);Check(new[]{"Plate","Scalemail","Amuli","Celdon"}.All(f=>donors.Any(d=>d.Family==f)),"All four donor families resolve actual native CBE routes");
        var donor=donors.Single(d=>d.ClothingTableId==0x100001A1);Check(donor.SupportsAmuliPaletteAdapter,"Actual Amuli ordered eight-band preset is valid");
        var route=donor.Routes.Single(r=>r.SetupId==0x02000001);Check(route.Parts.Count>0&&route.Parts.All(p=>p.SurfaceIds.Length==p.EffectiveTextureIds.Length),"Each native donor part keeps its own effective materials");
        var doc=ArmorGeometry.Create(engine,route.SetupId);ArmorGeometry.ImportNativeExample(engine,doc,donor.ClothingTableId);
        string native=Path.Combine(newTestFolder,"native-project");var nativeExport=ArmorProjects.Export(engine,doc,native,donor.ClothingTableId);var nativeObjects=engine.PreviewObjects(native);
        Check(!nativeObjects.Values.Any(o=>o is Setup or Palette or PalSet),"Native example stages no player Setup or actor base/palette set");
        var ct=(ClothingTable)nativeObjects[nativeExport.ClothingTableId];var original=(ClothingTable)engine.Read(donor.ClothingTableId);var normalize=Copy(ct);normalize.Id=original.Id;normalize.ClothingBaseEffects=Copy(original).ClothingBaseEffects;
        Check(Engine.Pack(normalize).SequenceEqual(Engine.Pack(original)),"Entire native CSP group/order/icons and unexposed CT fields retained");
        Check(ct.ClothingBaseEffects.Count==1&&ct.ClothingBaseEffects.Keys.Single().DataId==route.SetupId,"Exactly the selected native player Setup is targeted");
        Check(ct.ClothingBaseEffects.Values.Single().CloObjectEffects.Select(p=>(int)p.Index).OrderBy(i=>i).SequenceEqual(nativeExport.ReplacedParts.OrderBy(i=>i)),"Exactly the assigned parts are replaced");
        var usedMaterial=ArmorGeometry.GetPartFaces(doc,nativeExport.ReplacedParts[0]).Select(f=>(int)f.Material).First();var material=doc.Materials.Single(m=>m.Index==usedMaterial);
        var preset=PaletteAdapter.LoadPreset(engine);var palette=PaletteAdapter.ResolvePalette(engine,preset,14,.5);byte[] bgra=new byte[16*16*4],mask=new byte[256];var band=preset.Bands[0];for(int i=0;i<256;i++){var c=palette.Colors[band.Offset+i%band.Count];bgra[i*4]=c.Blue;bgra[i*4+1]=c.Green;bgra[i*4+2]=c.Red;bgra[i*4+3]=255;mask[i]=1;}
        string png=Path.Combine(newTestFolder,"source.png"),regions=Path.Combine(newTestFolder,"mask.bin");new PixelImage(16,16,bgra).SavePng(png);File.WriteAllBytes(regions,mask);
        material.UseNativeTexture=false;material.NativeSurfaceId=0;material.NativeTextureId=0;material.TexturePath=png;material.TextureSHA256=Engine.Hash(png);
        string rgb=Path.Combine(newTestFolder,"rgb-project");var rgbExport=ArmorProjects.Export(engine,doc,rgb,donor.ClothingTableId);var rgbObjects=engine.PreviewObjects(rgb);
        Check(rgbObjects.Values.OfType<RenderSurface>().Any(i=>i.Width==16&&i.Height==16&&i.Format==PixelFormat.PFID_A8R8G8B8&&i.SourceData.SequenceEqual(bgra)),"Explicit custom PNG becomes exact full-resolution native truecolor");
        // Exercise underlay in the native build without an implicit hidden actor body.
        doc.PreserveBodyUnderlay=true;foreach(var p in doc.Parts)p.PreserveBodyUnderlay=true;
        var cache=PaletteAdapter.Convert(engine,preset,new PixelImage(16,16,bgra),mask,14,.5);byte[] originalIndices=(byte[])cache.Indices.Clone();
        string indexed=Path.Combine(newTestFolder,"indexed-project");var export=ArmorProjects.Export(engine,doc,indexed,donor.ClothingTableId,new(){PaletteByMaterial={{usedMaterial,new(){MaskPath=regions,Template=14,Shade=.5,Converted=cache}}}});var objects=engine.PreviewObjects(indexed);var project=JsonFiles.Read<AssetProject>(Path.Combine(indexed,"project.json"));var converted=project.Records.Single(r=>r.ArmorIndexedImage!=null);var edit=converted.ArmorIndexedImage!;var image=(RenderSurface)objects[JsonFiles.Id(converted.Id)];
        Check(image.Format==PixelFormat.PFID_INDEX16&&image.DefaultPaletteId==0x0400007E&&image.SourceData.Length==512,"Actor image uses retail INDEX16 with original actor palette identity");
        Check(image.SourceData.SequenceEqual(File.ReadAllBytes(Engine.SafePath(indexed,edit.Indices))),"Cached converted index plane is exported unchanged");
        string blue=Path.Combine(newTestFolder,"indexed-blue-project");ArmorProjects.Export(engine,doc,blue,donor.ClothingTableId,new(){PaletteByMaterial={{usedMaterial,new(){MaskPath=regions,Template=2,Shade=.75,Converted=cache}}}});var blueProject=JsonFiles.Read<AssetProject>(Path.Combine(blue,"project.json"));var blueRecord=blueProject.Records.Single(r=>r.ArmorIndexedImage!=null);var blueEdit=blueRecord.ArmorIndexedImage!;var blueImage=(RenderSurface)engine.PreviewObjects(blue)[JsonFiles.Id(blueRecord.Id)];
        Check(cache.Indices.SequenceEqual(originalIndices)&&blueImage.SourceData.SequenceEqual(image.SourceData),"Changing selected Pal/Shade exports the same cached INDEX16 without requantization");
        var selectedBlue=PaletteAdapter.Decode(originalIndices,16,16,PaletteAdapter.ResolvePalette(engine,preset,2,.75));var exportedBlue=PixelImage.LoadPng(Engine.SafePath(blue,blueEdit.PreviewPng));
        Check(exportedBlue.Bgra.SequenceEqual(selectedBlue.Bgra)&&!exportedBlue.Bgra.SequenceEqual(PixelImage.LoadPng(Engine.SafePath(indexed,edit.PreviewPng)).Bgra),"Selected palette preview pixels match the exported cached-index interpretation");
        Check(blueEdit.Template==2&&blueEdit.Shade==.75&&blueEdit.BasisTemplate==14&&blueEdit.BasisShade==.5,"Selected color and conversion basis remain distinct metadata");
        Check(Enumerable.Range(0,256).All(i=>BinaryPrimitives.ReadUInt16LittleEndian(image.SourceData.AsSpan(i*2,2))>=band.Offset),"Actual pixel indices use the high native Amuli band without byte truncation");
        Check(objects.Values.OfType<Surface>().Any(s=>s.OrigPaletteId==0x0400007E),"Indexed armor surface preserves the actor base palette match");
        Check(!objects.Values.Any(o=>o is Setup or Palette or PalSet),"Indexed actor armor never stages a private actor base or player Setup");
        var setup=(Setup)engine.Read(doc.SetupId);var first=export.ReplacedParts[0];var expectedUnderlay=ArmorProjects.NativeFaces((GfxObj)engine.Read(setup.Parts[first]));var effect=((ClothingTable)objects[export.ClothingTableId]).ClothingBaseEffects.Values.Single().CloObjectEffects.Single(p=>p.Index==first);var combined=(GfxObj)objects[effect.ModelId];
        Check(combined.Polygons.Count==expectedUnderlay.Count+ArmorGeometry.GetPartFaces(doc,first).Count,"Underlay includes actual native body faces plus fitted armor");
        string indexPath=Engine.SafePath(indexed,edit.Indices);byte[] bytes=File.ReadAllBytes(indexPath);File.WriteAllBytes(indexPath,bytes.Select((b,i)=>i==0?(byte)(b^1):b).ToArray());bool rejected=false;try{engine.PreviewObjects(indexed);}catch(InvalidDataException){rejected=true;}finally{File.WriteAllBytes(indexPath,bytes);}Check(rejected,"Mutated cached armor indices are rejected");
        var pin=doc.NativeRecordHashes.First();doc.NativeRecordHashes[pin.Key]=new string('0',64);rejected=false;try{ArmorProjects.Export(engine,doc,Path.Combine(newTestFolder,"wrong-source"),donor.ClothingTableId);}catch(InvalidDataException){rejected=true;}finally{doc.NativeRecordHashes[pin.Key]=pin.Value;}Check(rejected&&!Directory.Exists(Path.Combine(newTestFolder,"wrong-source")),"A mismatched native source is rejected before project creation");
        var report=new{Version=1,Passed=true,Count=checks.Count,Checks=checks,BuildProjectPath=indexed,NativeProjectPath=native,RgbProjectPath=rgb,SourceDatHashes=project.SourceHashes,SourceBasePaletteSHA256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Engine.Pack((Palette)engine.Read(0x0400007E)))),SourceDonorSHA256=donor.NativeTableSHA256,NativePaletteIdentityPreserved=true,NoDatBuildPerformed=true,ToolAssemblySHA256=Engine.Hash(typeof(ArmorProjects).Assembly.Location)};JsonFiles.Write(Path.Combine(newTestFolder,"project-integration.json"),report);return report;
    }

    public static object VerifyBuiltProject(Engine original,string projectFolder,string builtFolder)
    {
        var checks=new List<string>();void Check(bool ok,string name){Need(ok,name);checks.Add(name);}
        var map=JsonFiles.Read<Dictionary<string,string>>(Path.Combine(builtFolder,"id-map.json"));var project=JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json"));var staged=original.PreviewObjects(projectFolder);using var built=new Engine(builtFolder);uint root=JsonFiles.Id(map[project.RootId]);var actual=(ClothingTable)built.Read(root);var expected=(ClothingTable)staged[JsonFiles.Id(project.RootId)];
        Check(actual.ClothingBaseEffects.Count==1&&actual.ClothingBaseEffects.Keys.Single().DataId==expected.ClothingBaseEffects.Keys.Single().DataId,"Built CBE still targets the original player Setup key");
        var normalized=Copy(actual);normalized.Id=expected.Id;normalized.ClothingBaseEffects=Copy(expected).ClothingBaseEffects;Check(Engine.Pack(normalized).SequenceEqual(Engine.Pack(expected)),"Built CSP groups/ranges/PalSets/icons stay byte-exact native");
        foreach(var record in project.Records)
        {
            uint source=JsonFiles.Id(record.Id),destination=JsonFiles.Id(map[record.Id]);var obj=built.Read(destination);Check(obj.GetType()==staged[source].GetType(),$"Built typed record {destination:X8} resolves");
            if(obj is GfxObj mesh){Check(mesh.VertexArray.Vertices.Keys.Select(k=>(int)k).SequenceEqual(Enumerable.Range(0,mesh.VertexArray.Vertices.Count))&&mesh.Polygons.Keys.Select(k=>(int)k).SequenceEqual(Enumerable.Range(0,mesh.Polygons.Count)),"Built mesh packed vertex/polygon order is dense "+destination.ToString("X8"));Check(mesh.Polygons.Values.All(p=>p.VertexIds.All(v=>v>=0&&v<mesh.VertexArray.Vertices.Count)&&p.PosSurface>=0&&p.PosSurface<mesh.Surfaces.Count&&p.VertexIds.Select((v,i)=>p.PosUVIndices[i]<mesh.VertexArray.Vertices[(ushort)v].UVs.Count).All(x=>x)),"Built mesh has count-bounded native references "+destination.ToString("X8"));}
            if(record.ArmorIndexedImage is { } edit){var image=(RenderSurface)obj;Check(image.Format==PixelFormat.PFID_INDEX16&&image.DefaultPaletteId==0x0400007E&&image.SourceData.SequenceEqual(File.ReadAllBytes(Engine.SafePath(projectFolder,edit.Indices))),"Built native INDEX16 has the exact converted pixels and actor base ID");}
            if(obj is Surface sf)Check(sf.OrigPaletteId==0||sf.OrigPaletteId.DataId==((Surface)staged[source]).OrigPaletteId.DataId,"Built surface did not privately remap the actor palette identity");
        }
        Check(Engine.Pack((Palette)built.Read(0x0400007E)).SequenceEqual(Engine.Pack((Palette)original.Read(0x0400007E))),"Original actor base palette7E remains byte-exact");
        Check(Engine.Pack((ClothingTable)built.Read(0x100001A1)).SequenceEqual(Engine.Pack((ClothingTable)original.Read(0x100001A1))),"Original native Amuli donor remains byte-exact");
        Check(project.Records.All(r=>r.Kind!=nameof(Setup)&&r.Kind!=nameof(Palette)&&r.Kind!=nameof(PalSet)),"Build did not stage any player Setup or global actor palette resource");
        var report=new{Version=1,Passed=true,Count=checks.Count,Checks=checks,ProjectFolder=Path.GetFullPath(projectFolder),BuiltFolder=Path.GetFullPath(builtFolder),ToolAssemblySHA256=Engine.Hash(typeof(ArmorProjects).Assembly.Location),SourceHashes=project.SourceHashes,FinalHashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(builtFolder,n))),NoAdditionalBuildPerformed=true};JsonFiles.Write(Path.Combine(projectFolder,"armor-built-readback.json"),report);return report;
    }
}
