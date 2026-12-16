using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Types;

namespace ACAssetTool;

public sealed record ArmorWorldEntry(string Name,uint Wcid,uint SetupId,uint ClothingId,uint EquipMask,uint Coverage,
    uint Palette,double Shade,int Variants,bool IsArmor)
{
    public string Region
    {
        get
        {
            if ((EquipMask & 0x00200000) != 0) return "Shields";
            if ((EquipMask & 0x00000001) != 0) return "Head";
            if ((EquipMask & 0x08000000) != 0) return "Cloaks";
            if ((EquipMask & 0x00008000) != 0) return "Neck";
            if ((EquipMask & 0x00000202) != 0) return "Chest";
            if ((EquipMask & 0x00000404) != 0) return "Waist";
            if ((EquipMask & 0x00001838) != 0) return "Arms and hands";
            if ((EquipMask & 0x000061C0) != 0) return "Legs and feet";
            return "Other";
        }
    }
}

internal static class ArmorWorldCatalog
{
    private static readonly Lazy<ArmorWorldEntry[]> Catalog = new(() =>
    {
        using var stream = typeof(ArmorWorldCatalog).Assembly.GetManifestResourceStream("ACAssetTool.ArmorWorldCatalog.json")
            ?? throw new InvalidDataException("The bundled armor WorldObj catalog is missing.");
        return JsonSerializer.Deserialize<ArmorWorldEntry[]>(stream,JsonFiles.Options)
            ?? throw new InvalidDataException("The armor WorldObj catalog was empty.");
    });
    internal static IReadOnlyList<ArmorWorldEntry> Entries => Catalog.Value;

    internal static IReadOnlyList<ArmorWorldEntry> Available(Engine engine)
        => Entries.Where(entry=>Exists(engine,entry.SetupId)).ToArray();

    internal static ArmorWorldEntry[] Find(IReadOnlyList<ArmorWorldEntry> entries,string search,string? region,bool includeClothing=true)
    {
        var terms=search.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        return entries.Where(entry=>(includeClothing||entry.IsArmor)&&(region==null||entry.Region==region)
            &&terms.All(term=>Matches(entry,term))).ToArray();
    }

    internal static ClothingTable? GetClothing(Engine engine,ArmorWorldEntry entry)
        => entry.ClothingId >> 24==0x10&&Exists(engine,entry.ClothingId)?engine.Read(entry.ClothingId) as ClothingTable:null;

    internal static IReadOnlyList<MountRiderBody> WornBodies(ClothingTable? table,IReadOnlyList<MountRiderBody> bodies)
    {
        if(table==null)return [];
        var setups=table.ClothingBaseEffects.Where(pair=>pair.Value.CloObjectEffects.Count>0).Select(pair=>pair.Key.DataId).ToHashSet();
        return bodies.Where(body=>setups.Contains(body.SetupId)).ToArray();
    }

    internal static StudioPreview Preview(Engine engine,ArmorWorldEntry entry,ClothingTable? table,uint? wornBody=null)
    {
        uint setup=wornBody??entry.SetupId;
        bool hasRoute=table?.ClothingBaseEffects.Any(row=>row.Key.DataId==setup&&row.Value.CloObjectEffects.Count>0)==true;
        if(wornBody.HasValue&&!hasRoute)throw new InvalidDataException("This armor has no native route for the selected player body.");
        if(hasRoute)return StudioPreview.Load(engine,table!,setup,PreviewPalette(engine,table!,entry.Palette,entry.Shade));
        return StudioPreview.Load(engine,engine.Read(setup));
    }

    private static Dictionary<uint,DBObj>? PreviewPalette(Engine engine,ClothingTable table,uint template,double shade)
        => PreviewPalette(engine,[table],template,shade,preferLower:false);

    internal static Dictionary<uint,DBObj>? PreviewPalette(Engine engine,IEnumerable<ClothingTable> outfit,uint template,double shade,bool preferLower=true)
    {
        const uint paletteId=0x0400007E;
        var effects=outfit.Where(table=>table.ClothingSubPalEffects.ContainsKey(template))
            .SelectMany(table=>table.ClothingSubPalEffects[template].CloSubPalettes).ToArray();
        if(effects.Length==0||!Exists(engine,paletteId))return null;
        var basis=(Palette)engine.Read(paletteId);
        var composite=new Palette {Id=basis.Id,Colors=basis.Colors.ToList()};
        double value=double.IsFinite(shade)?Math.Clamp(shade,0,1):.5;
        foreach(var effect in effects)
        {
            if(!Exists(engine,effect.PaletteSet))continue;
            var set=(PalSet)engine.Read(effect.PaletteSet);
            if(set.Palettes.Count==0)continue;
            double entries=preferLower?set.Palettes.Count-.000001:set.Palettes.Count;
            int index=Math.Min(set.Palettes.Count-1,(int)(value*entries));
            uint chosenId=set.Palettes[index].DataId;
            if(!Exists(engine,chosenId))continue;
            var chosen=(Palette)engine.Read(chosenId);
            int length=Math.Min(composite.Colors.Count,chosen.Colors.Count);
            foreach(var range in effect.Ranges)
                for(int i=(int)range.Offset;i<Math.Min(length,range.Offset+range.NumColors);i++)
                    composite.Colors[i]=chosen.Colors[i];
        }
        return new() {[paletteId]=composite};
    }

    private static bool Matches(ArmorWorldEntry entry,string term)
    {
        if(entry.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||entry.Wcid.ToString()==term)return true;
        if(term.StartsWith("0x",StringComparison.OrdinalIgnoreCase))term=term[2..];
        return entry.SetupId.ToString("X8").StartsWith(term,StringComparison.OrdinalIgnoreCase)
            ||entry.ClothingId!=0&&entry.ClothingId.ToString("X8").StartsWith(term,StringComparison.OrdinalIgnoreCase);
    }

    private static bool Exists(Engine engine,uint id)=>engine.Dats.Portal.Tree.HasFile(id)||engine.Dats.HighRes.Tree.HasFile(id);
}
