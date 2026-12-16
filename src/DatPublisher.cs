using DatReaderWriter;
using DatReaderWriter.Lib.IO.DatBTree;
using DatReaderWriter.Enums;

namespace ACAssetTool;

public static class DatPublisher
{
    public static Dictionary<string,string> Publish(Engine engine,AssetProject project,string output,Dictionary<uint,byte[]> packed,Dictionary<uint,string> destinations,Dictionary<uint,uint> map,bool preserveIds,Action<string> log,IReadOnlySet<uint>? fixedOverrides=null)
    {
        if(fixedOverrides?.Any(id=>id!=RidingSkills.TableId||project.RecordWorkspace||project.RidingSkill?.Enabled!=true
            ||!packed.ContainsKey(id)||destinations.GetValueOrDefault(id)!="client_portal.dat"||map.GetValueOrDefault(id)!=id)==true)
            throw new InvalidDataException("Only an enabled Riding edit may replace the fixed portal skill table during an asset clone.");
        var parent=Path.GetDirectoryName(output)!;Directory.CreateDirectory(parent);
        var staging=Path.Combine(parent,".acstudio-build-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
        try
        {
            foreach(var name in Engine.DatNames){log($"Copying {name}…");File.Copy(Path.Combine(engine.Source,name),Path.Combine(staging,name));}
            var changes=new List<object>();
            foreach(var databaseName in Engine.DatNames)
            {
                var additions=packed.Where(p=>destinations[p.Key]==databaseName).ToArray();if(additions.Length==0)continue;
                var source=engine.Database(databaseName);
                var options=new DatDatabaseOptions {FilePath=Path.Combine(staging,databaseName),AccessType=DatAccessType.ReadWrite};
                using var allocator=new AssetBlockAllocator(options);
                var replaced=additions.Select(a=>a.Key).ToHashSet();
                var entries=source.Tree.Where(e=>!replaced.Contains(e.Id)).ToList();
                foreach(var pair in additions)
                {
                    bool exists=source.Tree.TryGetFile(pair.Key,out var original);
                    if(exists&&!preserveIds&&fixedOverrides?.Contains(pair.Key)!=true)throw new IOException($"ID collision at {pair.Key:X8}.");
                    var entry=exists?original:new DatBTreeFile {Id=pair.Key,Version=2,Iteration=source.Iteration.CurrentIteration};
                    entry.Offset=allocator.WriteBlock(pair.Value,pair.Value.Length);entry.Size=(uint)pair.Value.Length;entry.Date=DateTime.UtcNow;
                    entry.Flags&=~DatBTreeFileFlags.IsCompressed;entries.Add(entry);
                    changes.Add(new {Database=databaseName,Id=JsonFiles.Hex(pair.Key),Action=exists?"replace":"add",Bytes=pair.Value.Length});
                }
                log($"Writing {databaseName} index ({entries.Count:N0} records)…");DatIndexWriter.Write(allocator,entries);
            }
            using(var check=new Engine(staging))
            {
                foreach(var pair in packed)
                {
                    if(!check.Database(destinations[pair.Key]).TryGetFileBytes(pair.Key,out var bytes)||!bytes.SequenceEqual(pair.Value))throw new IOException($"Readback failed: {destinations[pair.Key]}:{pair.Key:X8}.");
                }
                foreach(var name in Engine.DatNames)
                {
                    log($"Verifying original {name} records…");var source=engine.Database(name);var built=check.Database(name);
                    foreach(var original in source.Tree)
                    {
                        if((preserveIds||fixedOverrides?.Contains(original.Id)==true)&&packed.ContainsKey(original.Id)&&destinations[original.Id]==name)continue;
                        if(!built.Tree.TryGetFile(original.Id,out var entry)||entry.Offset!=original.Offset||entry.Size!=original.Size||entry.Flags!=original.Flags||entry.Version!=original.Version||entry.RawDate!=original.RawDate||entry.Iteration!=original.Iteration)throw new IOException($"Original record metadata changed at {name}:{original.Id:X8}.");
                        if(!source.TryGetFileBytes(original.Id,out var a,false)||!built.TryGetFileBytes(original.Id,out var b,false)||!a.SequenceEqual(b))throw new IOException($"Original bytes changed at {name}:{original.Id:X8}.");
                    }
                }
            }
            var report=map.ToDictionary(p=>JsonFiles.Hex(p.Key),p=>JsonFiles.Hex(p.Value));
            JsonFiles.Write(Path.Combine(staging,"id-map.json"),report);
            JsonFiles.Write(Path.Combine(staging,"asset-locations.json"),destinations.ToDictionary(p=>JsonFiles.Hex(p.Key),p=>p.Value));
            JsonFiles.Write(Path.Combine(staging,"build-report.json"),new {Mode=preserveIds?"Edit existing IDs in DAT copies":fixedOverrides?.Count>0?"Clone private assets + edit fixed skill table":"Clone to new IDs",project.RootIds,project.RootId,FixedOverrides=fixedOverrides?.Select(JsonFiles.Hex).ToArray(),Changes=changes,SourceHashes=project.SourceHashes,Validation="Changed records read back byte-for-byte; every unchanged record and metadata retained. In-game validation remains required."});
            Directory.Move(staging,output);log($"Build complete: {packed.Count} records.");return report;
        }
        catch{File.WriteAllText(Path.Combine(staging,"BUILD-FAILED.txt"),"Incomplete build. Do not use these DAT files.");throw;}
    }
}
