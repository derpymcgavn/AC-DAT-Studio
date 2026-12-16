using DatReaderWriter.Types;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static class RecordWorkspace
{
    public static AssetProject Export(Engine engine,IEnumerable<uint> selected,string folder,string database,Action<string> log)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())throw new IOException("Choose an empty project folder.");
        Directory.CreateDirectory(folder);Directory.CreateDirectory(Path.Combine(folder,"records"));
        var ids=selected.Distinct().ToArray();if(ids.Length==0)throw new InvalidDataException("Select records first.");
        var project=new AssetProject {RootId=JsonFiles.Hex(ids[0]),RootIds=ids.Select(JsonFiles.Hex).ToList(),Database=database,RecordWorkspace=true};
        foreach(var name in Engine.DatNames)project.SourceHashes[name]=Engine.Hash(Path.Combine(engine.Source,name));
        var db=engine.Database(database);
        foreach(var id in ids)
        {
            if(!db.TryGetFileBytes(id,out var raw))throw new InvalidDataException($"Missing {database}:{id:X8}.");
            var record=new AssetRecord {Id=JsonFiles.Hex(id),Kind="RawRecord",Binary=$"records/{id:X8}.bin"};
            var path=Engine.SafePath(folder,record.Binary);File.WriteAllBytes(path,raw);record.BinaryHash=Engine.Hash(path);
            try
            {
                var typed=RecordCodec.Read(db,id);
                // Reject lossy parsers; the exact binary always remains available.
                if(!Engine.Pack(typed).SequenceEqual(raw))throw new InvalidDataException("Typed parser does not preserve the complete original byte stream.");
                var json=RecordCodec.Export(typed);RecordCodec.Apply(typed,json);
                if(!Engine.Pack(typed).SequenceEqual(raw))throw new InvalidDataException("Structured editing does not preserve the complete record.");
                record.Kind=typed.GetType().Name;record.RecordJson=$"records/{id:X8}.record.json";
                File.WriteAllText(Engine.SafePath(folder,record.RecordJson),json);record.RecordJsonHash=Engine.Hash(Engine.SafePath(folder,record.RecordJson));
            }
            catch(Exception ex)when(ex is not OutOfMemoryException)
            {project.Notes.Add($"{id:X8}: preserved as raw data: {ex.GetBaseException().Message}");}
            project.Records.Add(record);log($"Exported {database}:{id:X8} ({record.Kind})");
        }
        project.Notes.Add("Record workspaces edit existing IDs in DAT copies. Edit *.record.json for supported structured records. To replace raw bytes, set AllowBinaryEdit=true on that record and edit its binary file. Raw edits have byte-integrity validation only.");
        JsonFiles.Write(Path.Combine(folder,"project.json"),project);return project;
    }
    public static Dictionary<string,string> Build(Engine engine,AssetProject project,string folder,string output,bool preserveIds,Action<string> log)
    {
        if(!preserveIds)throw new InvalidDataException("A record workspace edits existing DAT IDs. Select 'Edit existing IDs in copies' to build it.");
        if(project.RidingSkill?.Enabled==true&&(project.Database!="client_portal.dat"||!project.Records.Any(r=>JsonFiles.Id(r.Id)==RidingSkills.TableId)))
            throw new InvalidDataException("An enabled Riding record workspace must contain the portal skill table.");
        foreach(var name in Engine.DatNames)
            if(!project.SourceHashes.TryGetValue(name,out var hash)||Engine.Hash(Path.Combine(engine.Source,name))!=hash)throw new InvalidDataException($"Source fingerprint differs: {name}.");
        var db=engine.Database(project.Database);var packed=new Dictionary<uint,byte[]>();var typedEdits=new Dictionary<uint,DBObj>();var seen=new HashSet<uint>();
        foreach(var record in project.Records)
        {
            uint id=JsonFiles.Id(record.Id);if(!seen.Add(id))throw new InvalidDataException($"Duplicate workspace ID {id:X8}.");if(!db.Tree.HasFile(id))throw new InvalidDataException($"Record workspace cannot add arbitrary IDs: {id:X8}.");
            if(!db.TryGetFileBytes(id,out var sourceBytes)||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sourceBytes))!=record.BinaryHash)throw new InvalidDataException($"Source record identity mismatch for {id:X8}: this preserved binary belongs to a different record.");
            var path=Engine.SafePath(folder,record.Binary);var raw=File.ReadAllBytes(path);bool rawChanged=Engine.Hash(path)!=record.BinaryHash;
            bool jsonChanged=record.RecordJson!=null&&Engine.Hash(Engine.SafePath(folder,record.RecordJson))!=record.RecordJsonHash;
            bool particleEdit=record.Particle!=null||record.ParticleScript!=null||record.ParticleScriptTable!=null;
            if(particleEdit&&record.ParticleDocumentHash!=null&&record.RecordJson!=null&&Engine.Hash(Engine.SafePath(folder,record.RecordJson))!=record.ParticleDocumentHash)throw new InvalidDataException($"Structured record {id:X8} changed after the FX editor saved. Restore the JSON used by that FX save, or export a fresh project and reapply the desired edits. These conflicting edits cannot be merged automatically.");
            if(rawChanged&&!record.AllowBinaryEdit)throw new InvalidDataException($"Binary changed for {id:X8}. Enable AllowBinaryEdit for an intentional raw replacement.");
            if(rawChanged&&jsonChanged)throw new InvalidDataException($"Both raw bytes and structured JSON changed for {id:X8}. Choose one representation.");
            if(rawChanged&&particleEdit)throw new InvalidDataException($"Raw bytes and particle editor fields both changed for {id:X8}. Choose one workflow.");
            if(rawChanged)
            {
                DBObj? model=null;try{model=RecordCodec.Create(db,id);}catch(NotSupportedException){}
                if(model!=null&&model.HeaderFlags.HasFlag(DatReaderWriter.Enums.DBObjHeaderFlags.HasId)&&(raw.Length<4||BitConverter.ToUInt32(raw,0)!=id))throw new InvalidDataException($"Raw record header ID does not match its target {id:X8}.");
            }
            if(jsonChanged||particleEdit)
            {
                var value=RecordCodec.Read(db,id);
                if(jsonChanged)RecordCodec.Apply(value,File.ReadAllText(Engine.SafePath(folder,record.RecordJson!)));
                if(particleEdit)ParticleEditing.Apply(value,record);
                PaletteEditing.Validate(value);RigAnimationEditing.Validate(value);raw=Engine.Pack(value);
                typedEdits[id]=value;
                var check=RecordCodec.Create(db,id);check.Unpack(new DatBinReader(raw,db));
                if(!Engine.Pack(check).SequenceEqual(raw))throw new InvalidDataException($"Edited record failed binary round trip: {id:X8}.");
            }
            if(id==RidingSkills.TableId)RidingSkills.ValidateDefinition(engine,raw,project.RidingSkill);
            if((rawChanged||jsonChanged||particleEdit)&&!raw.SequenceEqual(sourceBytes)&&!packed.TryAdd(id,raw))throw new InvalidDataException($"Duplicate workspace ID {id:X8}.");
        }
        if(packed.Count==0)throw new InvalidDataException("No workspace records changed. Edit a record document before building.");
        engine.ValidateRecords(typedEdits);
        var destinations=packed.Keys.ToDictionary(id=>id,_=>project.Database);var map=packed.Keys.ToDictionary(id=>id,id=>id);
        return DatPublisher.Publish(engine,project,output,packed,destinations,map,true,log);
    }
}
