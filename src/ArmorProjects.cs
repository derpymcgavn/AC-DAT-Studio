using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed class ArmorDonor
{
    public string Key {get;set;}="";
    public string Family {get;set;}="";
    public string Name {get;set;}="";
    public uint ClothingTableId {get;set;}
    public uint SourceWcid {get;set;}
    public uint? CoverageMask {get;set;}
    public uint? ValidLocations {get;set;}
    public string NativeTableSHA256 {get;set;}="";
    public List<ArmorDonorRoute> Routes {get;set;}=[];
    public bool SupportsAmuliPaletteAdapter {get;set;}
    public override string ToString()=>$"{Name} · {ClothingTableId:X8}";
}
public sealed class ArmorDonorRoute
{
    public uint SetupId {get;set;}
    public string Label {get;set;}="";
    public int[] Heritages {get;set;}=[];
    public int[] Genders {get;set;}=[];
    public uint MotionTableId {get;set;}
    public List<ArmorDonorPart> Parts {get;set;}=[];
    public override string ToString()=>Label;
}
public sealed class ArmorDonorPart
{
    public uint Index {get;set;}
    public uint ModelId {get;set;}
    public uint[] SurfaceIds {get;set;}=[];
    public uint[] EffectiveTextureIds {get;set;}=[];
}
public sealed class ArmorPaletteInput
{
    public string MaskPath {get;set;}="";
    public uint Template {get;set;}=14;
    public double Shade {get;set;}=.5;
    public uint BasisTemplate {get;set;}=14;
    public double BasisShade {get;set;}=.5;
    [JsonIgnore] public PaletteAdapterResult? Converted {get;set;}
}
public sealed class ArmorProjectOptions
{
    public Dictionary<int,ArmorPaletteInput> PaletteByMaterial {get;set;}=[];
    public uint WorldReferenceWcid {get;set;}
}
public sealed class ArmorProjectExport
{
    public string ProjectFolder {get;set;}="";
    public uint ClothingTableId {get;set;}
    public int[] ReplacedParts {get;set;}=[];
    public List<string> Warnings {get;set;}=[];
    public int RecordCount {get;set;}
}
public sealed class ArmorIndexedImageEdit
{
    public string Indices {get;set;}="";
    public string IndicesSHA256 {get;set;}="";
    public string Regions {get;set;}="";
    public string RegionsSHA256 {get;set;}="";
    public string SourcePng {get;set;}="";
    public string SourcePngSHA256 {get;set;}="";
    public string PreviewPng {get;set;}="";
    public string PreviewPngSHA256 {get;set;}="";
    public string PresetSignature {get;set;}="";
    public uint DonorClothingTableId {get;set;}
    public int Width {get;set;}
    public int Height {get;set;}
    public uint Template {get;set;}
    public double Shade {get;set;}
    public uint BasisTemplate {get;set;}
    public double BasisShade {get;set;}
}
public sealed partial class AssetRecord { public ArmorIndexedImageEdit? ArmorIndexedImage {get;set;} }

