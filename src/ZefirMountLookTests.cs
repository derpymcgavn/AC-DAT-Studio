using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ZefirMountLookTests
{
    public static IReadOnlyList<string> Catalog(string source,string legacyProject,string reportFile)=>GuidedAssets.VerifyZefirCatalog(source,legacyProject,reportFile);
    public static IReadOnlyList<string> Run(string source,string sourceProject,string reportFolder)=>GuidedAssets.VerifyZefirLooks(source,sourceProject,reportFolder);
}

public static partial class GuidedAssets
{
    internal static IReadOnlyList<string> VerifyZefirCatalog(string source,string legacyProject,string reportFile)
    {
        var checks=new List<string>();using var engine=new Engine(source);var catalog=ZefirNativeLookCatalog.Read();
        Check(catalog.Native.Count==1&&catalog.Looks.Count==9&&catalog.Native.Single().SourceWcid==2608&&catalog.Native.Single().Shade==0&&catalog.Native.Concat(catalog.Looks).All(l=>!l.IsTint&&l.PaletteId==0x040001B9&&l.Shade==0),"Ten actual Jibrit/classic/dark recipes use native zero shade fallback, without invented tints");
        foreach(var pair in catalog.SourceHashes.Where(p=>p.Key.StartsWith("native-zefir/",StringComparison.Ordinal)))
        {
            uint id=Convert.ToUInt32(pair.Key.Split('/')[1],16);byte[] raw;
            if(!engine.Dats.Portal.TryGetFileBytes(id,out raw!)&&!engine.Dats.HighRes.TryGetFileBytes(id,out raw!))throw new InvalidDataException("Missing Zefir provenance record.");
            Check(Convert.ToHexString(SHA256.HashData(raw))==pair.Value,$"{id:X8}: real palette/table/image provenance hash matches the source DAT");
        }
        var merged=NativeMountCatalog.Value;
        Check(merged.Native.Count==18&&merged.RecipeSources.Count==18,"Zefir adds one native creature family without replacing the original seventeen");
        var project=JsonFiles.Read<AssetProject>(Path.Combine(legacyProject,"project.json"));string before=Engine.Hash(Path.Combine(legacyProject,"project.json"));
        var roots=project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null&&r.MountLook!=null).ToArray();
        var golden=new HashSet<string>();var files=new Dictionary<string,string>();
        foreach(var root in roots)
        {
            var marker=root.MountLook!;var recipe=merged.Native.Concat(merged.Looks).Single(l=>l.BaseProfileKey==marker.BaseProfileKey&&l.Key==marker.Key);
            string expected=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("native-mount-colors-v1|"+JsonSerializer.Serialize(recipe,JsonFiles.Options)+"|"+JsonSerializer.Serialize(merged.RecipeSources[recipe.BaseProfileKey],JsonFiles.Options)+"|"+project.SourceHashes["client_portal.dat"])));
            if(marker.RecipeHash!=expected||!marker.SuffixParts.SequenceEqual(root.Setup!.Parts.Skip(MountAssets.RiderPartCount(root.GeneratedTopology!))))throw new InvalidDataException("A frozen existing mount look lost its complete recipe identity.");
            golden.Add(marker.BaseProfileKey+"/"+marker.Key+"/"+marker.RecipeHash);
            foreach(var item in marker.ImageHashes)if(files.TryGetValue(item.Key,out var prior)&&prior!=item.Value)throw new InvalidDataException("Inconsistent frozen image hash.");else files[item.Key]=item.Value;
        }
        Check(roots.Length==1428&&roots.Select(r=>r.MountLook!.BaseProfileKey).Distinct().Count()==17&&golden.Count==51,"All 1,428 frozen v0.12 roots retain their 51 exact stored native/recommended recipe hashes");
        Check(files.All(p=>Engine.Hash(Engine.SafePath(legacyProject,p.Key))==p.Value),"Existing complete-marker image files remain unchanged, preserving the old seventeen-family no-op contract");
        Check(Engine.Hash(Path.Combine(legacyProject,"project.json"))==before,"Legacy compatibility verification is read-only; the frozen manifest is untouched");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportFile))!);JsonFiles.Write(reportFile,new {Passed=true,ReadOnlyLegacyVerification=true,LegacyRoots=roots.Length,GoldenRecipeHashes=golden.Order().ToArray(),VerifiedImageFiles=files.Count,Checks=checks});return checks;
        void Check(bool value,string label){if(!value)throw new InvalidDataException(label);checks.Add(label);}
    }

    internal static IReadOnlyList<string> VerifyZefirLooks(string source,string sourceProject,string reportFolder)
    {
        if(Directory.Exists(reportFolder)||File.Exists(reportFolder))throw new IOException("Choose a new Zefir color verification folder.");
        string originalManifest=Engine.Hash(Path.Combine(sourceProject,"project.json"));var originalDats=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        string folder=Path.Combine(reportFolder,"project");Directory.CreateDirectory(folder);
        foreach(string file in Directory.EnumerateFiles(sourceProject,"*",SearchOption.AllDirectories))
        {string copy=Path.Combine(folder,Path.GetRelativePath(sourceProject,file));Directory.CreateDirectory(Path.GetDirectoryName(copy)!);File.Copy(file,copy);}
        var checks=new List<string>();var before=JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json"));
        var bases=before.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology is {SharedFromSetupId:null}).ToArray();
        Check(bases.Length>0&&bases.All(r=>r.GeneratedTopology!.BaseProfileKey=="zefir"&&r.GeneratedTopology.MountSetupId==0x0200049A),"Fixture contains only actual native Zefir base profiles");
        var animations=before.Records.Where(r=>r.Animation!=null||r.MotionTable!=null).ToDictionary(r=>r.Id,r=>JsonSerializer.Serialize(r,JsonFiles.Options));
        var frameFiles=before.Records.Where(r=>r.Animation?.FrameDocument!=null).ToDictionary(r=>r.Animation!.FrameDocument!,r=>Engine.Hash(Engine.SafePath(folder,r.Animation!.FrameDocument!)));
        var options=MountPaletteVariants.GetLooks(source,folder).Where(l=>l.BaseProfileKey=="zefir").ToArray();
        Check(options.Length==10&&options.All(l=>!l.IsTint)&&options.Any(l=>l.Key=="kilif")&&options.Any(l=>l.Key=="sufut"),"Guide exposes ten genuine native Zefir choices and the two recommended looks");
        var result=MountPaletteVariants.AddRecommended(source,folder);var after=JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json"));
        var roots=after.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).ToArray();
        Check(result.AddedSetups==2*bases.Length&&roots.Length==3*bases.Length,"Two real recommended looks per native body are added without extra clips");
        Check(after.Records.Where(r=>r.Animation!=null||r.MotionTable!=null).All(r=>animations.TryGetValue(r.Id,out var prior)&&prior==JsonSerializer.Serialize(r,JsonFiles.Options))&&frameFiles.All(p=>Engine.Hash(Engine.SafePath(folder,p.Key))==p.Value),"Every motion/animation descriptor and external frame document stays byte-equivalent");
        long compared=0;int transparent=0;
        using(var context=new Context(source,folder))
        {
            var cache=new Dictionary<uint,DBObj>();DBObj Read(uint id){if(!cache.TryGetValue(id,out var value))cache[id]=value=context.Read(context.Require(id));return value;}
            var recipes=ZefirNativeLookCatalog.Read().Native.Concat(ZefirNativeLookCatalog.Read().Looks).ToDictionary(l=>l.Key);
            foreach(var root in roots)
            {
                var basis=bases.Single(b=>b.Id==(root.GeneratedTopology!.SharedFromSetupId??root.Id));int prefix=MountAssets.RiderPartCount(root.GeneratedTopology!);
                Check(root.Setup!.Parts.Take(prefix).SequenceEqual(basis.Setup!.Parts.Take(prefix))&&root.Setup.DefaultScales.Take(prefix).Select(v=>JsonSerializer.Serialize(v)).SequenceEqual(basis.Setup.DefaultScales.Take(prefix).Select(v=>JsonSerializer.Serialize(v))),root.Id+": native CG rider mesh prefix and every scale remain unchanged");
                Check(root.Rig!.DefaultAnimation==basis.Rig!.DefaultAnimation&&root.Rig.DefaultMotionTable==basis.Rig.DefaultMotionTable&&root.Rig.DefaultScript==basis.Rig.DefaultScript,root.Id+": motion clips and native rider startup effects are shared");
                var recipe=recipes[root.MountLook!.Key];var clothing=(ClothingTable)context.Reader.Read(recipe.ClothingId);var colorMap=new Dictionary<int,ColorARGB>();
                foreach(var sub in clothing.ClothingSubPalEffects[recipe.PaletteTemplate].CloSubPalettes)
                {
                    var set=(PalSet)context.Reader.Read(sub.PaletteSet);var palette=(Palette)context.Reader.Read(set.Palettes[0]);
                    foreach(var range in sub.Ranges)for(uint i=range.Offset;i<range.Offset+range.NumColors&&i<palette.Colors.Count;i++)colorMap[(int)i]=palette.Colors[(int)i];
                }
                for(int part=prefix;part<root.Setup.Parts.Count;part++)
                {
                    var meshRecord=context.Require(JsonFiles.Id(root.Setup.Parts[part]));var mesh=(GfxObj)Read(JsonFiles.Id(meshRecord.Id));if(meshRecord.MountHiddenMesh)continue;
                    var native=(GfxObj)context.Reader.Read(JsonFiles.Id(meshRecord.SourceId??meshRecord.Id));
                    if(mesh.DIDDegrade!=0||mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade))throw new InvalidDataException("A Zefir look retained unsafe palette LOD fallback.");
                    for(int slot=0;slot<mesh.Surfaces.Count;slot++)
                    {
                        var material=(Surface)Read(mesh.Surfaces[slot]);var originalMaterial=(Surface)context.Reader.Read(native.Surfaces[slot]);
                        if(material.OrigPaletteId.DataId!=0)throw new InvalidDataException("A Zefir material retained an object-wide palette dependency.");
                        if(originalMaterial.OrigTextureId.DataId==0)continue;
                        uint textureId=originalMaterial.OrigTextureId;
                        if(clothing.ClothingBaseEffects.TryGetValue((QualifiedDataId<Setup>)0x0200049Au,out var body))foreach(var effect in body.CloObjectEffects.Where(e=>e.Index==part-prefix))foreach(var swap in effect.CloTextureEffects)if(swap.OldTexture==textureId)textureId=swap.NewTexture;
                        var originalTexture=(SurfaceTexture)context.Reader.Read(textureId);var texture=(SurfaceTexture)Read(material.OrigTextureId);
                        if(texture.Textures.Count!=originalTexture.Textures.Count)throw new InvalidDataException("A Zefir look lost an original mip/resolution.");
                        foreach(var pair in texture.Textures.Select((id,index)=>(id,index)))
                        {
                            var actual=(RenderSurface)Read(pair.id);var image=(RenderSurface)context.Reader.Read(originalTexture.Textures[pair.index]);
                            if(actual.Format!=PixelFormat.PFID_A8R8G8B8||actual.DefaultPaletteId!=0||context.Require(pair.id).TextureAliases.Count!=0||actual.Width!=image.Width||actual.Height!=image.Height)throw new InvalidDataException("A Zefir mip is not private same-size RGBA.");
                            if(image.Format is not(PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16))continue;
                            uint paletteId=image.DefaultPaletteId!=0?image.DefaultPaletteId:originalMaterial.OrigPaletteId.DataId!=0?originalMaterial.OrigPaletteId:recipe.PaletteId;var palette=(Palette)context.Reader.Read(paletteId);
                            for(int pixel=0;pixel<image.Width*image.Height;pixel++)
                            {
                                int index=image.Format==PixelFormat.PFID_P8?image.SourceData[pixel]:BitConverter.ToUInt16(image.SourceData,pixel*2);var color=colorMap.GetValueOrDefault(index,palette.Colors[index]);byte alpha=color.Alpha;
                                if(originalMaterial.Type.HasFlag(SurfaceType.Base1ClipMap)&&index<8){alpha=0;transparent++;}
                                int p=pixel*4;if(actual.SourceData[p]!=color.Blue||actual.SourceData[p+1]!=color.Green||actual.SourceData[p+2]!=color.Red||actual.SourceData[p+3]!=alpha)throw new InvalidDataException("Actual Zefir RGBA pixel differs from its native source palette recipe.");compared++;
                            }
                        }
                    }
                }
            }
            Check(compared>1000,$"Every indexed Zefir mip matches the real native palette recipe exactly ({compared:N0} pixels; {transparent:N0} clip-map keys)");
        }
        var visible=VerifyVisibleNativeMountLooks(source,folder,Path.Combine(reportFolder,"visible-rgb.json"));Check(visible.Count==2*bases.Length,"Both real recommended looks change actual drawn-material RGB for every supplied native body");
        using(var engine=new Engine(source))engine.PreviewObjects(folder);
        Check(true,"Complete staged setup/animation/native-effect validation accepts the Zefir appearance groups");
        string manifest=Path.Combine(folder,"project.json"),hash=Engine.Hash(manifest);int fileCount=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count(),dirCount=Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count();
        var repeat=MountPaletteVariants.AddRecommended(source,folder);Check(repeat.AddedSetups==0&&repeat.AddedImages==0&&Engine.Hash(manifest)==hash&&fileCount==Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()&&dirCount==Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count(),"Repeated recommended application is a complete no-op without empty folders");
        Check(Engine.Hash(Path.Combine(sourceProject,"project.json"))==originalManifest&&originalDats.All(p=>Engine.Hash(Path.Combine(source,p.Key))==p.Value),"The canonical fixture and all four original DATs remain unchanged");
        JsonFiles.Write(Path.Combine(reportFolder,"zefir-look-results.json"),new {Passed=true,NativeBodies=bases.Length,Profiles=roots.Length,ExactPalettePixels=compared,Checks=checks});return checks;
        void Check(bool value,string label){if(!value)throw new InvalidDataException(label);checks.Add(label);Console.WriteLine("PASS: "+label);}
    }
}
