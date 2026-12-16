using System.Text.Json;

namespace ACAssetTool;

/// <summary>Editable per-clip tracks keep large multi-body manifests small.</summary>
public static class AnimationFrameDocuments
{
    public static int ExternalizeProject(string projectFolder)
    {
        string folder=Path.GetFullPath(projectFolder),manifest=Engine.SafePath(folder,"project.json"),before=Engine.Hash(manifest);
        var project=JsonFiles.Read<AssetProject>(manifest);int count=0;
        foreach(var record in project.Records.Where(r=>r.Animation is {FrameDocument:null}))
        {Externalize(folder,record);count++;}
        if(count==0)return 0;
        if(Engine.Hash(manifest)!=before)throw new IOException("The project changed during animation migration; its manifest was not overwritten.");
        string backup=manifest+".before-external-frames.bak",temporary=manifest+".frames-"+Guid.NewGuid().ToString("N");
        if(!File.Exists(backup))File.Copy(manifest,backup);
        try{JsonFiles.Write(temporary,project);if(Engine.Hash(manifest)!=before)throw new IOException("The project changed before the animation migration could be saved.");File.Move(temporary,manifest,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        return count;
    }
    private sealed class Document
    {
        public int Version {get;set;}=1;
        public uint PartCount {get;set;}
        public List<AnimationFrameEdit> Frames {get;set;}=[];
    }
    public static void Externalize(string projectFolder,AssetRecord record)
    {
        var clip=record.Animation??throw new InvalidDataException("This record has no animation edit.");
        if(clip.FrameDocument!=null)throw new InvalidDataException("This animation already has an external frame document.");
        Validate(clip,record.GeneratedTopology!=null);
        string relative=$"animations/{JsonFiles.Id(record.Id):X8}.animation.json",file=Engine.SafePath(Path.GetFullPath(projectFolder),relative);
        if(File.Exists(file))throw new IOException("An animation frame document already exists at "+relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary=file+".write-"+Guid.NewGuid().ToString("N");
        try
        {
            using(var stream=File.Create(temporary))JsonSerializer.Serialize(stream,new Document{PartCount=clip.PartCount,Frames=clip.Frames},new JsonSerializerOptions(JsonFiles.Options){WriteIndented=false});
            if(new FileInfo(temporary).Length>256L*1024*1024)throw new InvalidDataException("One animation frame document exceeds256MiB.");
            File.Move(temporary,file);
            clip.FrameDocument=relative;clip.FrameDocumentHash=Engine.Hash(file);clip.FrameCount=clip.Frames.Count;clip.Frames=[];
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    public static AnimationEdit Read(string projectFolder,AnimationEdit clip,bool generatedInPlace=false)
    {
        if(clip.FrameDocument==null){Validate(clip,generatedInPlace);return clip;}
        if(clip.Frames.Count!=0)throw new InvalidDataException("Choose inline animation frames or the linked frame document, not both.");
        string file=Engine.SafePath(Path.GetFullPath(projectFolder),clip.FrameDocument);
        if(new FileInfo(file).Length>256L*1024*1024)throw new InvalidDataException("One animation frame document exceeds256MiB.");
        var doc=JsonFiles.Read<Document>(file);
        if(doc.Version!=1||doc.PartCount!=clip.PartCount)throw new InvalidDataException("The animation frame document version or part count differs from its project record.");
        if(clip.FrameCount>0&&clip.FrameCount!=doc.Frames.Count)throw new InvalidDataException("Animation FrameCount differs from the linked document. Update the declared count when intentionally changing clip timing.");
        var result=new AnimationEdit{PartCount=doc.PartCount,Frames=doc.Frames};Validate(result,generatedInPlace);return result;
    }
    private static void Validate(AnimationEdit clip,bool generatedInPlace)
    {
        if(clip.PartCount is <1 or >32767||clip.Frames.Count is <1 or >100000||(long)clip.PartCount*clip.Frames.Count>2000000)
            throw new InvalidDataException("Invalid or excessive animation frame/part count.");
        if(clip.Frames.Any(f=>f.Parts.Count!=clip.PartCount))throw new InvalidDataException("Every animation frame must match the declared part count.");
        if(generatedInPlace&&clip.Frames.Any(f=>f.SourceFrame!=-1||f.Root!=null))
            throw new InvalidDataException("Generated mount tracks must be complete in-place frames without inherited source hooks.");
    }
}