/// <summary>Native donor inspection and isolated actor-clothing projects. Never stages a player Setup.</summary>
public static class ArmorProjects
{
    private sealed record Candidate(string Family,string Name,uint Wcid,uint Table,uint? ValidLocations);
    private static readonly Dictionary<uint,uint> CoverageByWcid=new(){[37]=8192,[40]=1024,[41]=1024,[51]=3072,[52]=3072,[58]=32768,[62]=2048,[67]=512,[72]=15360,[73]=15360,[83]=768,[88]=4096,[98]=7168,[104]=12288,[111]=256,[6043]=2048,[6044]=1024,[6045]=768,[6046]=13312,[6047]=2816,[6048]=12288};
    // Names/WCIDs are source-world provenance; every CBE, route, mesh and material is inspected in the selected DAT.
    private static readonly Candidate[] Candidates=[
        new("Plate","Platemail Breastplate",40,0x10000004,512),new("Plate","Platemail Cuirass",51,0x100000A0,1536),new("Plate","Platemail Hauberk",72,0x100000A5,7680),
        new("Scalemail","Scalemail Bracers",37,0x1000000E,4096),new("Scalemail","Scalemail Breastplate",41,0x10000027,512),new("Scalemail","Scalemail Cuirass",52,0x100000A1,1536),new("Scalemail","Scalemail Gauntlets",58,0x10000012,32),new("Scalemail","Scalemail Girth",62,0x10000046,1024),new("Scalemail","Scalemail Greaves",67,0x1000004A,16384),new("Scalemail","Scalemail Hauberk",73,0x100000A6,7680),new("Scalemail","Scalemail Leggings",83,0x10000017,24576),new("Scalemail","Scalemail Pauldrons",88,0x10000051,2048),new("Scalemail","Scalemail Shirt",98,0x100000AB,3584),new("Scalemail","Scalemail Sleeves",104,0x10000031,6144),new("Scalemail","Scalemail Tassets",111,0x100003D3,8192),
        new("Amuli","Amuli Coat",6046,0x100001A1,6656),new("Amuli","Amuli Leggings",6047,0x100001A0,25600),
        new("Celdon","Celdon Girth",6043,0x10000183,1024),new("Celdon","Celdon Breastplate",6044,0x10000188,512),new("Celdon","Celdon Leggings",6045,0x10000184,24576),new("Celdon","Celdon Sleeves",6048,0x10000187,6144)];
    private static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    private static string Digest(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    private static byte[] Raw(Engine e,uint id){if(e.Dats.Portal.TryGetFileBytes(id,out var b)||e.Dats.HighRes.TryGetFileBytes(id,out b))return b;throw new InvalidDataException($"Missing native record {id:X8}.");}
    public static IReadOnlyList<ArmorDonor> GetDonors(string source){using var e=new Engine(source);return GetDonors(e);}
    public static IReadOnlyList<ArmorDonor> GetDonors(Engine e)
    {
        var result=new List<ArmorDonor>();
        foreach(var candidate in Candidates)
        {
            if(!e.Dats.Portal.Tree.HasFile(candidate.Table))continue;
            var c=(ClothingTable)e.Read(candidate.Table);
            var donor=new ArmorDonor{Key=candidate.Table.ToString("X8"),Name=candidate.Name,Family=candidate.Family,SourceWcid=candidate.Wcid,ClothingTableId=candidate.Table,CoverageMask=CoverageByWcid[candidate.Wcid],ValidLocations=candidate.ValidLocations,NativeTableSHA256=Digest(Raw(e,candidate.Table))};
            donor.Routes=ReadRoutes(e,c);if(donor.Routes.Count==0)continue;
            if(candidate.Family=="Amuli")try{_ = PaletteAdapter.LoadPreset(e,candidate.Table);donor.SupportsAmuliPaletteAdapter=true;}catch(InvalidDataException){}
            result.Add(donor);
        }
        return result;
    }
    public static IReadOnlyList<ArmorDonorRoute> GetTargets(Engine e,ArmorDonor donor)=>ReadRoutes(e,(ClothingTable)e.Read(donor.ClothingTableId));
    internal static ArmorDonor? GetWorldDonor(Engine engine,uint clothingId,uint preferredWcid=0)
    {
        if(clothingId==0)return null;
        var entry=ArmorWorldCatalog.Entries.FirstOrDefault(row=>row.ClothingId==clothingId&&row.Wcid==preferredWcid)
            ?? ArmorWorldCatalog.Entries.FirstOrDefault(row=>row.ClothingId==clothingId);
        if(entry==null||ArmorWorldCatalog.GetClothing(engine,entry) is not ClothingTable table)return null;
        var routes=ReadRoutes(engine,table);
        if(routes.Count==0)return null;
        var donor=new ArmorDonor{Key=table.Id.ToString("X8"),Family="World armor catalog",Name=entry.Name,
            ClothingTableId=table.Id,SourceWcid=entry.Wcid,ValidLocations=entry.EquipMask,CoverageMask=entry.Coverage,
            NativeTableSHA256=Digest(Raw(engine,table.Id)),Routes=routes};
        if(Candidates.Any(candidate=>candidate.Table==table.Id&&candidate.Family=="Amuli"))
            try{_ = PaletteAdapter.LoadPreset(engine,table.Id);donor.SupportsAmuliPaletteAdapter=true;}catch(InvalidDataException){}
        return donor;
    }
    private static List<ArmorDonorRoute> ReadRoutes(Engine e,ClothingTable table)
    {
        var bodies=MountRiderBodies.Read(e);var result=new List<ArmorDonorRoute>();
        var identities=new Dictionary<uint,List<(int Heritage,int Gender)>>();
        var cg=new CharGen();cg.Unpack(new DatBinReader(Raw(e,0x0E000002)));
        foreach(var heritage in cg.HeritageGroups)foreach(var gender in heritage.Value.Genders)
        {
            foreach(uint setup in new[]{(uint)gender.Value.SetupId}.Concat(gender.Value.HairStyles.Select(h=>(uint)h.AlternateSetup)).Where(s=>s!=0&&s!=uint.MaxValue).Distinct())
            {if(!identities.TryGetValue(setup,out var list))identities[setup]=list=[];list.Add(((int)heritage.Key,gender.Key));}
        }
        foreach(var row in table.ClothingBaseEffects)
        {
            var target=bodies.FirstOrDefault(b=>b.SetupId==row.Key.DataId);if(target==null)continue;
            var aliases=identities.GetValueOrDefault(row.Key,[(checked((int)target.HeritageId),target.Gender)]);
            var setup=(Setup)e.Read(row.Key);var route=new ArmorDonorRoute{SetupId=row.Key,Label=target.Name+$" · {row.Key.DataId:X8}",Heritages=aliases.Select(x=>x.Heritage).Distinct().Order().ToArray(),Genders=aliases.Select(x=>x.Gender).Distinct().Order().ToArray(),MotionTableId=target.MotionTableId};
            Need(row.Value.CloObjectEffects.Select(p=>p.Index).Distinct().Count()==row.Value.CloObjectEffects.Count,"Native donor has duplicate part routes.");
            foreach(var part in row.Value.CloObjectEffects)
            {
                Need(part.Index<setup.Parts.Count,"Native clothing part is outside its body Setup.");
                uint effectiveModel=part.ModelId!=0?part.ModelId:setup.Parts[(int)part.Index];
                var mesh=(GfxObj)e.Read(effectiveModel);var textures=mesh.Surfaces.Select(s=>(Surface)e.Read(s)).Select(s=>part.CloTextureEffects.LastOrDefault(t=>t.OldTexture.DataId==s.OrigTextureId.DataId)?.NewTexture.DataId??s.OrigTextureId.DataId).ToArray();
                foreach(uint texture in textures.Where(t=>t!=0))Need(e.Read(texture) is SurfaceTexture,"Native donor references an invalid material texture.");
                route.Parts.Add(new(){Index=part.Index,ModelId=effectiveModel,SurfaceIds=mesh.Surfaces.Select(s=>s.DataId).ToArray(),EffectiveTextureIds=textures});
            }
            if(route.Parts.Count>0)result.Add(route);
        }
        return result;
    }

    public static ArmorProjectExport Export(Engine engine,ArmorBuilderDocument document,string newFolder,uint donorClothingTableId,ArmorProjectOptions? options=null)
    {
        ArmorGeometry.ValidateNative(document,engine);
        Need(document.Assignments.Count==document.Triangles.Count&&document.Assignments.All(a=>a.PartIndex>=0),"Some source triangles are unassigned. Assign every triangle to a permitted donor part before exporting; no geometry is silently discarded.");
        foreach(var pin in document.NativeRecordHashes)Need(Digest(Raw(engine,JsonFiles.Id(pin.Key)))==pin.Value,"A native body, pose or donor record changed since this armor session was created. Reopen the target from this DAT set.");
        options??=new();
        var donor=options.WorldReferenceWcid!=0?GetWorldDonor(engine,donorClothingTableId,options.WorldReferenceWcid):null;
        donor??=GetDonors(engine).SingleOrDefault(d=>d.ClothingTableId==donorClothingTableId)??GetWorldDonor(engine,donorClothingTableId)
            ??throw new InvalidDataException("Choose a verified native armor donor.");
        Need(donor.Routes.Any(r=>r.SetupId==document.SetupId),"The native donor has no actual route for this player body. Choose a compatible target; no race fallback is invented.");
        string folder=Path.GetFullPath(newFolder);Need(!Directory.Exists(folder)&&!File.Exists(folder),"Export requires a new isolated project folder.");
        Need(!folder.StartsWith(engine.Source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Do not export inside the source DAT folder.");
        var assigned=document.Parts.Where(p=>ArmorGeometry.GetPartFaces(document,p.Index).Count>0).ToArray();Need(assigned.Length>0,"Assign at least one source triangle to a native body part before exporting.");
        var allowedParts=donor.Routes.Single(r=>r.SetupId==document.SetupId).Parts.Select(p=>(int)p.Index).ToHashSet();Need(assigned.All(p=>allowedParts.Contains(p.Index)),"Assigned geometry exceeds this donor's native part coverage. Choose a donor covering those parts or reassign the triangles.");
        Need(options.PaletteByMaterial.Count==0||donor.SupportsAmuliPaletteAdapter,"Native palette conversion is currently limited to verified Amuli eight-band donors.");
        Need(options.PaletteByMaterial.Values.Select(p=>(p.Template,BitConverter.DoubleToInt64Bits(p.Shade))).Distinct().Count()<=1,"An armor item has one PaletteTemplate and Shade. Use the same palette/shade for every converted material.");
        Directory.CreateDirectory(folder);Directory.CreateDirectory(Path.Combine(folder,"records"));Directory.CreateDirectory(Path.Combine(folder,"armor"));
        var staging=new Staging(engine,folder);var project=staging.Project;
        var tableRecord=staging.Template(donorClothingTableId);project.RootId=tableRecord.Id;project.RootIds=[tableRecord.Id];
        var row=new ClothingBaseEdit{SetupId=JsonFiles.Hex(document.SetupId)};tableRecord.Clothing=[row];
        var originalTable=(ClothingTable)engine.Read(donorClothingTableId);var sourceRow=originalTable.ClothingBaseEffects[(QualifiedDataId<Setup>)document.SetupId];
        var setup=(Setup)engine.Read(document.SetupId);var nativeMaterials=new Dictionary<(uint,uint),string>();var importedMaterials=new Dictionary<int,string>();
        string NativeMaterial(uint surfaceId,uint effectiveTexture)
        {
            var key=(surfaceId,effectiveTexture);if(nativeMaterials.TryGetValue(key,out string? old))return old;
            var surface=(Surface)engine.Read(surfaceId);var record=staging.Template(surfaceId);record.Material=new(){TextureId=JsonFiles.Hex(effectiveTexture),PaletteId=JsonFiles.Hex(surface.OrigPaletteId),Translucency=surface.Translucency,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse};
            if(effectiveTexture!=0)record.Material.TextureId=staging.NativeTexture(effectiveTexture).Id;
            // Keep original actor palette identity external; a private OrigPaletteId would prevent actor recoloring.
            nativeMaterials.Add(key,record.Id);return record.Id;
        }
        string ImportedMaterial(int index,uint fallback)
        {
            if(importedMaterials.TryGetValue(index,out string? old))return old;
            var material=document.Materials.SingleOrDefault(m=>m.Index==index)??throw new InvalidDataException($"Source material {index} is missing.");
            uint sid=material.NativeSurfaceId!=0?material.NativeSurfaceId:fallback;var surface=(Surface)engine.Read(sid);
            if(material.UseNativeTexture||string.IsNullOrWhiteSpace(material.TexturePath))
            {
                uint effective=material.NativeSurfaceId!=0?material.NativeTextureId:surface.OrigTextureId;
                string kept=NativeMaterial(sid,effective);importedMaterials.Add(index,kept);return kept;
            }
            string png=Path.GetFullPath(material.TexturePath);Need(File.Exists(png),"A material PNG is missing.");
            if(!string.IsNullOrEmpty(material.TextureSHA256))Need(Engine.Hash(png)==material.TextureSHA256,"A source material PNG changed after import; reload it.");
            var record=staging.Template(sid);record.GuidedSurfaceType=(uint)((surface.Type&~(SurfaceType.Base1Solid|SurfaceType.Base1ClipMap))|SurfaceType.Base1Image);record.Material=new(){TextureId="",PaletteId="0x00000000",Translucency=0,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse};
            uint tx=surface.OrigTextureId;if(tx==0)tx=((GfxObj)engine.Read(setup.Parts[9])).Surfaces.Select(s=>(Surface)engine.Read(s)).Select(s=>s.OrigTextureId.DataId).First(t=>t!=0);
            var texture=staging.Template(tx);var nativeTexture=(SurfaceTexture)engine.Read(tx);Need(nativeTexture.Textures.Count>0,"The material template has no native image.");
            var image=staging.Template(nativeTexture.Textures[0]);string sourcePng=$"armor/material-{index}-source.png";File.Copy(png,Engine.SafePath(folder,sourcePng));image.Texture=sourcePng;image.TextureHash=null;image.GuidedTrueColor=true;image.GuidedPaletteId="0x00000000";
            if(options.PaletteByMaterial.TryGetValue(index,out var paletteInput))
            {
                var preset=PaletteAdapter.LoadPreset(engine,donorClothingTableId);byte[] mask=File.ReadAllBytes(paletteInput.MaskPath);var pixels=PixelImage.LoadPng(png);var converted=paletteInput.Converted??PaletteAdapter.Convert(engine,preset,pixels,mask,paletteInput.BasisTemplate,paletteInput.BasisShade);
                Need(converted.PresetSignature==preset.Signature&&converted.SourcePixelsSHA256==Digest(pixels.Bgra)&&converted.RegionsSHA256==Digest(mask)&&converted.Width==pixels.Width&&converted.Height==pixels.Height&&converted.BasisTemplate==paletteInput.BasisTemplate&&converted.BasisShade==paletteInput.BasisShade,"The cached conversion no longer matches this material, mask or native basis. Convert it again before exporting.");
                var selectedPreview=PaletteAdapter.Decode(converted.Indices,pixels.Width,pixels.Height,PaletteAdapter.ResolvePalette(engine,preset,paletteInput.Template,paletteInput.Shade));
                string prefix=$"armor/material-{index}";File.WriteAllBytes(Engine.SafePath(folder,prefix+".index16"),converted.Indices);File.WriteAllBytes(Engine.SafePath(folder,prefix+".regions"),mask);selectedPreview.SavePng(Engine.SafePath(folder,prefix+"-preview.png"));
                image.ArmorIndexedImage=new(){Indices=prefix+".index16",IndicesSHA256=Digest(converted.Indices),Regions=prefix+".regions",RegionsSHA256=Digest(mask),SourcePng=sourcePng,SourcePngSHA256=Engine.Hash(png),PreviewPng=prefix+"-preview.png",PreviewPngSHA256=Engine.Hash(Engine.SafePath(folder,prefix+"-preview.png")),PresetSignature=preset.Signature,DonorClothingTableId=donorClothingTableId,Width=pixels.Width,Height=pixels.Height,Template=paletteInput.Template,Shade=paletteInput.Shade,BasisTemplate=converted.BasisTemplate,BasisShade=converted.BasisShade};
                image.GuidedPaletteId="0x0400007E";record.Material.PaletteId="0x0400007E";
            }
            texture.GuidedImages=[image.Id];record.Material.TextureId=texture.Id;importedMaterials.Add(index,record.Id);return record.Id;
        }
        foreach(var part in assigned)
        {
            Need(part.Index>=0&&part.Index<setup.Parts.Count,"Assigned native part is outside the player Setup.");
            var sourcePart=sourceRow.CloObjectEffects.FirstOrDefault(p=>p.Index==part.Index);uint templateModel=sourcePart!=null&&sourcePart.ModelId!=0?sourcePart.ModelId.DataId:setup.Parts[part.Index].DataId;
            Need(templateModel!=0,"The selected native part has no safe mesh template.");var template=(GfxObj)engine.Read(templateModel);Need(template.Surfaces.Count>0,"The native part has no material template.");
            var faces=new List<Meshes.Face>();var surfaces=new List<string>();
            if(document.PreserveBodyUnderlay&&part.PreserveBodyUnderlay)
            {
                var native=(GfxObj)engine.Read(setup.Parts[part.Index]);foreach(var sid in native.Surfaces){var sf=(Surface)engine.Read(sid);surfaces.Add(NativeMaterial(sid,sf.OrigTextureId));}
                faces.AddRange(NativeFaces(native));
            }
            var armor=ArmorGeometry.GetPartFaces(document,part.Index);var materialMap=new Dictionary<short,short>();foreach(short material in armor.Select(f=>f.Material).Distinct()){materialMap[material]=checked((short)surfaces.Count);surfaces.Add(ImportedMaterial(material,template.Surfaces[0]));}
            faces.AddRange(armor.Select(f=>f with{Material=materialMap[f.Material]}));
            var mesh=staging.Template(templateModel);mesh.GuidedSurfaces=surfaces;mesh.Mesh=$"armor/part-{part.Index}.obj";mesh.MeshHash=null;WriteFaces(Engine.SafePath(folder,mesh.Mesh),faces);
            row.Parts.Add(new(){Index=(uint)part.Index,ModelId=mesh.Id,TextureSwaps=[]});
        }
        Need(project.Records.All(r=>r.Kind!=nameof(Setup)),"A clothing project must not clone a player Setup.");
        var warnings=new List<string>{"Each assigned native body part is one rigid replacement; no skeletal weights, new bones or cloth simulation are created.","Coverage and equipment slots belong to the item definition. Use the donor coverage as a starting point; overlapping armor or another replacement of the same body part can supersede this model.","Only the selected target Setup is supported by this project. Other races need separately fitted routes.","Keeping the native body beneath an armor shell prevents missing exposed skin, but tight or intersecting shells may clip; inspect the animated preview."};
        if(!(document.PreserveBodyUnderlay&&assigned.All(p=>p.PreserveBodyUnderlay)))warnings.Add("Native body underlay is disabled for one or more replaced parts. Any uncovered skin in those parts will disappear unless included in your imported geometry.");
        if(options.PaletteByMaterial.Count==0)warnings.Add("Custom PNGs are truecolor. Native donor palette groups are preserved, but truecolor pixels do not recolor until explicitly converted using verified native bands.");
        else warnings.Add($"For the reviewed indexed appearance, set the armor item's PaletteTemplate Int3 to {options.PaletteByMaterial.Values.First().Template} and Shade Float12 to {options.PaletteByMaterial.Values.First().Shade.ToString("R",CultureInfo.InvariantCulture)}. Keep the player's native palette base; this project does not set or replace an actor PaletteBase DID.");
        project.Notes.AddRange(warnings);project.Notes.Add("Native actor palette identity is retained; no private palette is substituted for the player base. No player Setup or existing family record is modified.");
        JsonFiles.Write(Path.Combine(folder,"project.json"),project);
        var staged=engine.PreviewObjects(folder);var ct=(ClothingTable)staged[JsonFiles.Id(tableRecord.Id)];Need(ct.ClothingBaseEffects.Count==1&&ct.ClothingBaseEffects.Keys.Single().DataId==document.SetupId,"Private clothing key differs from the target player Setup.");
        var normalized=Copy(ct);normalized.Id=originalTable.Id;normalized.ClothingBaseEffects=Copy(originalTable).ClothingBaseEffects;Need(Engine.Pack(normalized).SequenceEqual(Engine.Pack(originalTable)),"Native palette groups or unexposed clothing fields changed.");
        foreach(var obj in staged.Values){var round=RecordCodec.Create(engine.Dats.Portal,obj.Id);round.Unpack(new DatBinReader(Engine.Pack(obj)));Need(Engine.Pack(round).SequenceEqual(Engine.Pack(obj)),"A staged native record failed typed roundtrip.");}
        var guidance=new{Version=1,Passed=true,Mode="ActorArmor",SourceDatHashes=project.SourceHashes,Donor=donor,TargetSetup=JsonFiles.Hex(document.SetupId),ClothingBaseId=tableRecord.Id,AssignedParts=assigned.Select(p=>p.Index).ToArray(),PreserveBodyUnderlay=document.PreserveBodyUnderlay,PerPartUnderlay=assigned.Select(p=>new{p.Index,p.PreserveBodyUnderlay}),NativePaletteEffectsExact=true,PlayerSetupStaged=false,NoDatWritten=true,PaletteControls=options.PaletteByMaterial.Select(p=>new{Material=p.Key,p.Value.Template,p.Value.Shade}),Warnings=warnings};JsonFiles.Write(Path.Combine(folder,"armor-project.json"),guidance);
        File.WriteAllText(Path.Combine(folder,"ARMOR-README.txt"),$"{donor.Name} clothing project\nTarget: {document.SetupId:X8}\nStaged CBE: {tableRecord.Id}\nNative donor WCID: {donor.SourceWcid}\nCoverage mask: {donor.CoverageMask?.ToString()??"not supplied; inspect the source item definition"}\n\n"+string.Join("\n",warnings)+"\n\nBuild using Studio's normal clone/new-ID mode. Use the remapped ClothingTable ID as item DID7. This project does not grant or equip an item, change gameplay values, or edit a live DAT.\n");
        return new(){ProjectFolder=folder,ClothingTableId=JsonFiles.Id(tableRecord.Id),ReplacedParts=assigned.Select(p=>p.Index).ToArray(),Warnings=warnings,RecordCount=project.Records.Count};
    }

    internal static void ApplyRecordEdits(Engine engine,DBObj obj,AssetRecord record,string folder)
    {
        if(record.ArmorIndexedImage is not { } edit)return;
        Need(obj is RenderSurface,"Armor indexed edit must target an image.");Need(edit.DonorClothingTableId is 0x100001A1 or 0x100001A0,"Only verified Amuli native palettes are supported for actor armor.");
        var preset=PaletteAdapter.LoadPreset(engine,edit.DonorClothingTableId);Need(preset.Signature==edit.PresetSignature,"Native Amuli palette records changed after conversion.");
        byte[] indices=File.ReadAllBytes(Engine.SafePath(folder,edit.Indices)),regions=File.ReadAllBytes(Engine.SafePath(folder,edit.Regions));Need(Digest(indices)==edit.IndicesSHA256&&Digest(regions)==edit.RegionsSHA256,"Armor indices/region mask changed; convert a new revision.");
        Need(Engine.Hash(Engine.SafePath(folder,edit.SourcePng))==edit.SourcePngSHA256&&Engine.Hash(Engine.SafePath(folder,edit.PreviewPng))==edit.PreviewPngSHA256,"Armor palette source or reviewed preview changed.");
        Need(indices.Length==checked(edit.Width*edit.Height*2)&&regions.Length==edit.Width*edit.Height,"Armor INDEX16 dimensions differ.");var used=preset.Bands.SelectMany(b=>Enumerable.Range(b.Offset,b.Count)).ToHashSet();
        for(int i=0;i<regions.Length;i++){int index=BinaryPrimitives.ReadUInt16LittleEndian(indices.AsSpan(i*2,2));Need(index<2048&&regions[i]<=8,"Armor index or region exceeds native bounds.");if(regions[i]==0)Need(!used.Contains(index),"Fixed pixel entered a mutable native band.");else{var band=preset.Bands.Single(b=>b.Index==regions[i]);Need(index>=band.Offset&&index<band.Offset+band.Count,"Armor index escaped its assigned native band.");}}
        var image=(RenderSurface)obj;image.Width=edit.Width;image.Height=edit.Height;image.Format=PixelFormat.PFID_INDEX16;image.SourceData=indices;image.DefaultPaletteId=0x0400007E;
    }
    private static T Copy<T>(T obj)where T:DBObj,new(){var n=new T();n.Unpack(new DatBinReader(Engine.Pack(obj)));return n;}
    internal static List<Meshes.Face> NativeFaces(GfxObj mesh)
    {
        var result=new List<Meshes.Face>();foreach(var p in mesh.Polygons.Values)
        {
            if(!p.Stippling.HasFlag(StipplingType.NoPos))Side(false);
            if(p.SidesType==CullMode.Clockwise&&!p.Stippling.HasFlag(StipplingType.NoNeg))Side(true);
            void Side(bool back)
            {
                var order=Enumerable.Range(0,p.VertexIds.Count);if(back)order=order.Reverse();var uvIndices=back?p.NegUVIndices:p.PosUVIndices;
                var corners=order.Select(i=>{var v=mesh.VertexArray.Vertices[(ushort)p.VertexIds[i]];var uv=i<uvIndices.Count&&uvIndices[i]<v.UVs.Count?v.UVs[uvIndices[i]]:new Vec2Duv();return new Meshes.Corner(v.Origin,back?-v.Normal:v.Normal,new(uv.U,uv.V));}).ToList();
                for(int i=1;i<corners.Count-1;i++)result.Add(new([corners[0],corners[i],corners[i+1]],back?p.NegSurface:p.PosSurface));
            }
        }
        return result;
    }
    internal static void WriteFaces(string path,IEnumerable<Meshes.Face> faces)
    {
        using var w=new StreamWriter(path,false,new UTF8Encoding(false));int n=1;string F(float f)=>f.ToString("R",CultureInfo.InvariantCulture);foreach(var f in faces){var ids=new List<int>();foreach(var c in f.Corners){w.WriteLine($"v {F(c.Position.X)} {F(c.Position.Y)} {F(c.Position.Z)}");w.WriteLine($"vt {F(c.UV.X)} {F(1-c.UV.Y)}");w.WriteLine($"vn {F(c.Normal.X)} {F(c.Normal.Y)} {F(c.Normal.Z)}");ids.Add(n++);}w.WriteLine($"usemtl ac_slot_{f.Material}");w.WriteLine("f "+string.Join(" ",ids.Select(i=>$"{i}/{i}/{i}")));}
    }
    private sealed class Staging
    {
        public readonly AssetProject Project=new();private readonly Engine engine;private readonly string folder;private readonly HashSet<uint> used=[];private readonly Dictionary<uint,AssetRecord> nativeTextures=[];private readonly Dictionary<uint,AssetRecord> nativeImages=[];
        public Staging(Engine e,string f){engine=e;folder=f;foreach(string n in Engine.DatNames.Take(2))Project.SourceHashes[n]=Engine.Hash(Path.Combine(e.Source,n));}
        public AssetRecord Template(uint source)
        {
            uint type=source>>24,baseId=type<<24,id=baseId|(type is 5 or 6 or 7?0x00FFFFFFu:0x0000FFFFu);while(id>baseId&&(used.Contains(id)||Engine.DatNames.Any(n=>engine.Database(n).Tree.HasFile(id))))id--;Need(id>baseId,"No private staging IDs available.");used.Add(id);var obj=engine.Read(source);string file=$"records/{id:X8}.bin";byte[] b=Raw(engine,source);File.WriteAllBytes(Engine.SafePath(folder,file),b);var r=new AssetRecord{Id=JsonFiles.Hex(id),SourceId=JsonFiles.Hex(source),Kind=obj.GetType().Name,Binary=file,BinaryHash=Digest(b)};Project.Records.Add(r);return r;
        }
        public AssetRecord NativeTexture(uint source)
        {
            if(nativeTextures.TryGetValue(source,out var kept))return kept;var record=Template(source);nativeTextures.Add(source,record);var tx=(SurfaceTexture)engine.Read(source);record.GuidedImages=[];foreach(uint id in tx.Textures.Select(p=>p.DataId)){if(!nativeImages.TryGetValue(id,out var image)){image=Template(id);nativeImages.Add(id,image);}record.GuidedImages.Add(image.Id);}return record;
        }
    }
}
