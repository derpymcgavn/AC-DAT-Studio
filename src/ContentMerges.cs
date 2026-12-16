using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class ContentMerges
{
    private static readonly System.Text.Json.JsonSerializerOptions Fields = new() { IncludeFields = true };
    public static bool IsMerge(string mode) => mode is "merge-script-table" or "merge-holding-locations";

    // Only the declared dictionary entries are copied. Every other native field is
    // retained from the source record, including body shape, motions and routes.
    public static DBObj Apply(DBObj original, DBObj patch, string mode, IReadOnlyList<uint> keys)
    {
        if (original.Id != patch.Id || keys.Count is < 1 or > 256 || keys.Distinct().Count() != keys.Count)
            throw new InvalidDataException("A native merge needs a matching record and unique declared keys.");
        var result = ContentPatcher.Parse(original.Id, Engine.Pack(original));
        if (mode == "merge-script-table" && result is PhysicsScriptTable target && patch is PhysicsScriptTable source)
        {
            foreach (uint key in keys)
            {
                var index = (PlayScript)key;
                if (!source.ScriptTable.TryGetValue(index, out var addition)) throw new InvalidDataException("Declared script merge key is missing.");
                if (target.ScriptTable.TryGetValue(index, out var existing) && !Same(existing, addition))
                    throw new InvalidDataException($"Native physics script key {key:X} is already used by a different effect.");
                target.ScriptTable[index] = addition;
            }
        }
        else if (mode == "merge-holding-locations" && result is Setup targetBody && patch is Setup sourceBody)
        {
            foreach (uint key in keys)
            {
                var index = (ParentLocation)key;
                if (!sourceBody.HoldingLocations.TryGetValue(index, out var addition)) throw new InvalidDataException("Declared body socket merge key is missing.");
                if (addition.PartId >= targetBody.Parts.Count) throw new InvalidDataException("Merged attachment socket points outside the native body.");
                if (targetBody.HoldingLocations.TryGetValue(index, out var existing) && !Same(existing, addition))
                    throw new InvalidDataException($"Native attachment socket {key:X} is already used by a different attachment.");
                targetBody.HoldingLocations[index] = addition;
            }
        }
        else throw new InvalidDataException("The native merge mode does not match the record type.");
        return ContentPatcher.Parse(result.Id, Engine.Pack(result));
    }

    private static bool Same(object a, object b) =>
        System.Text.Json.JsonSerializer.Serialize(a, Fields) ==
        System.Text.Json.JsonSerializer.Serialize(b, Fields);
}
