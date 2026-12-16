using System.Text.Json.Nodes;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public sealed class RidingSkillEdit
{
    public bool Enabled { get; set; } = true;
    public int Divisor { get; set; } = 3;
    public int TrainedCost { get; set; } = 4;
    // Native SkillBase stores the TOTAL specialization cost, including training.
    public int SpecializedCost { get; set; } = 8;
}

/// <summary>The client loads one fixed master table. Skill55 is added inside it, never cloned.</summary>
public static class RidingSkills
{
    public const uint TableId = 0x0E000004;
    public const uint SkillId = 55;

    public static RidingSkillEdit GetSettings(string projectFolder)
        => JsonFiles.Read<AssetProject>(Path.Combine(projectFolder,"project.json")).RidingSkill ?? new();

    public static void Validate(RidingSkillEdit settings)
    {
        if (settings.Divisor < 1 || settings.Divisor > 100) throw new InvalidDataException("The Riding divisor must be between 1 and 100.");
        if (settings.TrainedCost < 0 || settings.TrainedCost > 100) throw new InvalidDataException("Training must cost between 0 and 100 skill credits.");
        if (settings.SpecializedCost < settings.TrainedCost || settings.SpecializedCost > 100)
            throw new InvalidDataException("The total specialization cost must include training and be at most 100 credits.");
    }

    public static AssetProject CreateProject(string source,string folder,RidingSkillEdit settings)
    {
        Validate(settings);
        if(!settings.Enabled)throw new InvalidDataException("A new Riding project must enable Riding.");
        string destination=Path.GetFullPath(folder),sourcePath=Path.GetFullPath(source);
        bool Within(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(destination)||File.Exists(destination)) throw new IOException("Choose a NEW Riding project folder.");
        if (Within(destination,sourcePath)||Within(sourcePath,destination)) throw new IOException("Choose a Riding project outside the source DAT folder.");
        Engine.RejectReparseAncestors(destination);
        using var engine=new Engine(source);
        var project=RecordWorkspace.Export(engine,new[]{TableId},destination,"client_portal.dat",_=>{});
        Enable(source,destination,settings);
        return JsonFiles.Read<AssetProject>(Path.Combine(destination,"project.json"));
    }

