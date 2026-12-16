using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public MountLookEdit? MountLook {get;set;}
    public uint? MountLookSurfaceColor {get;set;}
}

public sealed class MountLookEdit
{
    public int Version {get;set;}=1;
    public string Key {get;set;}="";
    public string BaseProfileKey {get;set;}="";
    public string RecipeHash {get;set;}="";
    public string AuditFile {get;set;}="";
    public List<string> SuffixParts {get;set;}=[];
    public Dictionary<string,string> ImageHashes {get;set;}=[];
}

public sealed class MountLookOption
{
    public string BaseProfileKey {get;init;}="";
    public string Key {get;init;}="";
    public string Name {get;init;}="";
    public string Hex {get;init;}="";
    public string NativeSource {get;init;}="";
    public bool IsTint {get;init;}
}

public sealed class MountLookResult
{
    public string SelectedSetupId {get;init;}="";
    public int AddedSetups {get;init;}
    public int AddedMeshes {get;init;}
    public int AddedImages {get;init;}
    public IReadOnlyList<string> Warnings {get;init;}=[];
}

public static class MountPaletteVariants
{
    public static void ApplyRecordEdits(DBObj obj,AssetRecord record)
    {
        if(record.MountLookSurfaceColor is not { } color)return;
        if(obj is not Surface material)throw new InvalidDataException("A mount look color override requires a surface record.");
        material.ColorValue=new ColorARGB {Blue=(byte)color,Green=(byte)(color>>8),Red=(byte)(color>>16),Alpha=(byte)(color>>24)};
    }
    public static IReadOnlyList<MountLookOption> GetLooks(string source,string projectFolder)=>GuidedAssets.MountLooks(source,projectFolder);
    public static MountLookResult Add(string source,string projectFolder,string baseProfileKey,string lookKey)=>GuidedAssets.AddMountLooks(source,projectFolder,baseProfileKey,lookKey,false);
    public static MountLookResult AddRecommended(string source,string projectFolder)=>GuidedAssets.AddMountLooks(source,projectFolder,null,null,true);
}

internal sealed class NativeMountLookDocument
{
    public int Version {get;set;}
    public Dictionary<string,string> SourceHashes {get;set;}=[];
    public List<NativeMountLook> Looks {get;set;}=[];
    public List<NativeMountLook> Native {get;set;}=[];
    [JsonIgnore] public Dictionary<string,Dictionary<string,string>> RecipeSources {get;}=[];
}

internal sealed class NativeMountLook
{
    public string BaseProfileKey {get;set;}="";
    public string Key {get;set;}="";
    public string Name {get;set;}="";
    public string Hex {get;set;}="";
    public uint ClothingId {get;set;}
    public uint PaletteTemplate {get;set;}
    public uint PaletteId {get;set;}
    public float Shade {get;set;}=.5f;
    public int SourceWcid {get;set;}
    public bool IsTint {get;set;}
    public bool RetainTextureMaps {get;set;}
}

