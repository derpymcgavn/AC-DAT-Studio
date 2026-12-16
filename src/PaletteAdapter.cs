using System.Buffers.Binary;
using System.Security.Cryptography;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed record PaletteAdapterBand(byte Index,string Name,int Offset,int Count)
{
    public byte ByteIndex=>Index;
}
public sealed record PaletteAdapterTemplate(uint Id,string Name);
public sealed class PaletteAdapterPreset
{
    public uint TableId{get;internal init;}
    public uint BasePaletteId{get;internal init;}
    public IReadOnlyList<PaletteAdapterBand> Bands{get;internal init;}=[];
    public IReadOnlyList<PaletteAdapterTemplate> Templates{get;internal init;}=[];
    public string Signature{get;internal init;}="";
    internal ClothingTable Table=null!;
    internal Palette Base=null!;
    internal Dictionary<uint,uint[]> Sets=[];
    internal Dictionary<uint,Palette> Palettes=[];
}
public sealed record PaletteAdapterResult(PixelImage Preview,byte[] Indices,double MeanError,int Width,int Height)
{
    public byte[] IndicesINDEX16bytes=>Indices;
    public uint BasisTemplate{get;internal init;}
    public double BasisShade{get;internal init;}
    public string PresetSignature{get;internal init;}="";
    public string SourcePixelsSHA256{get;internal init;}="";
    public string RegionsSHA256{get;internal init;}="";
}
public sealed class PaletteAdapterImageEdit
{
    public string Indices{get;set;}="";
    public string IndicesSHA256{get;set;}="";
    public string Regions{get;set;}="";
    public string RegionsSHA256{get;set;}="";
    public string PreviewSHA256{get;set;}="";
    public string BasePaletteId{get;set;}="";
    public string SourceBasePaletteId{get;set;}="";
    public string PresetTableId{get;set;}="";
    public string PresetSignature{get;set;}="";
    public int Width{get;set;}
    public int Height{get;set;}
    public uint BasisTemplate{get;set;}
    public double BasisShade{get;set;}
}
public sealed class PaletteAdapterClothingEdit
{
    public string SourceTableId{get;set;}="";
    public string RootSetupId{get;set;}="";
    public string SelfPaletteSetId{get;set;}="";
    public uint IconId{get;set;}
}
public sealed partial class AssetRecord
{
    public PaletteAdapterImageEdit? PaletteAdapterImage{get;set;}
    public PaletteAdapterClothingEdit? PaletteAdapterClothing{get;set;}
}

