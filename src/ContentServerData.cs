using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ACAssetTool;

/// <summary>Creates reviewable ACE WORLD import data. It never connects to a database.</summary>
public static class ContentServerData
{
    // These properties contain client DAT references. Motion/sound commands, spell IDs,
    // PlayScript selectors (30), WCIDs and handles are independent numeric namespaces.
    public static bool IsDatReference(uint property, uint value) => value != 0 &&
        (property is >= 1 and <= 18 or 22 or 50 or 51 or 52 or 9070 or 9071);
    public static void WriteInsertOnlySql(string remappedDefinitionPath, string outputSqlPath)
    {
        if (File.Exists(outputSqlPath) || Directory.Exists(outputSqlPath)) throw new IOException("Preserve the existing server SQL export.");
        File.WriteAllText(outputSqlPath, RenderInsertOnlySql(File.ReadAllText(remappedDefinitionPath)), new UTF8Encoding(false));
    }

    public static string RenderInsertOnlySql(string definitionJson)
    {
        using var document = JsonDocument.Parse(definitionJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected an ACE item definition object.");
        var supported = new HashSet<string>(["Wcid", "ClassName", "WeenieType", "DID", "Int", "Float", "Bool", "String", "SpellBook"], StringComparer.Ordinal);
        if (root.EnumerateObject().Any(p => !supported.Contains(p.Name)))
            throw new InvalidDataException("The server template contains unsupported fields; refusing to omit gameplay data.");
        uint wcid = root.GetProperty("Wcid").GetUInt32();
        if (wcid == 0) throw new InvalidDataException("The ACE template must have a nonzero WCID.");
        var className = root.GetProperty("ClassName").GetString();
        if (string.IsNullOrWhiteSpace(className) || className.Length > 100) throw new InvalidDataException("Invalid ACE class name.");
        int weenieType = root.GetProperty("WeenieType").GetInt32();
        if (weenieType is <= 0 or > 255) throw new InvalidDataException("Invalid ACE weenie type.");
        var sql = new StringBuilder();
        sql.AppendLine("-- Generated item data for the DAT IDs in this same content build.");
        sql.AppendLine("-- Review the WCID and properties before importing into the shard WORLD database.");
        sql.AppendLine("-- Inserts only: an existing WCID or class name aborts this transaction.");
        sql.AppendLine("SET NAMES utf8mb4 COLLATE utf8mb4_bin;");
        sql.AppendLine("START TRANSACTION;");
        sql.AppendLine("DROP TEMPORARY TABLE IF EXISTS `ac_content_guard`;");
        sql.AppendLine("CREATE TEMPORARY TABLE `ac_content_guard` (`ok` TINYINT NOT NULL CHECK (`ok`=1));");
        sql.AppendLine($"INSERT INTO `ac_content_guard` SELECT IF(NOT EXISTS(SELECT 1 FROM `weenie` WHERE `class_Id`={wcid} OR BINARY `class_Name`=BINARY {Text(className)}),1,0);");
        sql.AppendLine($"INSERT INTO `weenie` (`class_Id`,`class_Name`,`type`,`last_Modified`) SELECT {wcid},{Text(className)},{weenieType},UTC_TIMESTAMP() FROM `ac_content_guard` WHERE `ok`=1;");
        sql.AppendLine("SET @ac_content_created=ROW_COUNT();");
        Properties("Int", "weenie_properties_int", value => value.GetInt32().ToString(CultureInfo.InvariantCulture));
        Properties("DID", "weenie_properties_d_i_d", value => value.GetUInt32().ToString(CultureInfo.InvariantCulture));
        Properties("Float", "weenie_properties_float", value => Number(value.GetDouble()));
        Properties("Bool", "weenie_properties_bool", value => value.ValueKind switch
        { JsonValueKind.True => "1", JsonValueKind.False => "0", JsonValueKind.Number when value.GetInt32() is 0 or 1 => value.GetInt32().ToString(CultureInfo.InvariantCulture), _ => throw new InvalidDataException("Boolean properties must be true/false or 0/1.") });
        Properties("String", "weenie_properties_string", value => Text(value.GetString() ?? throw new InvalidDataException("String properties cannot be null.")));
        if (root.TryGetProperty("SpellBook", out var spells) && spells.ValueKind != JsonValueKind.Null)
        {
            if (spells.ValueKind != JsonValueKind.Array) throw new InvalidDataException("SpellBook must be an array or null.");
            var seenSpells = new HashSet<uint>();
            foreach (var spell in spells.EnumerateArray())
            {
                if (spell.ValueKind != JsonValueKind.Object || spell.EnumerateObject().Any(p => p.Name is not ("Spell" or "Probability")))
                    throw new InvalidDataException("Unsupported spell-book fields.");
                uint spellId = spell.GetProperty("Spell").GetUInt32();
                if (spellId == 0 || !seenSpells.Add(spellId)) throw new InvalidDataException("Spell IDs must be nonzero and unique.");
                sql.AppendLine($"INSERT INTO `weenie_properties_spell_book` (`object_Id`,`spell`,`probability`) SELECT {wcid},{spellId},{Number(spell.GetProperty("Probability").GetDouble())} WHERE @ac_content_created=1;");
            }
        }
        sql.AppendLine("DROP TEMPORARY TABLE `ac_content_guard`;");
        sql.AppendLine("COMMIT;");
        return sql.ToString();

        void Properties(string key, string table, Func<JsonElement, string> format)
        {
            if (!root.TryGetProperty(key, out var dictionary) || dictionary.ValueKind == JsonValueKind.Null) return;
            if (dictionary.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{key} properties must be an object keyed by property type.");
            var values = new SortedDictionary<int, string>();
            foreach (var item in dictionary.EnumerateObject())
            {
                if (!int.TryParse(item.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int type) || type is <= 0 or > 65535 || !values.TryAdd(type, format(item.Value)))
                    throw new InvalidDataException($"Invalid or duplicate {key} property type.");
            }
            foreach (var item in values) sql.AppendLine($"INSERT INTO `{table}` (`object_Id`,`type`,`value`) SELECT {wcid},{item.Key},{item.Value} WHERE @ac_content_created=1;");
        }
    }
    private static string Text(string value) => value.Length == 0 ? "''" : "CONVERT(0x" + Convert.ToHexString(Encoding.UTF8.GetBytes(value)) + " USING utf8mb4)";
    private static string Number(double value) => double.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : throw new InvalidDataException("Float properties must be finite.");
}
