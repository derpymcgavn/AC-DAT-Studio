using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DatReaderWriter;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.Attributes;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

// Generic editing is restricted to the concrete data types in the pinned DAT library.
// JSON never resolves arbitrary CLR type names or runs constructors outside that model.
public static class RecordCodec
{
    private static readonly DBObjTypeAttribute[] Definitions=typeof(DBObj).Assembly.GetTypes().Select(t=>t.GetCustomAttribute<DBObjTypeAttribute>()).OfType<DBObjTypeAttribute>().ToArray();
    private static readonly Dictionary<string,Type> DataTypes=typeof(DBObj).Assembly.GetTypes().Where(t=>!t.IsAbstract&&typeof(IPackable).IsAssignableFrom(t)).Concat(new[]{typeof(Vector2),typeof(Vector3),typeof(Vector4),typeof(Quaternion),typeof(Plane)}).ToDictionary(t=>t.FullName!,t=>t);
    public static DBObj Create(DatDatabase db,uint id)
    {
        var kind=db.TypeFromId(id);var definition=Definitions.FirstOrDefault(d=>d.DBObjType==kind&&d.DatFileType==db.Header.Type);
        if(definition==null)throw new NotSupportedException($"No typed parser for {id:X8} ({kind}). Raw record export remains available.");
        return (DBObj)Activator.CreateInstance(definition.Type)!;
    }
    public static DBObj Read(DatDatabase db,uint id)
    {
        if(!db.TryGetFileBytes(id,out var bytes))throw new InvalidDataException($"Missing record {id:X8}.");
        var value=Create(db,id);if(!value.Unpack(new DatBinReader(bytes,db)))throw new InvalidDataException("Record parser rejected this record.");value.Id=id;return value;
    }
    public static string Export(DBObj value)=>Write(value,0)!.ToJsonString(JsonFiles.Options);
    public static void Apply(DBObj value,string json)
    {
        var node=JsonNode.Parse(json,new JsonNodeOptions(),new JsonDocumentOptions { MaxDepth=128 })??throw new InvalidDataException("Empty record JSON.");
        ReadNode(node,value.GetType(),value,0); // Mutate only the supplied model, never its record ID.
    }
    private static JsonNode? Write(object? value,int depth)
    {
        if(depth>96)throw new InvalidDataException("Record graph is too deep for structured editing; use its preserved binary.");
        if(value==null)return null;var type=value.GetType();
        if(value is QualifiedDataId id)return JsonValue.Create(JsonFiles.Hex(id.DataId));
        if(type.IsPrimitive||type.IsEnum||value is string||value is decimal||value is Guid||value is DateTime||value is DateTimeOffset||value is TimeSpan)return JsonSerializer.SerializeToNode(value,type);
        if(value is byte[] bytes)return new JsonObject { ["$bytes"]=Convert.ToBase64String(bytes) };
        var node=new JsonObject { ["$type"]=type.FullName };
        if(value is IDictionary dictionary)
        {
            var entries=new JsonArray();foreach(DictionaryEntry pair in dictionary)entries.Add(new JsonObject { ["Key"]=Write(pair.Key,depth+1),["Value"]=Write(pair.Value,depth+1) });node["$entries"]=entries;
        }
        else if(value is IEnumerable sequence)
        {
            var items=new JsonArray();foreach(var item in sequence)items.Add(Write(item,depth+1));node["$items"]=items;return node;
        }
        var fields=new JsonObject();
        foreach(var field in type.GetFields(BindingFlags.Instance|BindingFlags.Public).Where(f=>!f.IsInitOnly))fields[field.Name]=Write(field.GetValue(value),depth+1);
        // BSP roots, child nodes, bounding spheres, and packable table bucket size are properties.
        foreach(var p in type.GetProperties(BindingFlags.Instance|BindingFlags.Public).Where(p=>p.CanRead&&p.SetMethod?.IsPublic==true&&p.GetIndexParameters().Length==0&&p.Name!="Id"&&p.Name!="DataCategory"))
            if(!fields.ContainsKey(p.Name))fields[p.Name]=Write(p.GetValue(value),depth+1);
        node["$fields"]=fields;return node;
    }
    private static object? ReadNode(JsonNode? node,Type expected,object? original,int depth)
    {
        if(depth>96)throw new InvalidDataException("Record graph exceeds the editor depth limit.");
        if(node==null){if(expected.IsValueType)throw new InvalidDataException($"Null is invalid for {expected.Name}.");return null;}
        if(typeof(QualifiedDataId).IsAssignableFrom(expected))
        {
            var id=(QualifiedDataId)Activator.CreateInstance(expected)!;id.DataId=JsonFiles.Id(node.GetValue<string>());
            var target=expected.GetGenericArguments().FirstOrDefault()?.GetCustomAttribute<DBObjTypeAttribute>();
            if(id.DataId!=0&&target!=null&&target.HasRangeData&&(id.DataId<target.FirstId||id.DataId>target.LastId))throw new InvalidDataException($"ID {id.DataId:X8} is outside the range for {target.Type.Name}.");
            return id;
        }
        if(expected.IsPrimitive||expected.IsEnum||expected==typeof(string)||expected==typeof(decimal)||expected==typeof(Guid)||expected==typeof(DateTime)||expected==typeof(DateTimeOffset)||expected==typeof(TimeSpan))return node.Deserialize(expected);
        if(expected==typeof(byte[]))return Convert.FromBase64String(node["$bytes"]!.GetValue<string>());
        var tag=node["$type"]?.GetValue<string>()??throw new InvalidDataException("Missing record data type.");
        Type actual=expected;
        if(tag!=expected.FullName)
        {
            if(!DataTypes.TryGetValue(tag,out actual!)||!expected.IsAssignableFrom(actual))throw new InvalidDataException($"Disallowed data type: {tag}.");
        }
        var value=original?.GetType()==actual?original:Construct(actual,node);
        if(value is IDictionary dictionary)
        {
            var pairTypes=actual.GetInterfaces().First(i=>i.IsGenericType&&i.GetGenericTypeDefinition()==typeof(IDictionary<,>)).GetGenericArguments();
            dictionary.Clear();var seen=new HashSet<string>();
            foreach(var entry in node["$entries"]!.AsArray())
            {
                var keyNode=entry!["Key"];
                var key=ReadNode(keyNode,pairTypes[0],null,depth+1)??throw new InvalidDataException("Null dictionary key.");
                var normalized=key is QualifiedDataId qualified?JsonFiles.Hex(qualified.DataId):key.ToString()??"null";
                if(!seen.Add(normalized))throw new InvalidDataException("Duplicate dictionary key in record JSON.");
                dictionary.Add(key,ReadNode(entry["Value"],pairTypes[1],null,depth+1));
            }
        }
        else if(value is IList list)
        {
            var items=node["$items"]!.AsArray();var element=actual.IsArray?actual.GetElementType()!:actual.GetInterfaces().First(i=>i.IsGenericType&&i.GetGenericTypeDefinition()==typeof(IList<>)).GetGenericArguments()[0];
            var old=list.Cast<object?>().ToArray();
            if(actual.IsArray)
            {
                var array=Array.CreateInstance(element,items.Count);for(int i=0;i<items.Count;i++)array.SetValue(ReadNode(items[i],element,i<old.Length?old[i]:null,depth+1),i);return array;
            }
            list.Clear();for(int i=0;i<items.Count;i++)list.Add(ReadNode(items[i],element,i<old.Length?old[i]:null,depth+1));return list;
        }
        var fields=node["$fields"]?.AsObject()??new JsonObject();
        foreach(var pair in fields)
        {
            var field=actual.GetField(pair.Key,BindingFlags.Instance|BindingFlags.Public);
            if(field!=null&&!field.IsInitOnly){field.SetValue(value,ReadNode(pair.Value,field.FieldType,field.GetValue(value),depth+1));continue;}
            var property=actual.GetProperty(pair.Key,BindingFlags.Instance|BindingFlags.Public);
            if(property?.SetMethod?.IsPublic==true&&property.Name is not ("Id" or "DataCategory")&&property.GetIndexParameters().Length==0)
            {property.SetValue(value,ReadNode(pair.Value,property.PropertyType,property.GetValue(value),depth+1));continue;}
            throw new InvalidDataException($"Unknown or read-only field {actual.Name}.{pair.Key}.");
        }
        return value;
    }
    private static object Construct(Type type,JsonNode node)
    {
        if(type.IsArray)return Array.CreateInstance(type.GetElementType()!,0);
        if(type==typeof(AnimationFrame))return new AnimationFrame((uint)(node["$fields"]?["Frames"]?["$items"]?.AsArray().Count??0));
        try{return Activator.CreateInstance(type)??throw new InvalidDataException("Cannot construct record data.");}
        catch(MissingMethodException){throw new InvalidDataException($"{type.Name} cannot be newly constructed by the generic editor. Retain its existing structure or use its specialist editor.");}
    }
}