/// <summary>Native Amuli palette bands, opaque source quantization and isolated project staging.</summary>
public static class PaletteAdapter
{
    private const int Colors=2048;
    private static string Digest(byte[] bytes)=>System.Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] ReadRaw(Engine engine,uint id)
    {
        if(engine.Dats.Portal.TryGetFileBytes(id,out var bytes))return bytes;
        if(engine.Dats.HighRes.TryGetFileBytes(id,out bytes))return bytes;
        throw new InvalidDataException($"Missing source record {id:X8}.");
    }
    private static T Copy<T>(T obj) where T:DBObj,new(){var copy=new T();copy.Unpack(new DatBinReader(Engine.Pack(obj)));copy.Id=obj.Id;return copy;}
    private static void Need(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
    private static void Shade(double value)=>Need(double.IsFinite(value)&&value>=0&&value<=1,"Shade must be a finite number from 0 to 1.");
    private static void Dimensions(int w,int h)=>Need(w>0&&h>0&&w<=2048&&h<=2048&&(w&(w-1))==0&&(h&(h-1))==0,"Use power-of-two image dimensions up to 2048 pixels.");
    private static void Pixels(PixelImage image){Dimensions(image.Width,image.Height);Need(image.Bgra.Length==checked(image.Width*image.Height*4),"Image byte count does not match its dimensions.");}
    private static string TemplateName(uint n)=>n switch
    {
        0=>"Default / fixed palette",2=>"Blue",8=>"Green",13=>"Purple",14=>"Red",19=>"Copper",20=>"Silver",21=>"Gold",22=>"Aqua",24=>"Dark blue metal",27=>"Dark green metal",29=>"Dark red metal",39=>"Black",
        84=>"Dye: dark green",85=>"Dye: dark red",86=>"Dye: dark yellow",87=>"Dye: botched",88=>"Dye: winter blue",89=>"Dye: winter green",90=>"Dye: winter silver",91=>"Dye: spring blue",92=>"Dye: spring purple",93=>"Dye: spring black",_=>$"Palette {n}"
    };

    public static PaletteAdapterPreset LoadPreset(Engine engine,uint table=0x100001A1,uint @base=0x0400007E)
    {
        Need(table>>24==0x10&&@base>>24==4,"Choose a clothing table and base palette of the correct native types.");
        var c=Copy((ClothingTable)engine.Read(table));var p=Copy((Palette)engine.Read(@base));
        Need(p.Colors.Count==Colors,"The retail adapter requires a full 2048-color base palette.");
        var effects=c.ClothingSubPalEffects.Where(r=>r.Key!=0).ToArray();Need(effects.Length>0,"The chosen clothing table has no native color options.");
        var shape=effects[0].Value.CloSubPalettes.SelectMany(g=>g.Ranges).Select(r=>(Offset:checked((int)r.Offset),Count:checked((int)r.NumColors))).ToArray();
        Need(shape.Length==8,"This adapter preset needs the eight native Amuli color bands.");
        foreach(var e in effects)Need(e.Value.CloSubPalettes.SelectMany(g=>g.Ranges).Select(r=>((int)r.Offset,(int)r.NumColors)).SequenceEqual(shape),"All preset templates must share the same ordered color bands.");
        var occupied=new HashSet<int>();var bands=new List<PaletteAdapterBand>();
        for(int i=0;i<shape.Length;i++)
        {
            var b=shape[i];Need(b.Offset>=0&&b.Count>0&&b.Offset%8==0&&b.Count%8==0&&b.Offset+b.Count<=Colors,"Native bands must be nonempty, 8-aligned and within 2048 colors.");
            foreach(int index in Enumerable.Range(b.Offset,b.Count))Need(occupied.Add(index),"Native palette bands overlap.");
            bands.Add(new((byte)(i+1),i==0?"Primary color":$"Detail {i}",b.Offset,b.Count));
        }
        var sets=new Dictionary<uint,uint[]>();var palettes=new Dictionary<uint,Palette>{{@base,p}};
        var records=new SortedSet<uint>{table,@base};
        foreach(uint id in effects.SelectMany(e=>e.Value.CloSubPalettes).Select(g=>g.PaletteSet.DataId).Distinct())
        {
            Need(id>>24==0x0F,"Native color groups must reference palette sets.");var set=(PalSet)engine.Read(id);var ids=set.Palettes.Select(v=>v.DataId).ToArray();Need(ids.Length>0,"A native palette set is empty.");sets.Add(id,ids);records.Add(id);
            foreach(uint pal in ids){Need(pal>>24==4,"A native palette set references the wrong type.");if(!palettes.ContainsKey(pal)){var colors=Copy((Palette)engine.Read(pal));Need(colors.Colors.Count==Colors,"Every native color palette must contain 2048 entries.");palettes.Add(pal,colors);}records.Add(pal);}
        }
        using var signature=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(uint id in records){signature.AppendData(BitConverter.GetBytes(id));signature.AppendData(ReadRaw(engine,id));}
        return new(){TableId=table,BasePaletteId=@base,Bands=bands,Templates=new[]{new PaletteAdapterTemplate(0,TemplateName(0))}.Concat(effects.Select(e=>new PaletteAdapterTemplate(e.Key,TemplateName(e.Key)))).ToArray(),Signature=System.Convert.ToHexString(signature.GetHashAndReset()),Table=c,Base=p,Sets=sets,Palettes=palettes};
    }

    public static Palette ResolvePalette(Engine engine,PaletteAdapterPreset preset,uint template,double shade)
    {
        Shade(shade);var output=Copy(preset.Base);if(template==0)return output;
        Need(preset.Table.ClothingSubPalEffects.TryGetValue(template,out var effect),"That palette template is not part of this preset.");
        foreach(var group in effect!.CloSubPalettes)
        {
            var set=preset.Sets[group.PaletteSet.DataId];int pick=(int)((set.Length-.000001)*shade);var source=preset.Palettes[set[Math.Clamp(pick,0,set.Length-1)]];
            foreach(var range in group.Ranges)for(int i=(int)range.Offset;i<(int)(range.Offset+range.NumColors);i++){var c=source.Colors[i];output.Colors[i]=new ColorARGB{Alpha=c.Alpha,Red=c.Red,Green=c.Green,Blue=c.Blue};}
        }
        return output;
    }

    public static PaletteAdapterResult Convert(Engine engine,PaletteAdapterPreset preset,PixelImage source,byte[] regionMap,uint template,double shade)
    {
        Pixels(source);Need(regionMap.Length==source.Width*source.Height,"Region map must contain one byte per image pixel.");
        Need(Enumerable.Range(0,regionMap.Length).All(i=>source.Bgra[i*4+3]==255),"Palette conversion requires an opaque source image. Flatten transparency explicitly before converting.");
        var palette=ResolvePalette(engine,preset,template,shade);var dynamicIndices=preset.Bands.SelectMany(b=>Enumerable.Range(b.Offset,b.Count)).ToHashSet();
        var choices=new Dictionary<byte,int[]>{{0,Enumerable.Range(0,Colors).Where(i=>!dynamicIndices.Contains(i)&&palette.Colors[i].Alpha==255).ToArray()}};
        foreach(var b in preset.Bands)choices.Add(b.Index,Enumerable.Range(b.Offset,b.Count).Where(i=>palette.Colors[i].Alpha==255).ToArray());
        Need(regionMap.All(choices.ContainsKey),"Region map contains an unknown band ID.");Need(choices.Values.All(c=>c.Length>0),"A palette region contains no opaque colors.");
        var trees=choices.ToDictionary(p=>p.Key,p=>ColorNode.Build(p.Value,palette,0)!);var cache=new Dictionary<uint,ushort>();var indices=new byte[checked(regionMap.Length*2)];double error=0;
        for(int i=0;i<regionMap.Length;i++)
        {
            int at=i*4,b=source.Bgra[at],g=source.Bgra[at+1],r=source.Bgra[at+2];uint key=(uint)(b|(g<<8)|(r<<16)|(regionMap[i]<<24));
            if(!cache.TryGetValue(key,out ushort index)){int best=-1,distance=int.MaxValue;trees[regionMap[i]].Nearest(r,g,b,palette,ref best,ref distance);index=checked((ushort)best);if(cache.Count<262144)cache.Add(key,index);}
            BinaryPrimitives.WriteUInt16LittleEndian(indices.AsSpan(i*2,2),index);var c=palette.Colors[index];error+=Math.Sqrt((r-c.Red)*(r-c.Red)+(g-c.Green)*(g-c.Green)+(b-c.Blue)*(b-c.Blue));
        }
        return new(Decode(indices,source.Width,source.Height,palette),indices,error/regionMap.Length,source.Width,source.Height){BasisTemplate=template,BasisShade=shade,PresetSignature=preset.Signature,SourcePixelsSHA256=Digest(source.Bgra),RegionsSHA256=Digest(regionMap)};
    }

    private sealed class ColorNode
    {
        private int index,axis;private ColorNode? left,right;
        private static int Channel(ColorARGB c,int a)=>a==0?c.Red:a==1?c.Green:c.Blue;
        internal static ColorNode? Build(int[] ids,Palette palette,int depth)
        {
            if(ids.Length==0)return null;int a=depth%3;var ordered=ids.OrderBy(i=>Channel(palette.Colors[i],a)).ThenBy(i=>i).ToArray();int mid=ordered.Length/2;
            return new(){index=ordered[mid],axis=a,left=Build(ordered[..mid],palette,depth+1),right=Build(ordered[(mid+1)..],palette,depth+1)};
        }
        internal void Nearest(int r,int g,int b,Palette palette,ref int best,ref int distance)
        {
            var c=palette.Colors[index];int d=(r-c.Red)*(r-c.Red)+(g-c.Green)*(g-c.Green)+(b-c.Blue)*(b-c.Blue);if(d<distance||(d==distance&&(best<0||index<best))){best=index;distance=d;}
            int delta=(axis==0?r:axis==1?g:b)-Channel(c,axis);var near=delta<0?left:right;var far=delta<0?right:left;near?.Nearest(r,g,b,palette,ref best,ref distance);if(delta*delta<=distance)far?.Nearest(r,g,b,palette,ref best,ref distance);
        }
    }

    public static PixelImage Decode(byte[] indices,int width,int height,Palette palette)
    {
        Dimensions(width,height);Need(palette.Colors.Count==Colors&&indices.Length==checked(width*height*2),"Decode requires a 2048-color palette and exact INDEX16 byte count.");var pixels=new byte[checked(width*height*4)];
        for(int i=0;i<width*height;i++){int index=BinaryPrimitives.ReadUInt16LittleEndian(indices.AsSpan(i*2,2));Need(index<Colors,"INDEX16 color index exceeds the retail 2048-color limit.");var c=palette.Colors[index];pixels[i*4]=c.Blue;pixels[i*4+1]=c.Green;pixels[i*4+2]=c.Red;pixels[i*4+3]=c.Alpha;}
        return new(width,height,pixels);
    }
    public static bool[] SelectSimilar(PixelImage image,int x,int y,int tolerance)
    {
        Pixels(image);Need(x>=0&&x<image.Width&&y>=0&&y<image.Height&&tolerance>=0&&tolerance<=255,"Choose a pixel inside the image and a tolerance from 0 to 255.");var selection=new bool[image.Width*image.Height];int sample=(y*image.Width+x)*4;
        for(int i=0;i<selection.Length;i++)
        {
            int at=i*4;
            selection[i]=Math.Abs(image.Bgra[at]-image.Bgra[sample])<=tolerance&&Math.Abs(image.Bgra[at+1]-image.Bgra[sample+1])<=tolerance&&Math.Abs(image.Bgra[at+2]-image.Bgra[sample+2])<=tolerance&&Math.Abs(image.Bgra[at+3]-image.Bgra[sample+3])<=tolerance;
        }
        return selection;
    }
    public static void AssignSelection(byte[] map,bool[] selected,byte band)
    {
        Need(map.Length==selected.Length&&band<=8,"Selection and region map must have the same size, with band IDs from 0 to 8.");for(int i=0;i<map.Length;i++)if(selected[i])map[i]=band;
    }

    public static object ApplyToProject(string source,string projectFolder,uint imageId,string sourcePng,byte[] map,uint template,double shade,PaletteAdapterResult? converted=null,uint? rootSetupId=null)
    {
        Need(imageId>>24 is 6 or 7,"Choose an existing native image ID (06 or 07).");
        using var engine=new Engine(source);var preset=LoadPreset(engine);var pixels=PixelImage.LoadPng(sourcePng);Pixels(pixels);Shade(shade);
        _=ResolvePalette(engine,preset,template,shade);converted??=Convert(engine,preset,pixels,map,template,shade);
        Need(converted.PresetSignature==preset.Signature&&converted.SourcePixelsSHA256==Digest(pixels.Bgra)&&converted.RegionsSHA256==Digest(map)&&converted.Width==pixels.Width&&converted.Height==pixels.Height,"The converted preview no longer matches the source, region map or native preset. Convert it again before exporting.");
        ValidateIndices(converted.Indices,map,preset,pixels.Width,pixels.Height);
        projectFolder=Path.GetFullPath(projectFolder);string projectPath=Path.Combine(projectFolder,"project.json");
        var project=File.Exists(projectPath)?JsonFiles.Read<AssetProject>(projectPath):engine.Export(rootSetupId??imageId,projectFolder);
        Need(!project.RecordWorkspace,"Use a standard asset project for palette conversion.");Need(!project.Records.Any(r=>r.PaletteAdapterImage!=null),"This project already has a palette conversion. Export a new revision to preserve it.");
        uint root=JsonFiles.Id(project.RootId);rootSetupId??=root>>24==2?root:null;
        var imageRecord=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==imageId);Need(imageRecord!=null&&imageRecord.Kind==nameof(RenderSurface),"The selected image is not part of this setup/project. Export its containing Setup or leave the Setup field blank.");
        if(rootSetupId.HasValue)Need(project.Records.Any(r=>JsonFiles.Id(r.Id)==rootSetupId.Value&&r.Kind==nameof(Setup)),"The requested Setup must be included in this asset project.");
        var existing=engine.PreviewObjects(projectFolder);
        string relative="palette-adapter";string assets=Engine.SafePath(projectFolder,relative);Need(!Directory.Exists(assets),"The project already contains palette-adapter files; choose a new export folder.");Directory.CreateDirectory(assets);
        string Rel(string n)=>relative+"/"+n;void Bytes(string n,byte[] b)=>File.WriteAllBytes(Engine.SafePath(projectFolder,Rel(n)),b);
        File.Copy(sourcePng,Engine.SafePath(projectFolder,Rel("source.png")));Bytes("regions.bin",map);Bytes("indices.index16",converted.Indices);
        var preview=Decode(converted.Indices,pixels.Width,pixels.Height,ResolvePalette(engine,preset,template,shade));preview.SavePng(Engine.SafePath(projectFolder,Rel("preview.png")));
        // Always isolate the CURRENT reviewed preview palette. An image-only project
        // has no runtime clothing effect to reconstruct a nonzero template for it.
        uint privateBase=Unused(engine,project,4);var baseRecord=Template(engine,project,projectFolder,preset.BasePaletteId,privateBase);
        baseRecord.Palette=new(){Colors=ResolvePalette(engine,preset,template,shade).Colors.Select(PaletteEditing.FormatColor).ToList()};
        imageRecord!.Texture=Rel("preview.png");imageRecord.TextureHash=Engine.Hash(Engine.SafePath(projectFolder,imageRecord.Texture));
        imageRecord.PaletteAdapterImage=new(){Indices=Rel("indices.index16"),IndicesSHA256=Digest(converted.Indices),Regions=Rel("regions.bin"),RegionsSHA256=Digest(map),PreviewSHA256=imageRecord.TextureHash,BasePaletteId=JsonFiles.Hex(privateBase),SourceBasePaletteId=JsonFiles.Hex(preset.BasePaletteId),PresetTableId=JsonFiles.Hex(preset.TableId),PresetSignature=preset.Signature,Width=pixels.Width,Height=pixels.Height,BasisTemplate=converted.BasisTemplate,BasisShade=converted.BasisShade};
        foreach(var record in project.Records.Where(r=>r.Kind==nameof(Surface)))
        {
            if(existing.GetValueOrDefault(JsonFiles.Id(record.Id)) is not Surface surface||surface.OrigTextureId==0)continue;
            var texture=existing.GetValueOrDefault(surface.OrigTextureId) as SurfaceTexture??engine.Read(surface.OrigTextureId) as SurfaceTexture;
            if(texture?.Textures.Any(id=>id.DataId==imageId)!=true)continue;
            record.Material??=new(){TextureId=JsonFiles.Hex(surface.OrigTextureId),Translucency=surface.Translucency,Luminosity=surface.Luminosity,Diffuse=surface.Diffuse};record.Material.PaletteId=JsonFiles.Hex(privateBase);
        }
        string? clothing=null;
        if(rootSetupId.HasValue)
        {
            uint setId=Unused(engine,project,0x0F);var set=Template(engine,project,projectFolder,preset.Sets.Keys.First(),setId);set.PaletteSet=new(){Palettes=[JsonFiles.Hex(privateBase)]};
            uint ctId=Unused(engine,project,0x10);var ct=Template(engine,project,projectFolder,preset.TableId,ctId);ct.PaletteAdapterClothing=new(){SourceTableId=JsonFiles.Hex(preset.TableId),RootSetupId=JsonFiles.Hex(rootSetupId.Value),SelfPaletteSetId=JsonFiles.Hex(setId)};clothing=ct.Id;project.RootIds.Add(ct.Id);
        }
        var guidance=new{Version=1,Mode=clothing==null?"ImageOnly":"ItemSetupPalette",ImageId=imageRecord.Id,BasePaletteId=baseRecord.Id,SourceBasePaletteId=JsonFiles.Hex(preset.BasePaletteId),ClothingBaseId=clothing,RootSetupId=rootSetupId.HasValue?JsonFiles.Hex(rootSetupId.Value):null,PaletteTemplate=0,Shade=shade,SelectedPaletteTemplate=template,SelectedShade=shade,QuantizedWithTemplate=converted.BasisTemplate,QuantizedWithShade=converted.BasisShade,IndicesSHA256=Digest(converted.Indices),AlphaPolicy="Opaque source required; native palette alpha is preserved",Instructions=clothing==null?"The private default palette reproduces the reviewed preview without a runtime clothing table. Build this image/palette component, then link the built image through its texture/material. Export a containing Setup to generate a private item clothing table.":"Use the build report's remapped Setup/BasePalette/ClothingBase IDs for the item. PaletteBase is DID6, ClothingBase DID7, PaletteTemplate Int3 defaults to0 (the reviewed private palette), and Shade is Float12. Native nonzero palette choices remain available. The clothing table targets only the item Setup and has no actor-body rows.",DatWritten=false};
        JsonFiles.Write(Engine.SafePath(projectFolder,Rel("binding-guidance.json")),guidance);project.Notes.Add("Native palette adapter: INDEX16 <2048, opaque input, region0 fixed; conversion basis and output default are recorded separately. No DAT or item definition written.");
        string pending=projectPath+".palette-"+Guid.NewGuid().ToString("N")+".tmp";JsonFiles.Write(pending,project);File.Move(pending,projectPath,true);return guidance;
    }

    private static AssetRecord Template(Engine engine,AssetProject project,string folder,uint sourceId,uint id)
    {
        var obj=engine.Read(sourceId);string file=$"palette-adapter/template_{id:X8}.bin";byte[] raw=ReadRaw(engine,sourceId);File.WriteAllBytes(Engine.SafePath(folder,file),raw);
        var record=new AssetRecord{Id=JsonFiles.Hex(id),SourceId=id==sourceId?null:JsonFiles.Hex(sourceId),Kind=obj.GetType().Name,Binary=file,BinaryHash=Digest(raw)};project.Records.Add(record);return record;
    }
    private static uint Unused(Engine engine,AssetProject project,uint type)
    {
        var used=project.Records.Select(r=>JsonFiles.Id(r.Id)).ToHashSet();uint start=type<<24;uint id=start|0xFFFF;
        while(id>start&&(used.Contains(id)||Engine.DatNames.Any(n=>engine.Database(n).Tree.HasFile(id))))id--;Need(id>start,"No unused private palette record ID is available.");return id;
    }
    private static void ValidateIndices(byte[] bytes,byte[] regions,PaletteAdapterPreset preset,int width,int height)
    {
        Dimensions(width,height);Need(bytes.Length==checked(width*height*2)&&regions.Length==width*height,"INDEX16/region byte counts differ from image dimensions.");var dynamicIndices=preset.Bands.SelectMany(b=>Enumerable.Range(b.Offset,b.Count)).ToHashSet();
        for(int i=0;i<regions.Length;i++){int index=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i*2,2));Need(index<Colors,"INDEX16 index exceeds the retail 2048-color limit.");if(regions[i]==0)Need(!dynamicIndices.Contains(index),"A fixed pixel uses a dyeable palette band.");else{var b=preset.Bands.SingleOrDefault(b=>b.Index==regions[i]);Need(b!=null&&index>=b.Offset&&index<b.Offset+b.Count,"An indexed pixel escapes its assigned native band.");}}
    }

    internal static void ApplyRecordEdits(Engine engine,DBObj obj,AssetRecord record,string folder,AssetProject project)
    {
        if(record.PaletteAdapterImage is { } edit)
        {
            Need(obj is RenderSurface,"Palette image conversion is attached to a non-image record.");var preset=LoadPreset(engine,JsonFiles.Id(edit.PresetTableId),JsonFiles.Id(edit.SourceBasePaletteId));Need(preset.Signature==edit.PresetSignature,"Native preset records changed after conversion.");
            uint baseId=JsonFiles.Id(edit.BasePaletteId);Need(baseId>>24==4&&project.Records.Any(r=>JsonFiles.Id(r.Id)==baseId&&r.Kind==nameof(Palette)),"The converted image must reference its staged private palette.");
            byte[] indices=File.ReadAllBytes(Engine.SafePath(folder,edit.Indices)),regions=File.ReadAllBytes(Engine.SafePath(folder,edit.Regions));Need(Digest(indices)==edit.IndicesSHA256&&Digest(regions)==edit.RegionsSHA256,"Converted indices or region map changed; convert a new revision.");
            Need(record.Texture!=null&&Engine.Hash(Engine.SafePath(folder,record.Texture))==edit.PreviewSHA256&&record.TextureAliases.All(a=>Engine.Hash(Engine.SafePath(folder,a.File))==a.Hash),"A converted preview or linked image was edited. Reopen the palette adapter instead of silently replacing its indices.");ValidateIndices(indices,regions,preset,edit.Width,edit.Height);
            var image=(RenderSurface)obj;image.Width=edit.Width;image.Height=edit.Height;image.Format=PixelFormat.PFID_INDEX16;image.DefaultPaletteId=JsonFiles.Id(edit.BasePaletteId);image.SourceData=indices;
        }
        if(record.PaletteAdapterClothing is { } binding)
        {
            Need(obj is ClothingTable,"Palette binding is attached to a non-clothing record.");uint source=JsonFiles.Id(binding.SourceTableId),setup=JsonFiles.Id(binding.RootSetupId),set=JsonFiles.Id(binding.SelfPaletteSetId);
            Need(source>>24==0x10&&setup>>24==2&&set>>24==0x0F&&(binding.IconId==0||binding.IconId>>24==6)&&JsonFiles.Id(record.SourceId??record.Id)==source,"Private item palette binding has invalid source/reference types.");
            var native=Copy((ClothingTable)engine.Read(source));var zero=Copy(native).ClothingSubPalEffects.Values.First();var group=zero.CloSubPalettes.First();group.PaletteSet=set;group.Ranges=native.ClothingSubPalEffects.Values.First().CloSubPalettes.SelectMany(g=>g.Ranges).ToList();zero.CloSubPalettes=[group];zero.Icon=binding.IconId;
            var table=(ClothingTable)obj;table.ClothingBaseEffects.Clear();table.ClothingBaseEffects.Add(setup,new ClothingBaseEffect{CloObjectEffects=[]});table.ClothingSubPalEffects.Clear();table.ClothingSubPalEffects.Add(0,zero);
            foreach(var row in native.ClothingSubPalEffects.Where(r=>r.Key!=0)){row.Value.Icon=binding.IconId;table.ClothingSubPalEffects.Add(row.Key,row.Value);}
        }
    }
    internal static void RemapItemSetupKeys(DBObj obj,AssetRecord? record,IReadOnlyDictionary<uint,uint> map)
    {
        if(obj is not ClothingTable table||record?.PaletteAdapterClothing==null)return;var rows=table.ClothingBaseEffects.ToArray();table.ClothingBaseEffects.Clear();foreach(var row in rows)table.ClothingBaseEffects.Add(map.GetValueOrDefault(row.Key,row.Key),row.Value);
    }
}
