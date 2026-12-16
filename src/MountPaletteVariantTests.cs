using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class MountPaletteVariantTests
{
    public static IReadOnlyList<string> Run(string source,string sourceProject,string reportFolder)=>GuidedAssets.VerifyNativeMountLooks(source,sourceProject,reportFolder);
    public static IReadOnlyList<string> VerifyVisible(string source,string projectFolder,string reportFile)=>GuidedAssets.VerifyVisibleNativeMountLooks(source,projectFolder,reportFile);
    public static IReadOnlyList<string> RunRiderBody(string source,string sourceProject,string reportFolder)=>GuidedAssets.VerifyRiderBodyMountLooks(source,sourceProject,reportFolder);
}

public static partial class GuidedAssets
{
    internal static IReadOnlyList<string> VerifyRiderBodyMountLooks(string source,string sourceProject,string reportFolder)
    {
        if(Directory.Exists(reportFolder)||File.Exists(reportFolder))throw new IOException("Choose a new rider-color verification folder.");
        Directory.CreateDirectory(reportFolder);string folder=Path.Combine(reportFolder,"project");Directory.CreateDirectory(folder);var checks=new List<string>();
        string originalHash=Engine.Hash(Path.Combine(sourceProject,"project.json"));
        foreach(string file in Directory.EnumerateFiles(sourceProject,"*",SearchOption.AllDirectories))
        {string target=Path.Combine(folder,Path.GetRelativePath(sourceProject,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
        var before=JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json"));var basis=before.Records.Single(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology?.SharedFromSetupId==null&&r.GeneratedTopology?.BaseProfileKey=="gromnie");
        var identity=basis.GeneratedTopology!;int prefix=MountAssets.RiderPartCount(identity);string script=basis.Rig!.DefaultScript;
        var animationValues=before.Records.Where(r=>r.Animation!=null).ToDictionary(r=>r.Id,r=>JsonSerializer.Serialize(r.Animation,JsonFiles.Options));
        var frameFiles=before.Records.Where(r=>r.Animation?.FrameDocument!=null).ToDictionary(r=>r.Animation!.FrameDocument!,r=>Engine.Hash(Engine.SafePath(folder,r.Animation!.FrameDocument!)));
        var result=MountPaletteVariants.Add(source,folder,"gromnie","rust");var after=JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json"));var appearance=after.Records.Single(r=>r.Id==result.SelectedSetupId);
        Check(result.AddedSetups==1,"One source body adds one exact-body color setup");
        Check(appearance.GeneratedTopology!.RiderSetupId==identity.RiderSetupId&&appearance.GeneratedTopology.RiderKey==identity.RiderKey&&appearance.GeneratedTopology.NativeRiderScale==identity.NativeRiderScale&&MountAssets.RiderPartCount(appearance.GeneratedTopology)==prefix,"Native rider identity, percentage scale and explicit prefix remain unchanged");
        Check(appearance.Setup!.Parts.Take(prefix).SequenceEqual(basis.Setup!.Parts.Take(prefix)),"Every native rider mesh slot stays unchanged");
        Check(appearance.GeneratedTopology.CommandKey=="gromnie-rust"&&appearance.GeneratedTopology.SharedFromSetupId==basis.Id,"Common mount command selects the exact body-specific setup");
        Check(appearance.Rig!.DefaultMotionTable==basis.Rig.DefaultMotionTable&&appearance.Rig.DefaultAnimation==basis.Rig.DefaultAnimation&&appearance.Rig.DefaultScript==script,"Motion bindings and source-proven native startup effects are shared without duplication");
        Check(after.Records.Count(r=>r.Animation!=null)==animationValues.Count&&after.Records.Where(r=>r.Animation!=null).All(r=>animationValues[r.Id]==JsonSerializer.Serialize(r.Animation,JsonFiles.Options))&&frameFiles.All(p=>Engine.Hash(Engine.SafePath(folder,p.Key))==p.Value),"Inline/external animation descriptors and every frame sidecar remain byte-equivalent");
        Check(RiderStartupEffects.IsRiderStartupOnly(appearance,after),"The shared startup script remains native-body-only");
        string manifest=Path.Combine(folder,"project.json"),appliedHash=Engine.Hash(manifest);int fileCount=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count(),dirCount=Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count();
        var repeat=MountPaletteVariants.Add(source,folder,"gromnie","rust");Check(repeat.AddedSetups==0&&Engine.Hash(manifest)==appliedHash&&Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()==fileCount&&Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count()==dirCount,"Native-body color reapplication is fully idempotent");
        var visible=VerifyVisibleNativeMountLooks(source,folder,Path.Combine(reportFolder,"visible.json"));Check(visible.Count>0,"Actual nonhuman suffix materials visibly change RGB");
        ParticleAttachments.Attach(source,folder,JsonFiles.Id(basis.Id),new() {EmitterId=0x32000004,PartIndex=0});string withUserFx=Engine.Hash(manifest);fileCount=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count();
        try{MountPaletteVariants.Add(source,folder,"gromnie","ebon");throw new InvalidOperationException("Expected a custom-effect ownership rejection.");}catch(InvalidDataException){Check(true,"Color cloning rejects custom user effects while retaining the native startup baseline");}
        Check(Engine.Hash(manifest)==withUserFx&&Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()==fileCount,"Rejected custom-effect clone leaves manifest/files unchanged");
        Check(Engine.Hash(Path.Combine(sourceProject,"project.json"))==originalHash,"The source body project remains byte-for-byte unchanged");
        JsonFiles.Write(Path.Combine(reportFolder,"rider-color-results.json"),new {Passed=true,identity.RiderKey,identity.RiderName,identity.RiderSetupId,identity.NativeRiderScale,Prefix=prefix,NativeStartup=script,Checks=checks});return checks;
        void Check(bool passed,string message){if(!passed)throw new InvalidDataException("Rider color regression: "+message);checks.Add(message);Console.WriteLine("PASS: "+message);}
    }

    internal static IReadOnlyList<string> VerifyVisibleNativeMountLooks(string source,string folder,string reportFile)
    {
        using var context=new Context(source,folder);var checks=new List<string>();var proof=new Dictionary<uint,DBObj>();var statistics=new List<object>();
        DBObj Read(uint id){if(!proof.TryGetValue(id,out var obj)){obj=context.Read(context.Require(id));proof[id]=obj;}return obj;}
        bool Different(Surface a,Surface b)
        {
            if(a.OrigTextureId.DataId==0||b.OrigTextureId.DataId==0)return a.OrigTextureId.DataId!=b.OrigTextureId.DataId||a.ColorValue.Red!=b.ColorValue.Red||a.ColorValue.Green!=b.ColorValue.Green||a.ColorValue.Blue!=b.ColorValue.Blue;
            var ta=(SurfaceTexture)Read(a.OrigTextureId);var tb=(SurfaceTexture)Read(b.OrigTextureId);var ia=(RenderSurface)Read(ta.Textures[0]);var ib=(RenderSurface)Read(tb.Textures[0]);
            var baseImage=ib.Width==ia.Width&&ib.Height==ia.Height?new PixelImage(ib.Width,ib.Height,ib.SourceData):Resize(new(ib.Width,ib.Height,ib.SourceData),ia.Width,ia.Height);
            for(int i=0;i<ia.SourceData.Length;i+=4)if(ia.SourceData[i+3]>0&&baseImage.Bgra[i+3]>0&&(ia.SourceData[i]!=baseImage.Bgra[i]||ia.SourceData[i+1]!=baseImage.Bgra[i+1]||ia.SourceData[i+2]!=baseImage.Bgra[i+2]))return true;
            return false;
        }
        foreach(var root in context.Project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology?.SharedFromSetupId!=null))
        {
            var setup=(Setup)Read(JsonFiles.Id(root.Id));var basis=(Setup)Read(JsonFiles.Id(root.GeneratedTopology!.SharedFromSetupId!));bool different=false;int images=0,solids=0;
            int prefix=MountAssets.RiderPartCount(root.GeneratedTopology);
            for(int part=prefix;part<setup.Parts.Count;part++)
            {
                var mesh=(GfxObj)Read(setup.Parts[part]);var baseMesh=(GfxObj)Read(basis.Parts[part]);
                var slots=mesh.Polygons.Values.Where(p=>p.VertexIds.Count>=3).SelectMany(p=>new[] {p.Stippling.HasFlag(StipplingType.NoPos)?(short)-1:p.PosSurface,p.Stippling.HasFlag(StipplingType.NoNeg)?(short)-1:p.NegSurface}).Where(s=>s>=0&&s<mesh.Surfaces.Count).Distinct();
                foreach(int slot in slots)
                {
                    var material=(Surface)Read(mesh.Surfaces[slot]);var original=(Surface)Read(baseMesh.Surfaces[slot]);bool changed=Different(material,original);different|=changed;
                    if(material.OrigTextureId.DataId==0){solids++;if(context.Require(material.Id).MountLookSurfaceColor!=null&&(material.Type!=original.Type||material.Luminosity!=original.Luminosity||material.Translucency!=original.Translucency||material.Diffuse!=original.Diffuse))throw new InvalidDataException("A solid tint changed native material flags or lighting.");}else images++;
                    if(root.MountLook?.Key is "crimson"&&root.GeneratedTopology.BaseProfileKey=="asheron"&&(part-prefix) is not (0 or 1 or 5 or 9 or 11 or 14)&&changed)throw new InvalidDataException("Asheron tint changed a face, hand or boot material.");
                }
            }
            if(!different)throw new InvalidDataException($"Mount look {root.GeneratedTopology.ProfileKey} has no visible RGB difference from its native base.");
            checks.Add(root.GeneratedTopology.ProfileKey+": actual drawn materials have distinct visible RGB");statistics.Add(new {root.GeneratedTopology.ProfileKey,TexturedMaterials=images,SolidMaterials=solids});Console.WriteLine("PASS: "+checks[^1]);
        }
        JsonFiles.Write(reportFile,new {Passed=true,Checks=checks,Statistics=statistics});return checks;
    }

    internal static IReadOnlyList<string> VerifyNativeMountLooks(string source,string sourceProject,string reportFolder)
    {
        if(Directory.Exists(reportFolder)||File.Exists(reportFolder))throw new IOException("Choose a new mount-look verification folder.");
        Directory.CreateDirectory(reportFolder);string folder=Path.Combine(reportFolder,"project");Directory.CreateDirectory(folder);
        foreach(string file in Directory.EnumerateFiles(sourceProject,"*",SearchOption.AllDirectories))
        {string target=Path.Combine(folder,Path.GetRelativePath(sourceProject,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
        var checks=new List<string>();var sourceHashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        var before=JsonFiles.Read<AssetProject>(Path.Combine(folder,"project.json"));var bases=before.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology is {SharedFromSetupId:null}).ToDictionary(r=>r.Id);
        var animations=before.Records.Where(r=>r.Animation!=null).ToDictionary(r=>r.Id,r=>JsonSerializer.Serialize(r.Animation,JsonFiles.Options));
        var tables=before.Records.Where(r=>r.MotionTable!=null).ToDictionary(r=>r.Id,r=>JsonSerializer.Serialize(r.MotionTable,JsonFiles.Options));
        Check(bases.Count==32,"The fixture includes both bodies for all16 base mounts");
        var options=MountPaletteVariants.GetLooks(source,folder);Check(options.Count>=100&&options.Any(o=>o.IsTint)&&options.Any(o=>o.Key=="native"),"Catalog exposes actual native recipes and clearly labeled tint alternatives");
        string manifest=Path.Combine(folder,"project.json"),originalHash=Engine.Hash(manifest);int count=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count();
        Reject(()=>MountPaletteVariants.Add(source,folder,"gromnie","not-a-real-look"),"Unknown look is rejected before writing assets");
        Check(Engine.Hash(manifest)==originalHash&&Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()==count,"Invalid look leaves the manifest and files unchanged");
        var result=MountPaletteVariants.AddRecommended(source,folder);Check(result.AddedSetups==64&&result.AddedImages>0,"Two recommended looks per creature/body add64 setups and actual color images");
        var after=JsonFiles.Read<AssetProject>(manifest);var roots=after.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).ToArray();Check(roots.Length==96,"Recommended pack remains within the128-profile registry limit");
        Check(after.Records.Count(r=>r.Animation!=null)==animations.Count&&after.Records.Where(r=>r.Animation!=null).All(r=>animations.TryGetValue(r.Id,out var a)&&a==JsonSerializer.Serialize(r.Animation,JsonFiles.Options)),"All animation records/frames are reused byte-equivalently at the editing layer");
        Check(after.Records.Count(r=>r.MotionTable!=null)==tables.Count&&after.Records.Where(r=>r.MotionTable!=null).All(r=>tables.TryGetValue(r.Id,out var t)&&t==JsonSerializer.Serialize(r.MotionTable,JsonFiles.Options)),"Every native movement table is reused without changed cycles or FPS");
        using(var context=new Context(source,folder))
        {
            var records=after.Records.ToDictionary(r=>JsonFiles.Id(r.Id));var proof=new Dictionary<uint,DBObj>();
            DBObj Read(uint id){if(!proof.TryGetValue(id,out var obj)){obj=context.Read(context.Require(id));proof[id]=obj;}return obj;}
            foreach(var root in roots)
            {
                var marker=root.MountColorIsolation??throw new InvalidDataException("Missing mount isolation audit.");var setup=(Setup)Read(JsonFiles.Id(root.Id));
                var basis=root.GeneratedTopology!.SharedFromSetupId is { } baseId?after.Records.Single(r=>r.Id==baseId):root;
                Check(root.Setup!.Parts.Take(34).SequenceEqual(bases[basis.Id].Setup!.Parts.Take(34)),root.GeneratedTopology.ProfileKey+": exact human mesh prefix remains");
                Check(root.Rig!.DefaultMotionTable==basis.Rig!.DefaultMotionTable&&root.Rig.DefaultAnimation==basis.Rig.DefaultAnimation,root.GeneratedTopology.ProfileKey+": shared animation and motion bindings remain");
                Check(marker.SuffixParts.SequenceEqual(root.Setup.Parts.Skip(34))&&File.Exists(Engine.SafePath(folder,marker.AuditFile)),root.GeneratedTopology.ProfileKey+": isolation audit follows the actual suffix");
                foreach(uint meshId in setup.Parts.Skip(34).Select(p=>p.DataId))
                {
                    var mesh=(GfxObj)Read(meshId);if(records[meshId].MountHiddenMesh)continue;
                    if(mesh.DIDDegrade!=0||mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade))throw new InvalidDataException("Native LOD fallback remained on a color variant.");
                    foreach(uint surfaceId in mesh.Surfaces.Select(s=>s.DataId))
                    {
                        var surface=(Surface)Read(surfaceId);if(surface.OrigPaletteId.DataId!=0)throw new InvalidDataException("Global palette dependency remained on a variant.");
                        if(surface.OrigTextureId.DataId==0)continue;
                        foreach(uint imageId in ((SurfaceTexture)Read(surface.OrigTextureId)).Textures.Select(i=>i.DataId))
                        {
                            var image=(RenderSurface)Read(imageId);if(image.Format!=PixelFormat.PFID_A8R8G8B8||image.DefaultPaletteId!=0||records[imageId].TextureAliases.Count!=0)throw new InvalidDataException("A color mip is not isolated RGBA.");
                        }
                    }
                }
                if(root.GeneratedTopology.SharedFromSetupId!=null)MountAssets.ValidateAppearanceForLook(root,after,proof);
            }
            Check(true,"All96 roots retain private RGBA mip chains, cleared LODs and exact fitted geometry validation");

            // Independent fixed native fixture: Gromnie Rust is clothing100000AF/template12/shade0.5.
            var rust=roots.Single(r=>r.GeneratedTopology!.ProfileKey=="gromnie-rust");var native=after.Records.Single(r=>r.Id==rust.GeneratedTopology!.SharedFromSetupId);
            var colorMap=new Dictionary<int,ColorARGB>();var clothing=(ClothingTable)context.Reader.Read(0x100000AF);var effect=clothing.ClothingSubPalEffects[12];
            foreach(var rangeSet in effect.CloSubPalettes)
            {
                var set=(PalSet)context.Reader.Read(rangeSet.PaletteSet);int selected=Math.Clamp((int)(.5f*(set.Palettes.Count-.000001f)),0,set.Palettes.Count-1);var pal=(Palette)context.Reader.Read(set.Palettes[selected]);
                foreach(var range in rangeSet.Ranges)for(uint i=range.Offset;i<range.Offset+range.NumColors&&i<pal.Colors.Count;i++)colorMap[(int)i]=pal.Colors[(int)i];
            }
            long compared=0,alphaKeys=0;bool visiblyDifferent=false;
            for(int part=34;part<rust.Setup!.Parts.Count;part++)
            {
                var meshRecord=records[JsonFiles.Id(rust.Setup.Parts[part])];if(meshRecord.MountHiddenMesh)continue;var mesh=(GfxObj)Read(JsonFiles.Id(meshRecord.Id));if(mesh.Surfaces.Count>0&&mesh.Surfaces.All(s=>records[s.DataId].MountSolidColor!=null))continue;var sourceMesh=(GfxObj)context.Reader.Read(JsonFiles.Id(meshRecord.SourceId!));var baseMesh=(GfxObj)Read(JsonFiles.Id(native.Setup!.Parts[part]));
                for(int slot=0;slot<mesh.Surfaces.Count;slot++)
                {
                    var material=(Surface)Read(mesh.Surfaces[slot]);var sourceMaterial=(Surface)context.Reader.Read(sourceMesh.Surfaces[slot]);if(sourceMaterial.OrigTextureId.DataId==0)continue;
                    var texture=(SurfaceTexture)Read(material.OrigTextureId);var sourceTexture=(SurfaceTexture)context.Reader.Read(sourceMaterial.OrigTextureId);var baseMaterial=(Surface)Read(baseMesh.Surfaces[slot]);var baseTexture=(SurfaceTexture)Read(baseMaterial.OrigTextureId);
                    Check(texture.Textures.Count==sourceTexture.Textures.Count,"Rust material retains every original resolution/mip entry");
                    for(int mip=0;mip<texture.Textures.Count;mip++)
                    {
                        var actual=(RenderSurface)Read(texture.Textures[mip]);var original=(RenderSurface)context.Reader.Read(sourceTexture.Textures[mip]);var baseline=(RenderSurface)Read(baseTexture.Textures[mip]);
                        if(original.Format is not (PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16))continue;
                        uint paletteId=original.DefaultPaletteId!=0?original.DefaultPaletteId:sourceMaterial.OrigPaletteId;var palette=(Palette)context.Reader.Read(paletteId);
                        for(int pixel=0;pixel<original.Width*original.Height;pixel++)
                        {
                            int index=original.Format==PixelFormat.PFID_P8?original.SourceData[pixel]:BitConverter.ToUInt16(original.SourceData,pixel*2);var c=colorMap.GetValueOrDefault(index,palette.Colors[index]);byte alpha=c.Alpha;
                            if(sourceMaterial.Type.HasFlag(SurfaceType.Base1ClipMap)&&index<8){alpha=0;alphaKeys++;}
                            int p=pixel*4;if(actual.SourceData[p]!=c.Blue||actual.SourceData[p+1]!=c.Green||actual.SourceData[p+2]!=c.Red||actual.SourceData[p+3]!=alpha)throw new InvalidDataException("Native Rust palette pixel mismatch.");
                            if(actual.SourceData[p]!=baseline.SourceData[p]||actual.SourceData[p+1]!=baseline.SourceData[p+1]||actual.SourceData[p+2]!=baseline.SourceData[p+2])visiblyDifferent=true;compared++;
                        }
                    }
                }
            }
            Check(compared>1000&&visiblyDifferent,$"Native Rust pixels exactly match actual template12 data and differ visibly from Azure ({compared:N0} pixels)");
            Check(alphaKeys>0,"Native reserved clip-map indices retain transparent alpha");
        }
        string appliedHash=Engine.Hash(manifest);int filesBefore=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count(),dirsBefore=Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count();
        var repeat=MountPaletteVariants.AddRecommended(source,folder);var single=MountPaletteVariants.Add(source,folder,"gromnie","rust");var repeatNative=MountPaletteVariants.Add(source,folder,"gromnie","native");
        Check(repeat.AddedSetups==0&&repeat.AddedImages==0&&single.AddedSetups==0&&repeatNative.AddedMeshes==0&&Engine.Hash(manifest)==appliedHash,"Recommended, individual and native reapplication are idempotent");
        Check(filesBefore==Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()&&dirsBefore==Directory.EnumerateDirectories(folder,"*",SearchOption.AllDirectories).Count(),"Repeat operations add no assets or empty operation directories");
        string limitFolder=Path.Combine(reportFolder,"over-limit");Directory.CreateDirectory(limitFolder);var over=JsonFiles.Read<AssetProject>(manifest);var template=over.Records.First(r=>r.GeneratedTopology?.SharedFromSetupId!=null);
        for(int i=0;over.Records.Count(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null)<2049;i++){var fake=JsonSerializer.Deserialize<AssetRecord>(JsonSerializer.Serialize(template,JsonFiles.Options),JsonFiles.Options)!;fake.Id=JsonFiles.Hex(0x02FF0000u+(uint)i);fake.Setup=null;fake.Rig=null;fake.MountColorIsolation=null;fake.MountLook=null;over.Records.Add(fake);}
        JsonFiles.Write(Path.Combine(limitFolder,"project.json"),over);string overHash=Engine.Hash(Path.Combine(limitFolder,"project.json"));
        Reject(()=>MountPaletteVariants.Add(source,limitFolder,"gromnie","ruby"),"Registry profile overflow is rejected before asset reads/writes");
        Check(Engine.Hash(Path.Combine(limitFolder,"project.json"))==overHash&&Directory.EnumerateFiles(limitFolder,"*",SearchOption.AllDirectories).Count()==1,"Over-limit request leaves its manifest/files unchanged");
        Check(sourceHashes.All(p=>p.Value==Engine.Hash(Path.Combine(source,p.Key))),"All four source DATs remain byte-for-byte unchanged");
        JsonFiles.Write(Path.Combine(reportFolder,"mount-look-results.json"),new {Passed=true,Setups=roots.Length,Checks=checks});return checks;
        void Check(bool condition,string text){if(!condition)throw new InvalidDataException("Mount look regression: "+text);checks.Add(text);Console.WriteLine("PASS: "+text);}
        void Reject(Action action,string text){try{action();}catch(InvalidDataException){Check(true,text);return;}throw new InvalidDataException("Expected rejection: "+text);}
    }
}
