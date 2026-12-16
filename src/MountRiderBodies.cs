using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public sealed class MountRiderBody
{
    public string Key {get;set;}="";
    public string Name {get;set;}="";
    public uint SetupId {get;set;}
    public uint HeritageId {get;set;}
    public int Gender {get;set;}
    public int HairStyle {get;set;}
    public float NativeScale {get;set;}=1;
    public int PartCount {get;set;}
    public uint RawMotionTableId {get;set;}
    public uint MotionTableId {get;set;}
    public uint DefaultScriptId {get;set;}
    public uint PoseSourceSetupId {get;set;}
}

/// <summary>Actual retail CharGen bodies plus the eight current ACE barber variants; both Olthoi forms are excluded.</summary>
public static class MountRiderBodies
{
    public static IReadOnlyList<MountRiderBody> Load(string source){using var engine=new Engine(source);return Read(engine);}
    internal static List<MountRiderBody> Read(Engine engine)
    {
        if(!engine.Dats.Portal.TryGetFileBytes(0x0E000002,out var bytes))throw new InvalidDataException("The source CharGen table is missing.");
        var table=new CharGen();table.Unpack(new DatBinReader(bytes));var result=new List<MountRiderBody>();
        var setups=new HashSet<uint>();
        foreach(var heritage in table.HeritageGroups.OrderBy(p=>(uint)p.Key))
        {
            uint heritageId=(uint)heritage.Key;if(heritageId is 12 or 13||heritage.Value.Name.ToString().Contains("Olthoi",StringComparison.OrdinalIgnoreCase))continue;
            if(heritageId is <1 or >11)throw new InvalidDataException("An unknown playable heritage needs an explicit native-rig review.");
            foreach(var pair in heritage.Value.Genders.OrderBy(p=>p.Key))
            {
                var gender=pair.Value;uint baseSetup=gender.SetupId;
                Add(baseSetup,0,baseSetup);
                for(int index=0;index<gender.HairStyles.Count;index++)
                {
                    uint alternate=gender.HairStyles[index].AlternateSetup;
                    if(alternate!=0&&alternate!=uint.MaxValue)Add(alternate,index,alternate);
                }
                void Add(uint id,int hairStyle,uint poseSource)
                {
                    if(!setups.Add(id))return;
                    var setup=(Setup)engine.Read(id);
                    if(setup.Parts.Count is <1 or >255)throw new InvalidDataException("A playable rider body exceeds the retail object-description part range.");
                    string family=heritageId<=4?"human":heritageId switch{5=>"umbraen",6=>"gear-knight",7=>"tumerok",8=>"lugian",9=>"empyrean",10=>"penumbraen",11=>"undead",_=>throw new InvalidDataException()};
                    string sex=pair.Key==1?"male":"female";
                    string variant=id switch{0x02001A9C or 0x02001AA0=>"-skeleton",0x02001A9D or 0x02001AA1=>"-zombie",_=>id==baseSetup?"":"-"+id.ToString("x8")};
                    string label=family=="gear-knight"?"Gear Knight":char.ToUpperInvariant(family[0])+family[1..];
                    result.Add(new(){Key=family+"-"+sex+variant,Name=label+" "+sex+variant.Replace('-',' '),SetupId=id,HeritageId=heritageId,Gender=pair.Key,HairStyle=hairStyle,NativeScale=gender.Scale/100f,PartCount=setup.Parts.Count,RawMotionTableId=gender.MotionTable,MotionTableId=heritageId==9?(pair.Key==1?0x0900020Eu:0x0900020Du):gender.MotionTable,DefaultScriptId=setup.DefaultScript,PoseSourceSetupId=poseSource});
                }
            }
        }
        // These are accepted by current Player_Character.ValidHeritageSetups, not legacy Gen/morph aliases.
        foreach(var (id,canonical,suffix) in new (uint,uint,string)[]{
            (0x02001A5F,0x0200196F,"-no-crown"),(0x02001A5E,0x02001970,"-no-crown"),
            (0x02001A5D,0x0200196E,"-no-crown"),(0x02001A5C,0x0200196D,"-no-crown"),
            (0x02001A9E,0x02001A9C,"-no-flame"),(0x02001A96,0x02001A9D,"-no-flame"),
            (0x02001A9F,0x02001AA0,"-no-flame"),(0x02001AA2,0x02001AA1,"-no-flame")})
        {
            var basis=result.Single(r=>r.SetupId==canonical);var setup=(Setup)engine.Read(id);
            if(!setups.Add(id)||setup.Parts.Count!=basis.PartCount)throw new InvalidDataException("A legal no-crown/no-flame body does not match its reviewed source policy.");
            result.Add(new(){Key=basis.Key+suffix,Name=basis.Name+suffix.Replace('-',' '),SetupId=id,HeritageId=basis.HeritageId,Gender=basis.Gender,HairStyle=basis.HairStyle,NativeScale=basis.NativeScale,PartCount=setup.Parts.Count,RawMotionTableId=basis.RawMotionTableId,MotionTableId=basis.MotionTableId,DefaultScriptId=setup.DefaultScript,PoseSourceSetupId=canonical});
        }
        if(result.Count!=28||result.Any(r=>r.SetupId is 0x02001A20 or 0x02001A21))throw new InvalidDataException("Expected exactly28 reviewed playable rider bodies, excluding both Olthoi forms.");
        return result;
    }
}
