using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ACAssetTool;

/// <summary>Guarded appearance-only updates for existing native ACE item templates.</summary>
public static class ContentAppearanceSql
{
    public static string Render(string beforeJson, string afterJson)
    {
        _=ContentServerData.RenderInsertOnlySql(beforeJson); _=ContentServerData.RenderInsertOnlySql(afterJson);
        var before=JsonNode.Parse(beforeJson)!.AsObject();var after=JsonNode.Parse(afterJson)!.AsObject();
        foreach(string key in new[]{"Wcid","ClassName","WeenieType"})
            if(Canonical(before[key])!=Canonical(after[key]))throw new InvalidDataException("An appearance update must retain the native item identity.");
        uint wcid=after["Wcid"]!.GetValue<uint>();string className=after["ClassName"]!.GetValue<string>();int type=after["WeenieType"]!.GetValue<int>();
        var changes=new List<(string Table,int Property,string? Before,string After)>();
        foreach(string group in new[]{"DID","Int","Float","Bool","String","SpellBook"})
        {
            if(group is "Bool" or "String" or "SpellBook")
            {
                if(Canonical(before[group])!=Canonical(after[group]))throw new InvalidDataException($"An appearance update cannot change native {group} gameplay properties.");
                continue;
            }
            var old=before[group] as JsonObject??new JsonObject();var updated=after[group] as JsonObject??new JsonObject();
            foreach(string key in old.Select(p=>p.Key).Union(updated.Select(p=>p.Key)).OrderBy(k=>int.Parse(k,CultureInfo.InvariantCulture)))
            {
                if(Canonical(old[key])==Canonical(updated[key]))continue;
                int property=int.Parse(key,CultureInfo.InvariantCulture);
                bool allowed=group=="DID"&&ContentServerData.IsDatReference((uint)property,1)||group=="Int"&&property==3||group=="Float"&&property==12;
                if(!allowed||updated[key]==null)throw new InvalidDataException($"Only DAT appearance references, palette template and shade may change: {group}/{key}.");
                string table=group switch{"DID"=>"weenie_properties_d_i_d","Int"=>"weenie_properties_int",_=>"weenie_properties_float"};
                changes.Add((table,property,old[key]==null?null:Number(old[key]!),Number(updated[key]!)));
            }
        }
        if(changes.Count==0)throw new InvalidDataException("No native server appearance properties changed.");
        var guards=new List<string>{$"EXISTS(SELECT 1 FROM `weenie` WHERE `class_Id`={wcid} AND BINARY `class_Name`=BINARY {Text(className)} AND `type`={type})"};
        foreach(var change in changes)guards.Add(change.Before==null
            ?$"NOT EXISTS(SELECT 1 FROM `{change.Table}` WHERE `object_Id`={wcid} AND `type`={change.Property})"
            :$"EXISTS(SELECT 1 FROM `{change.Table}` WHERE `object_Id`={wcid} AND `type`={change.Property} AND `value`={change.Before})");
        var sql=new StringBuilder("-- Native item appearance update. Stats, spells, name and requirements remain unchanged.\n-- Review and import into the matching shard WORLD database; this application runs no SQL.\nSET NAMES utf8mb4 COLLATE utf8mb4_bin;\nSTART TRANSACTION;\nDROP TEMPORARY TABLE IF EXISTS `ac_appearance_guard`;\nCREATE TEMPORARY TABLE `ac_appearance_guard` (`ok` TINYINT NOT NULL CHECK (`ok`=1));\n");
        sql.AppendLine("INSERT INTO `ac_appearance_guard` SELECT IF("+string.Join(" AND ",guards)+",1,0);");
        foreach(var change in changes)
        {
            if(change.Before==null)sql.AppendLine($"INSERT INTO `{change.Table}` (`object_Id`,`type`,`value`) SELECT {wcid},{change.Property},{change.After} FROM `ac_appearance_guard` WHERE `ok`=1;");
            else sql.AppendLine($"UPDATE `{change.Table}` SET `value`={change.After} WHERE `object_Id`={wcid} AND `type`={change.Property} AND `value`={change.Before} AND EXISTS(SELECT 1 FROM `ac_appearance_guard` WHERE `ok`=1);");
        }
        sql.AppendLine("DROP TEMPORARY TABLE `ac_appearance_guard`;\nCOMMIT;");return sql.ToString();
    }

    private static string Number(JsonNode node)
    {
        double value=double.Parse(node.ToJsonString(),CultureInfo.InvariantCulture);if(!double.IsFinite(value))throw new InvalidDataException("Non-finite server property.");return value.ToString("R",CultureInfo.InvariantCulture);
    }
    private static string Text(string value)=>"CONVERT(0x"+Convert.ToHexString(Encoding.UTF8.GetBytes(value))+" USING utf8mb4)";
    private static string Canonical(JsonNode? node)
    {
        if(node==null)return "null";
        if(node is JsonObject obj)return obj.Count==0?"null":"{"+string.Join(",",obj.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>System.Text.Json.JsonSerializer.Serialize(p.Key)+":"+Canonical(p.Value)))+"}";
        if(node is JsonArray array)
        {
            if(array.Count==0)return "null";
            var values=array.Select(Canonical);if(array.All(n=>n is JsonObject item&&item.ContainsKey("Spell")))values=values.Order(StringComparer.Ordinal);
            return "["+string.Join(",",values)+"]";
        }
        if(double.TryParse(node.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double number))return number.ToString("R",CultureInfo.InvariantCulture);
        return node.ToJsonString();
    }
}
