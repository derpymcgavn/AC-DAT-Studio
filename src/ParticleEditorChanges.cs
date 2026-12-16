using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;

namespace ACAssetTool;

public static partial class GuidedAssets
{
    /// <summary>Save one validated emitter with the same conflict-safe manifest undo as attachments.</summary>
    public static GuidedChangeResult SaveParticleEmitter(string source,string folder,uint emitterId,ParticleEdit edit,string expectedParticleSnapshot,string? expectedDocumentHash)
    {
        var manifest=Path.Combine(folder,"project.json");var originalHash=Engine.Hash(manifest);var project=JsonFiles.Read<AssetProject>(manifest);
        var record=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==emitterId&&r.Kind==nameof(ParticleEmitter))??throw new InvalidDataException("The project emitter no longer exists.");
        string? documentHash=record.RecordJson==null?null:Engine.Hash(Engine.SafePath(folder,record.RecordJson));
        if(documentHash!=expectedDocumentHash)throw new InvalidDataException("Structured record JSON changed while the editor was open. Restore matching JSON, or export a fresh project and reapply the edits.");
        if(JsonSerializer.Serialize(record.Particle,JsonFiles.Options)!=expectedParticleSnapshot)throw new InvalidDataException("This emitter was changed in another editor. Reopen it to review those changes before saving.");
        var binary=Engine.SafePath(folder,record.Binary);if(!record.AllowBinaryEdit&&Engine.Hash(binary)!=record.BinaryHash)throw new InvalidDataException("A preserved emitter binary changed; restore it before editing.");
        var candidate=new ParticleEmitter();candidate.Unpack(new DatBinReader(File.ReadAllBytes(binary)));candidate.Id=emitterId;
        if(record.RecordJson!=null&&documentHash!=record.RecordJsonHash)RecordCodec.Apply(candidate,File.ReadAllText(Engine.SafePath(folder,record.RecordJson)));
        ParticleEditing.Apply(candidate,record);
        ParticleEditing.Apply(candidate,new AssetRecord{Particle=edit});
        record.Particle=edit;record.ParticleDocumentHash=documentHash;
        using(var reader=new Engine(source))foreach(var name in Engine.DatNames.Take(2))if(!project.SourceHashes.TryGetValue(name,out var expected)||Engine.Hash(Path.Combine(reader.Source,name))!=expected)throw new InvalidDataException("The project source DAT fingerprints differ. Re-export before saving emitter edits.");
        var relative=$"guided/{Guid.NewGuid():N}/before-change.json";var backup=Engine.SafePath(folder,relative);Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(manifest,backup);if(Engine.Hash(backup)!=originalHash)throw new IOException("The project changed while saving the particle edit. Reload and try again.");
        var operation=Path.GetDirectoryName(backup)!;File.WriteAllText(Path.Combine(operation,"before-change.sha256"),originalHash);
        project.GuidedUndoFile=relative;project.Notes.Add($"Saved particle emitter {emitterId:X8}; source data remains unchanged.");
        var pending=Path.Combine(operation,"project.pending.json");JsonFiles.Write(pending,project);File.WriteAllText(Path.Combine(operation,"after-change.sha256"),Engine.Hash(pending));
        if(Engine.Hash(manifest)!=originalHash)throw new IOException("The project changed while saving the particle edit. Reload and try again.");
        File.Move(pending,manifest,true);
        return new GuidedChangeResult{Message="Particle settings saved with project undo. Build DAT copies to test them in the client.",ReplacedUses=1};
    }
}