    public static void Enable(string source,string projectFolder,RidingSkillEdit settings)
    {
        Validate(settings);
        if(!settings.Enabled) throw new InvalidDataException("This guide adds or updates Riding. To omit it from an asset build, clear the project's RidingSkill setting.");
        string folder=Path.GetFullPath(projectFolder),manifest=Path.Combine(folder,"project.json");
        Engine.RejectReparseAncestors(folder);
        var sourceFolder=Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if((folder+Path.DirectorySeparatorChar).StartsWith(sourceFolder,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Keep the editable project outside the source DAT folder.");
        string before=Engine.Hash(manifest);var project=JsonFiles.Read<AssetProject>(manifest);
        if(project.Version is not (1 or 2)) throw new InvalidDataException("Unsupported project version.");
        using var engine=new Engine(source);
        foreach(var name in project.RecordWorkspace?Engine.DatNames:Engine.DatNames.Take(2))
            if(!project.SourceHashes.TryGetValue(name,out var expected)||Engine.Hash(Path.Combine(engine.Source,name))!=expected)
                throw new InvalidDataException($"Source DAT differs from this project: {name}.");
        // Validate the fixed source table and slot before changing any project file.
        PrepareOverride(engine,settings);
        string? document=null,documentHash=null,nextDocument=null;
        if(project.RecordWorkspace)
        {
            if(project.Database!="client_portal.dat") throw new InvalidDataException("Riding belongs to the portal DAT skill table. Choose an asset project or create a new Riding project.");
            var record=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==TableId)
                ??throw new InvalidDataException("This record workspace has no skill table. Create a new Riding project instead.");
            if(record.RecordJson==null) throw new InvalidDataException("The skill table needs a lossless structured record document.");
            if(Engine.Hash(Engine.SafePath(folder,record.Binary))!=record.BinaryHash)
                throw new InvalidDataException("The preserved skill-table binary changed. Use one editing representation at a time.");
            document=Engine.SafePath(folder,record.RecordJson);documentHash=Engine.Hash(document);
            var node=JsonNode.Parse(File.ReadAllText(document))??throw new InvalidDataException("Empty skill table document.");
            ApplyRow(node,settings);nextDocument=node.ToJsonString(JsonFiles.Options);
            var model=RecordCodec.Read(engine.Dats.Portal,TableId);RecordCodec.Apply(model,nextDocument);
            RoundTrip(engine,Engine.Pack(model));
        }
        project.RidingSkill=new(){Enabled=true,Divisor=settings.Divisor,TrainedCost=settings.TrainedCost,SpecializedCost=settings.SpecializedCost};
        string temporary=manifest+".riding-"+Guid.NewGuid().ToString("N");JsonFiles.Write(temporary,project);
        if(Engine.Hash(manifest)!=before || document!=null&&Engine.Hash(document)!=documentHash)
            throw new IOException("The project changed while Riding was being prepared. Reload it and try again.");
        if(document!=null) File.WriteAllText(document,nextDocument);
        File.Move(temporary,manifest,true);
    }

    internal static byte[]? PrepareOverride(Engine engine,RidingSkillEdit? settings)
    {
        if(settings?.Enabled!=true)return null;Validate(settings);
        var model=RecordCodec.Read(engine.Dats.Portal,TableId);
        if(model is not SkillTable)throw new InvalidDataException("The fixed skill-table record has the wrong type.");
        if(!engine.Dats.Portal.TryGetFileBytes(TableId,out var original)||!Engine.Pack(model).SequenceEqual(original))
            throw new InvalidDataException("The source skill table is not losslessly editable.");
        var node=JsonNode.Parse(RecordCodec.Export(model))!;ApplyRow(node,settings);
        RecordCodec.Apply(model,node.ToJsonString(JsonFiles.Options));var bytes=Engine.Pack(model);RoundTrip(engine,bytes);return bytes;
    }

    private static void RoundTrip(Engine engine,byte[] bytes)
    {
        var check=RecordCodec.Create(engine.Dats.Portal,TableId);
        if(!check.Unpack(new DatBinReader(bytes,engine.Dats.Portal))||!Engine.Pack(check).SequenceEqual(bytes))
            throw new InvalidDataException("The Riding skill table failed its binary round trip.");
    }

    internal static void ValidateDefinition(Engine engine,byte[] bytes,RidingSkillEdit? settings)
    {
        if(settings?.Enabled!=true)return;Validate(settings);
        var model=RecordCodec.Create(engine.Dats.Portal,TableId);
        if(!model.Unpack(new DatBinReader(bytes,engine.Dats.Portal)))throw new InvalidDataException("Invalid Riding skill table.");
        var table=JsonNode.Parse(RecordCodec.Export(model))!;
        var row=table["$fields"]?["Skills"]?["$entries"]?.AsArray().SingleOrDefault(r=>r?["Key"]?.GetValue<uint>()==SkillId)?.DeepClone();
        ApplyRow(table,settings);
        var expected=table["$fields"]!["Skills"]!["$entries"]!.AsArray().Single(r=>r?["Key"]?.GetValue<uint>()==SkillId);
        if(row==null||!JsonNode.DeepEquals(row,expected))throw new InvalidDataException("The skill-table Riding row differs from the project's Riding settings. Save the Riding guide again to synchronize them before building.");
    }

    private static void ApplyRow(JsonNode table,RidingSkillEdit settings)
    {
        var rows=table["$fields"]?["Skills"]?["$entries"]?.AsArray()??throw new InvalidDataException("Missing master skill table entries.");
        var existing=rows.Where(r=>r?["Key"]?.GetValue<uint>()==SkillId).ToArray();
        if(existing.Length>1)throw new InvalidDataException("Duplicate skill55 entries.");
        JsonNode row;
        if(existing.Length==1)
        {
            row=existing[0]!;
            if(row["Value"]?["$fields"]?["Name"]?["$fields"]?["Value"]?.GetValue<string>()!="Riding")
                throw new InvalidDataException("Skill55 is already used by another skill. Riding will not replace it.");
        }
        else
        {
            row=rows.SingleOrDefault(r=>r?["Key"]?.GetValue<uint>()==24)?.DeepClone()
                ??throw new InvalidDataException("The source Run skill is missing.");
            row["Key"]=SkillId;rows.Add(row);
        }
        var fields=row["Value"]!["$fields"]!;
        fields["Name"]!["$fields"]!["Value"]="Riding";
        fields["Description"]!["$fields"]!["Value"]=$"Control a mount using (Strength + Coordination) / {settings.Divisor}. Riding adds a bounded temporary Run bonus while mounted. Run continues to affect mounted speed. Train Riding to raise it with experience; specialize for greater advancement.";
        fields["IconId"]="0x06000173";fields["TrainedCost"]=settings.TrainedCost;fields["SpecializedCost"]=settings.SpecializedCost;
        fields["Category"]=2;fields["ChargenUse"]=true;fields["MinLevel"]=1;
        var formula=fields["Formula"]!["$fields"]!;
        formula["AdditiveBonus"]=0;formula["Attribute1Multiplier"]=1;formula["Attribute2Multiplier"]=1;
        formula["Divisor"]=settings.Divisor;formula["Attribute1"]=1;formula["Attribute2"]=4;
    }

    internal static void WriteDefinition(string output,RidingSkillEdit? settings)
    {
        if(settings?.Enabled!=true)return;
        JsonFiles.Write(Path.Combine(output,"riding-skill.json"),new{Version=1,SkillId,MasterRecord=JsonFiles.Hex(TableId),Name="Riding",Formula=$"(Strength + Coordination) / {settings.Divisor}",settings.TrainedCost,SpecializedTotalCost=settings.SpecializedCost,AdditionalSpecializationCost=settings.SpecializedCost-settings.TrainedCost,UsableUntrained=true,RequiresMatchingAceBuild=true});
    }
}