public static partial class GuidedAssets
{
    private static readonly Lazy<NativeMountLookDocument> NativeMountCatalog=new(()=>
    {
        var doc=JsonSerializer.Deserialize<NativeMountLookDocument>(MountNativeLookCatalog.Json,JsonFiles.Options)??throw new InvalidDataException("The embedded mount appearance catalog is empty.");
        var baseSources=new Dictionary<string,string>(doc.SourceHashes);
        foreach(string key in doc.Native.Concat(doc.Looks).Select(l=>l.BaseProfileKey).Distinct())doc.RecipeSources[key]=baseSources;
        var ursuin=UrsuinNativeLookCatalog.Read();doc.Native.AddRange(ursuin.Native);doc.Looks.AddRange(ursuin.Looks);
        foreach(string key in ursuin.Native.Concat(ursuin.Looks).Select(l=>l.BaseProfileKey).Distinct())doc.RecipeSources[key]=ursuin.SourceHashes;
        foreach(var source in ursuin.SourceHashes)doc.SourceHashes.Add(source.Key,source.Value);
        var zefir=ZefirNativeLookCatalog.Read();doc.Native.AddRange(zefir.Native);doc.Looks.AddRange(zefir.Looks);
        foreach(string key in zefir.Native.Concat(zefir.Looks).Select(l=>l.BaseProfileKey).Distinct())doc.RecipeSources[key]=zefir.SourceHashes;
        foreach(var source in zefir.SourceHashes)
        {
            if(doc.SourceHashes.TryGetValue(source.Key,out var existing)&&existing!=source.Value)throw new InvalidDataException("Native look source fingerprints disagree.");
            doc.SourceHashes.TryAdd(source.Key,source.Value);
        }
        if(doc.Version!=1||doc.Native.Count is <1 or >128||doc.Native.Select(v=>v.BaseProfileKey).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=doc.Native.Count||doc.Looks.GroupBy(v=>(v.BaseProfileKey,v.Key)).Any(g=>g.Count()!=1))throw new InvalidDataException("Invalid mount appearance catalog.");
        return doc;
    });
    private static string MountBaseKey(GeneratedTopologyEdit t)
    {
        var key=string.IsNullOrWhiteSpace(t.BaseProfileKey)?t.ProfileKey:t.BaseProfileKey;
        return key.EndsWith("-female",StringComparison.OrdinalIgnoreCase)?key[..^7]:key;
    }
    private static AssetRecord[] MountBases(Context context)=>context.Project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology is {SharedFromSetupId:null}).ToArray();
    private static string LookSource(NativeMountLook look)=>look.IsTint?"Intentional racing-game tint; not a native palette":$"Native clothing {look.ClothingId:X8}, template {look.PaletteTemplate}, shade {look.Shade:0.###}, base palette {look.PaletteId:X8}";
    internal static IReadOnlyList<MountLookOption> MountLooks(string source,string folder)
    {
        using var context=new Context(source,folder);var keys=MountBases(context).Select(r=>MountBaseKey(r.GeneratedTopology!)).ToHashSet(StringComparer.OrdinalIgnoreCase);var catalog=NativeMountCatalog.Value;
        return catalog.Native.Where(l=>keys.Contains(l.BaseProfileKey)).SelectMany(native=>new[] {new MountLookOption {BaseProfileKey=native.BaseProfileKey,Key="native",Name="Native / source colors",Hex=native.Hex,NativeSource=LookSource(native)}}
            .Concat(catalog.Looks.Where(l=>l.BaseProfileKey==native.BaseProfileKey).Select(l=>new MountLookOption {BaseProfileKey=l.BaseProfileKey,Key=l.Key,Name=l.Name,Hex=l.Hex,NativeSource=LookSource(l),IsTint=l.IsTint}))).ToArray();
    }

    internal static MountLookResult AddMountLooks(string source,string folder,string? baseKey,string? lookKey,bool recommended)
    {
        using var context=new Context(source,folder);var catalog=NativeMountCatalog.Value;var bases=MountBases(context);var warnings=new HashSet<string>();
        if(bases.Length==0)throw new InvalidDataException("Import a sampled mount project before adding mount looks.");
        var nativeByKey=catalog.Native.ToDictionary(l=>l.BaseProfileKey,StringComparer.OrdinalIgnoreCase);
        var recommendations=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["gromnie"]=["rust","ebon"],["cow"]=["brown","holstein"],["auroch"]=["babe-blue","herdmaster"],["chicken"]=["farmyard","moss"],
            ["rabbit"]=["black","brown"],["asheron"]=["silver-robes","crimson"],["grievver"]=["scrawed","virulent"],["mukkir"]=["barbaric","fanatical"],
            ["shreth"]=["hunter","vorous"],["mattekar"]=["white","snowy"],["reedshark"]=["elder","veteran"],["baelzharon"]=["ember","frost"],
            ["festivuscarpet"]=["lapis","jade"],["isinduledisc"]=["cobalt","emerald"],["carenziskates"]=["snarl-black","ravager-purple"],["siraluun"]=["tidal","littoral"],
            ["ursuin"]=["polar","raging"],["zefir"]=["kilif","sufut"]
        };
        if(!recommended&&(string.IsNullOrWhiteSpace(baseKey)||string.IsNullOrWhiteSpace(lookKey)))throw new InvalidDataException("Choose a mount and a look.");
        var selected=bases.Where(r=>recommended||MountBaseKey(r.GeneratedTopology!).Equals(baseKey,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(selected.Length==0)throw new InvalidDataException("The selected base mount is not present in this project.");
        var requests=new List<(AssetRecord Base,NativeMountLook Look)>();
        var startupProof=new Dictionary<uint,DBObj>();
        foreach(var basis in selected)
        {
            string key=MountBaseKey(basis.GeneratedTopology!);
            if(!nativeByKey.TryGetValue(key,out var native))throw new InvalidDataException($"No native appearance recipe is available for {key}.");
            int prefix=MountAssets.RiderPartCount(basis.GeneratedTopology!);
            if(context.Reader.Read(basis.GeneratedTopology!.RiderSetupId) is not Setup rider||rider.Parts.Count!=prefix)throw new InvalidDataException("The mount rider prefix does not match its verified source body.");
            if((basis.SetupParticles!=null||basis.Rig?.DefaultScript is { } script&&JsonFiles.Id(script)!=0)&&!RiderStartupEffects.IsRiderStartupOnly(basis,context.Project))throw new InvalidDataException("Create mount looks before attaching custom particles to this base mount; native body-only startup effects may be shared, while user effects need separate ownership.");
            uint startupId=JsonFiles.Id(basis.Rig!.DefaultScript);
            if(startupId!=0&&!startupProof.ContainsKey(startupId))
            {
                var record=context.Require(startupId,nameof(PhysicsScript));startupProof[startupId]=context.Read(record);
                if(record.RiderStartupScript is { } marker)foreach(string id in marker.Emitters.Values)
                {uint emitterId=JsonFiles.Id(id);if(!startupProof.ContainsKey(emitterId))startupProof[emitterId]=context.Read(context.Require(emitterId,nameof(ParticleEmitter)));}
            }
            RiderStartupEffects.ValidateSetup(basis,context.Project,startupProof,context.Reader);
            requests.Add((basis,native));
            var lookKeys=recommended?recommendations[key]:lookKey!.Equals("native",StringComparison.OrdinalIgnoreCase)?[]:[lookKey];
            foreach(string candidate in lookKeys)
            {
                var look=catalog.Looks.SingleOrDefault(l=>l.BaseProfileKey==key&&l.Key.Equals(candidate,StringComparison.OrdinalIgnoreCase))??throw new InvalidDataException($"Unknown mount look '{candidate}' for {key}.");
                requests.Add((basis,look));
            }
        }
        AssetRecord? Existing(AssetRecord basis,NativeMountLook look)=>look.Key=="native"?basis:context.Project.Records.SingleOrDefault(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology?.SharedFromSetupId==basis.Id&&r.MountLook?.Key==look.Key);
        int additional=requests.Count(r=>r.Look.Key!="native"&&Existing(r.Base,r.Look)==null);
        if(context.Project.Records.Count(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null)+additional>2048)throw new InvalidDataException("This would exceed the 2048-profile mount registry limit. Use a separate project or choose fewer looks.");

        var recipeHashes=new Dictionary<(string,string),string>();
        string RecipeHash(NativeMountLook look)
        {
            var key=(look.BaseProfileKey,look.Key);if(recipeHashes.TryGetValue(key,out var h))return h;
            h=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("native-mount-colors-v1|"+JsonSerializer.Serialize(look,JsonFiles.Options)+"|"+JsonSerializer.Serialize(catalog.RecipeSources[look.BaseProfileKey],JsonFiles.Options)+"|"+context.Project.SourceHashes["client_portal.dat"])));recipeHashes[key]=h;return h;
        }
        bool Complete(AssetRecord root,NativeMountLook look)=>root.MountLook is {Version:1} marker&&marker.RecipeHash==RecipeHash(look)&&marker.SuffixParts.SequenceEqual(root.Setup!.Parts.Skip(MountAssets.RiderPartCount(root.GeneratedTopology!)))&&marker.ImageHashes.All(p=>File.Exists(Engine.SafePath(context.Folder,p.Key))&&Engine.Hash(Engine.SafePath(context.Folder,p.Key))==p.Value);
        var work=requests.Where(r=>Existing(r.Base,r.Look) is not { } existing||!Complete(existing,r.Look)).ToArray();
        var preferred=recommended?requests.First(r=>r.Look.Key!="native"):requests.First(r=>r.Look.Key.Equals(lookKey,StringComparison.OrdinalIgnoreCase));string selectedId=Existing(preferred.Base,preferred.Look)?.Id??"";
        if(work.Length==0)return new MountLookResult {SelectedSetupId=selectedId,Warnings=["Those mount looks are already present; no files changed."]};

        foreach(var record in context.Project.Records.Where(r=>r.GeneratedTopology!=null))record.GeneratedTopology!.BaseProfileKey=MountBaseKey(record.GeneratedTopology!);
        var allObjects=new Dictionary<uint,DBObj>();
        T Read<T>(uint id)where T:DBObj
        {
            if(!allObjects.TryGetValue(id,out var obj)){obj=context.Read(context.Ensure(id));allObjects.Add(id,obj);}return obj as T??throw new InvalidDataException($"Expected {typeof(T).Name} at {id:X8}.");
        }
        T Native<T>(uint id)where T:DBObj=>context.Reader.Read(id) as T??throw new InvalidDataException($"Missing native {typeof(T).Name} {id:X8}.");
        var meshCache=new Dictionary<string,string>();var surfaceCache=new Dictionary<string,string>();var audits=new List<object>();var affected=new List<AssetRecord>();
        int addedSetups=0,addedMeshes=0,addedImages=0;string auditFile=context.RelativeFile("mount-native-looks.json");
        Dictionary<int,ColorARGB> Colors(NativeMountLook look,uint? templateOverride=null)
        {
            var colors=new Dictionary<int,ColorARGB>();
            if(look.ClothingId!=0)
            {
                var table=Native<ClothingTable>(look.ClothingId);
                if(!table.ClothingSubPalEffects.TryGetValue(templateOverride??look.PaletteTemplate,out var effect))warnings.Add($"{look.BaseProfileKey}/{look.Name}: no subpalette entry {templateOverride??look.PaletteTemplate}; using native embedded/base palette colors and compatible texture substitutions, matching the race appearance resolver.");
                foreach(var sub in effect?.CloSubPalettes??[])
                {
                    var set=Native<PalSet>(sub.PaletteSet);if(set.Palettes.Count==0)throw new InvalidDataException("A native palette set is empty.");
                    int index=Math.Clamp((int)(look.Shade*(set.Palettes.Count-.000001f)),0,set.Palettes.Count-1);var palette=Native<Palette>(set.Palettes[index]);
                    foreach(var range in sub.Ranges)for(uint i=0;i<range.NumColors&&range.Offset+i<palette.Colors.Count;i++)colors[checked((int)(range.Offset+i))]=palette.Colors[(int)(range.Offset+i)];
                }
            }
            // The source race creature's explicit ObjDesc subpalette ranges are in blocks of eight.
            if(look.Key=="native"&&look.BaseProfileKey is "cow" or "auroch")
            {
                uint id=look.BaseProfileKey=="cow"?67110320u:67109558u;int offset=look.BaseProfileKey=="cow"?160*8:0,count=look.BaseProfileKey=="cow"?8*8:24*8;var palette=Native<Palette>(id);
                for(int i=offset;i<Math.Min(palette.Colors.Count,offset+count);i++)colors[i]=palette.Colors[i];
            }
            return colors;
        }
        Dictionary<uint,uint> Swaps(NativeMountLook look,int nativePart,uint setupId,uint currentMesh)
        {
            var swaps=new Dictionary<uint,uint>();
            if(look.ClothingId!=0&&Native<ClothingTable>(look.ClothingId).ClothingBaseEffects.TryGetValue((QualifiedDataId<Setup>)setupId,out var body))
            foreach(var effect in body.CloObjectEffects.Where(p=>p.Index==nativePart))
            {
                if(effect.ModelId.DataId!=0&&effect.ModelId.DataId!=currentMesh)warnings.Add($"{look.BaseProfileKey}/{look.Name}: native part {nativePart} model substitution was ignored to preserve the fitted geometry.");
                foreach(var swap in effect.CloTextureEffects)swaps[swap.OldTexture]=swap.NewTexture;
            }
            if(look.Key=="native"||look.RetainTextureMaps)
            {
                if(look.BaseProfileKey=="cow"&&nativePart==7)swaps[83889344]=83887054;
                if(look.BaseProfileKey=="auroch"&&nativePart==16)swaps[83886837]=83890287;
            }
            return swaps;
        }
        string SurfaceCopy(AssetRecord currentRecord,Surface sourceSurface,NativeMountLook look,Dictionary<int,ColorARGB> colors,Dictionary<uint,uint> swaps,bool tint)
        {
            uint nativeTexture=sourceSurface.OrigTextureId;uint textureId=swaps.GetValueOrDefault(nativeTexture,nativeTexture);
            string colorSignature=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',',colors.OrderBy(c=>c.Key).Select(c=>$"{c.Key}:{PaletteEditing.FormatColor(c.Value)}")))));
            string cacheKey=$"{currentRecord.Id}/{sourceSurface.Id:X8}/{textureId:X8}/{look.PaletteId:X8}/{colorSignature}/{(tint?look.Hex:"")}";
            if(surfaceCache.TryGetValue(cacheKey,out var existing))return existing;
            context.BeginIsolationScope();var material=Read<Surface>(JsonFiles.Id(currentRecord.Id));var copy=context.Duplicate(currentRecord);copy.MountLookSurfaceColor=null;
            copy.Material=new MaterialEdit {TextureId=JsonFiles.Hex(0),PaletteId=JsonFiles.Hex(0),Translucency=material.Translucency,Luminosity=material.Luminosity,Diffuse=material.Diffuse};
            if(textureId!=0)
            {
                var texture=Native<SurfaceTexture>(textureId);var textureCopy=context.Duplicate(context.Ensure(textureId));var images=new List<string>();
                foreach(var imageId in texture.Textures)
                {
                    var image=Native<RenderSurface>(imageId);var imageCopy=context.Duplicate(context.Ensure(imageId));Palette? palette=null;uint paletteId=0;
                    if(image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
                    {
                        paletteId=image.DefaultPaletteId!=0?image.DefaultPaletteId:sourceSurface.OrigPaletteId.DataId!=0?sourceSurface.OrigPaletteId.DataId:(look.IsTint?nativeByKey[look.BaseProfileKey].PaletteId:look.PaletteId);
                        var original=Native<Palette>(paletteId);palette=new Palette {Colors=original.Colors.ToList()};foreach(var pair in colors)if(pair.Key>=0&&pair.Key<palette.Colors.Count)palette.Colors[pair.Key]=pair.Value;
                    }
                    string png=context.RelativeFile($"look-{JsonFiles.Id(imageCopy.Id):X8}.png"),full=Engine.SafePath(context.Folder,png);Textures.Export(image,context.Reader.Dats,full,paletteId,palette);var pixels=PixelImage.LoadPng(full);
                    if(sourceSurface.Type.HasFlag(SurfaceType.Base1ClipMap)&&image.Format is PixelFormat.PFID_P8 or PixelFormat.PFID_INDEX16)
                    for(int i=0;i<image.Width*image.Height;i++){int index=image.Format==PixelFormat.PFID_P8?image.SourceData[i]:BitConverter.ToUInt16(image.SourceData,i*2);if(index<8)pixels.Bgra[i*4+3]=0;}
                    if(tint)TintMountPixels(pixels,look.Hex);
                    pixels.SavePng(full);var verify=new RenderSurface();Textures.Import(verify,full);
                    imageCopy.Texture=png;imageCopy.TextureHash=null;imageCopy.TextureAliases=[];imageCopy.GuidedTrueColor=true;imageCopy.GuidedPaletteId=JsonFiles.Hex(0);images.Add(imageCopy.Id);addedImages++;
                    audits.Add(new {Look=look.Key,look.BaseProfileKey,SourceImage=JsonFiles.Hex(imageId),Image=imageCopy.Id,Palette=JsonFiles.Hex(paletteId),Png=png,verify.Width,verify.Height,ClipMap=sourceSurface.Type.HasFlag(SurfaceType.Base1ClipMap),Tint=tint});
                }
                textureCopy.GuidedImages=images;copy.Material.TextureId=textureCopy.Id;
            }
            else if(tint)
            {
                uint color=uint.Parse(look.Hex.TrimStart('#'),NumberStyles.HexNumber,CultureInfo.InvariantCulture);var original=sourceSurface.ColorValue;
                byte red=(byte)Math.Clamp((int)MathF.Round(original.Red*((color>>16&255)/255f)),0,255),green=(byte)Math.Clamp((int)MathF.Round(original.Green*((color>>8&255)/255f)),0,255),blue=(byte)Math.Clamp((int)MathF.Round(original.Blue*((color&255)/255f)),0,255);
                copy.MountLookSurfaceColor=(uint)(original.Alpha<<24|red<<16|green<<8|blue);
            }
            surfaceCache[cacheKey]=copy.Id;return copy.Id;
        }
        string MeshCopy(string id,NativeMountLook look,int suffixIndex,uint mountSetupId)
        {
            var currentRecord=context.Require(JsonFiles.Id(id),nameof(GfxObj));if(currentRecord.MountHiddenMesh)return id;
            var current=Read<GfxObj>(JsonFiles.Id(id));
            // Earlier packs contain separately authored solid saddle pieces based on arbitrary mesh templates.
            // Their chosen geometry/materials are outside the native creature's appearance recipe.
            if(current.Surfaces.Count>0&&current.Surfaces.All(s=>context.Require(s).MountSolidColor!=null))return id;
            uint sourceId=JsonFiles.Id(currentRecord.SourceId??currentRecord.Id);var native=Native<GfxObj>(sourceId);int nativeCount=Native<Setup>(mountSetupId).Parts.Count,nativePart=suffixIndex%nativeCount;
            var actual=look;
            if(look.IsTint)actual=nativeByKey[look.BaseProfileKey];
            bool tint=look.IsTint&&(look.BaseProfileKey!="asheron"||nativePart is 0 or 1 or 5 or 9 or 11 or 14);
            var colors=Colors(actual,look.Key=="native"&&look.BaseProfileKey=="carenziskates"&&suffixIndex>=nativeCount?39u:null);
            var swaps=Swaps(actual,nativePart,mountSetupId,sourceId);string key=$"{id}/{RecipeHash(look)}/{nativePart}/{(suffixIndex>=nativeCount?1:0)}";
            if(meshCache.TryGetValue(key,out var cached))return cached;
            if(native.Surfaces.Count!=current.Surfaces.Count)throw new InvalidDataException($"The source mesh {sourceId:X8} material slots changed in {look.BaseProfileKey}; native palette transfer cannot preserve this edited geometry safely.");
            context.BeginIsolationScope();var copy=context.Duplicate(currentRecord);copy.MountPaletteIndependentMesh=true;copy.GuidedSurfaces=[];
            for(int slot=0;slot<current.Surfaces.Count;slot++)copy.GuidedSurfaces.Add(SurfaceCopy(context.Require(current.Surfaces[slot],nameof(Surface)),Native<Surface>(native.Surfaces[slot]),look,colors,swaps,tint));
            meshCache[key]=copy.Id;addedMeshes++;return copy.Id;
        }
        foreach(var request in work)
        {
            var basis=request.Base;var look=request.Look;var existing=Existing(basis,look);AssetRecord root;
            if(existing!=null)root=existing;
            else
            {
                context.BeginIsolationScope();root=context.Duplicate(basis);var t=root.GeneratedTopology!;t.Group=Guid.NewGuid().ToString("N");t.OwnerSetupId=root.Id;t.SharedFromSetupId=basis.Id;t.BaseProfileKey=MountBaseKey(basis.GeneratedTopology!);t.VariantName=look.Name;
                bool legacyHuman=basis.GeneratedTopology!.ProfileKey==t.BaseProfileKey||basis.GeneratedTopology.ProfileKey==t.BaseProfileKey+"-female";
                t.ProfileKey=legacyHuman?t.BaseProfileKey+"-"+look.Key+(t.RiderSetupId==0x0200004E?"-female":""):basis.GeneratedTopology.ProfileKey+"-look-"+look.Key;
                t.CommandKey=(string.IsNullOrWhiteSpace(basis.GeneratedTopology.CommandKey)?t.BaseProfileKey:basis.GeneratedTopology.CommandKey)+"-"+look.Key;t.ProfileName=look.Name+" · "+basis.GeneratedTopology.ProfileName;
                root.SetupParticles=null;root.MountLook=null;context.Project.RootIds.Add(root.Id);addedSetups++;
            }
            var topology=root.GeneratedTopology??throw new InvalidDataException("The mount has no generated rider metadata.");
            int prefix=MountAssets.RiderPartCount(topology);if(root.Setup?.Parts.Count!=topology.PartCount||root.Setup.Parts.Count<=prefix)throw new InvalidDataException("The mount has an invalid native rider prefix or suffix.");
            var before=root.Setup.Parts.Take(prefix).ToArray();
            for(int part=prefix;part<root.Setup.Parts.Count;part++)root.Setup.Parts[part]=MeshCopy(basis.Setup!.Parts[part],look,part-prefix,root.GeneratedTopology.MountSetupId);
            if(!root.Setup.Parts.Take(prefix).SequenceEqual(before))throw new InvalidDataException("A native look changed the rider prefix.");
            root.MountColorIsolation=new MountColorIsolationEdit {RiderPartCount=prefix,PrefixParts=root.Setup.Parts.Take(prefix).ToList(),PrefixScales=root.Setup.DefaultScales.Take(prefix).Select(v=>v.ToArray()).ToList(),SuffixParts=root.Setup.Parts.Skip(prefix).ToList(),AuditFile=auditFile};
            root.MountLook=new MountLookEdit {Key=look.Key,BaseProfileKey=look.BaseProfileKey,RecipeHash=RecipeHash(look),AuditFile=auditFile,SuffixParts=root.Setup.Parts.Skip(prefix).ToList()};affected.Add(root);
            if(ReferenceEquals(request.Base,preferred.Base)&&request.Look.Key==preferred.Look.Key)selectedId=root.Id;
            if(look.IsTint)warnings.Add($"{look.BaseProfileKey}/{look.Name} is an intentional racing-game tint, not a native creature palette.");
        }
        // All asset edits are complete. Cache immutable built objects across bodies that
        // share an appearance, while checking every root and hashing its actual files.
        var proof=new Dictionary<uint,DBObj>();
        DBObj Built(uint id){if(!proof.TryGetValue(id,out var value))proof[id]=value=context.Read(context.Require(id));return value;}
        foreach(var root in affected)
        {
            int prefix=MountAssets.RiderPartCount(root.GeneratedTopology!);var rootFiles=new Dictionary<string,string>();
            foreach(string meshId in root.Setup!.Parts.Skip(prefix))
            foreach(uint materialId in ((GfxObj)Built(JsonFiles.Id(meshId))).Surfaces.Select(s=>s.DataId))
            {
                var material=(Surface)Built(materialId);if(material.OrigPaletteId.DataId!=0)throw new InvalidDataException("A mount look kept an object palette dependency.");
                if(material.OrigTextureId.DataId==0)continue;
                foreach(uint imageId in ((SurfaceTexture)Built(material.OrigTextureId)).Textures.Select(i=>i.DataId))
                {
                    var imageRecord=context.Require(imageId);var image=(RenderSurface)Built(imageId);
                    if(image.Format!=PixelFormat.PFID_A8R8G8B8||image.DefaultPaletteId!=0||imageRecord.TextureAliases.Count!=0)throw new InvalidDataException("A mount look image is not an isolated RGBA image.");
                    if(imageRecord.Texture!=null)rootFiles[imageRecord.Texture]=Engine.Hash(Engine.SafePath(context.Folder,imageRecord.Texture));
                }
            }
            root.MountLook!.ImageHashes=rootFiles;
        }
        // Validate only the new appearance groups; complete base animation groups were not changed.
        foreach(var root in affected.Where(r=>r.GeneratedTopology!.SharedFromSetupId!=null))
        {
            var basis=context.Require(JsonFiles.Id(root.GeneratedTopology!.SharedFromSetupId!));
            foreach(var record in new[] {basis,root})
            {
                var setup=(Setup)Built(JsonFiles.Id(record.Id));
                foreach(uint meshId in setup.Parts.Skip(MountAssets.RiderPartCount(record.GeneratedTopology!)).Select(p=>p.DataId))Built(meshId);
            }
            MountAssets.ValidateAppearanceForLook(root,context.Project,proof);
            RiderStartupEffects.ValidateSetup(root,context.Project,startupProof,context.Reader);
        }
        JsonFiles.Write(Engine.SafePath(context.Folder,auditFile),new {Version=1,Algorithm="Native clothing ranges plus compatible texture substitutions; preserve chosen geometry; private RGBA at every resolution",SourceHashes=catalog.SourceHashes,Setups=affected.Select(r=>new {r.Id,r.MountLook}),Images=audits,Warnings=warnings.ToArray()});
        context.Commit($"Applied native source colors and isolated mount looks: {addedSetups} new setups share the original motion tables/clips; native rider slots, body effects and fitted geometry are preserved.");
        return new MountLookResult {SelectedSetupId=selectedId,AddedSetups=addedSetups,AddedMeshes=addedMeshes,AddedImages=addedImages,Warnings=warnings.ToArray()};
    }
    private static void TintMountPixels(PixelImage image,string hex)
    {
        uint packed=uint.Parse(hex.TrimStart('#'),NumberStyles.HexNumber,CultureInfo.InvariantCulture);float r=(packed>>16&255)/255f,g=(packed>>8&255)/255f,b=(packed&255)/255f;
        for(int i=0;i<image.Bgra.Length;i+=4)
        {
            float value=Math.Max(image.Bgra[i],Math.Max(image.Bgra[i+1],image.Bgra[i+2])),x=Math.Clamp((value-202)/53f,0,1),highlight=x*x*(3-2*x)*.34f;
            byte Channel(float c)=>(byte)Math.Clamp((int)MathF.Round(value*((1-.86f+.86f*c)*(1-highlight)+highlight)*(1-.12f+.12f*c)),0,255);
            image.Bgra[i]=Channel(b);image.Bgra[i+1]=Channel(g);image.Bgra[i+2]=Channel(r);
        }
    }
}

public static partial class MountAssets
{
    internal static void ValidateAppearanceForLook(AssetRecord root,AssetProject project,IReadOnlyDictionary<uint,DBObj> objects)=>ValidateSharedAppearance(root,project,objects);
}
