using System.Text;

namespace ACAssetTool;

public static class MountBakeBundles
{
    public static bool IsIndex(string path)
    {
        using var stream=File.OpenRead(path);var bytes=new byte[512];int count=stream.Read(bytes);
        return Encoding.UTF8.GetString(bytes,0,count).Contains("ACAssetTool.MountBodyBundle",StringComparison.Ordinal);
    }
    public static MountBakeBundle Load(string path)
    {
        if(new FileInfo(path).Length>16L*1024*1024)throw new InvalidDataException("The mount-body index exceeds16MiB.");
        var index=JsonFiles.Read<MountBakeBundle>(path);
        if(index.Kind!="ACAssetTool.MountBodyBundle"||index.Version!=1||index.SourcePortalHash.Length!=64||!index.SourcePortalHash.All(Uri.IsHexDigit)||index.BodyPacks.Count is <1 or >64)throw new InvalidDataException("Invalid mount-body bundle index.");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var bodies=new HashSet<uint>();var profiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var body in index.BodyPacks)
        {
            if(string.IsNullOrWhiteSpace(body.RiderKey)||!keys.Add(body.RiderKey)||!bodies.Add(body.RiderSetupId)||body.RiderSetupId>>24!=2||!float.IsFinite(body.NativeRiderScale)||body.NativeRiderScale<=0||body.Sha256.Length!=64||!body.Sha256.All(Uri.IsHexDigit)||body.Profiles.Count is <1 or >128)throw new InvalidDataException("Invalid or duplicate mount-body index entry.");
            _=Engine.SafePath(Path.GetDirectoryName(Path.GetFullPath(path))!,body.File);
            foreach(var p in body.Profiles)
                if(!profiles.Add(p.Key)||p.RiderSetupId!=body.RiderSetupId||p.RiderKey!=body.RiderKey||p.NativeRiderScale!=body.NativeRiderScale||p.Clips.Count!=3||p.Clips.Any(c=>c.Frames.Count!=0||c.FrameCount<1))throw new InvalidDataException("A mount-body profile summary is incomplete or inconsistent.");
        }
        if(profiles.Count>2048)throw new InvalidDataException("A bundle exceeds the bounded2048-profile registry size.");
        return index;
    }
    public static MountBakeDocument Summary(string path)
    {
        var index=Load(path);return new(){SourcePortalHash=index.SourcePortalHash,Profiles=index.BodyPacks.SelectMany(b=>b.Profiles).ToList()};
    }
    internal static IEnumerable<string> InputFiles(string path)
    {
        if(!IsIndex(path)){yield return Path.GetFullPath(path);yield break;}
        var index=Load(path);string folder=Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach(var body in index.BodyPacks)
        {
            string file=Engine.SafePath(folder,body.File);
            if(!File.Exists(file)||!Engine.Hash(file).Equals(body.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("A mount-body pack is missing or changed: "+body.File);
            yield return file;
        }
    }
    public static MountBakeProfile ProfileSummary(MountBakeProfile p)=>new()
    {
        Key=p.Key,Name=p.Name,BaseProfileKey=p.BaseProfileKey,VariantName=p.VariantName,RiderKey=string.IsNullOrWhiteSpace(p.RiderKey)?p.RiderSetupId==0x02000001?"human-male":p.RiderSetupId==0x0200004E?"human-female":$"setup-{p.RiderSetupId:x8}":p.RiderKey,RiderName=string.IsNullOrWhiteSpace(p.RiderName)?p.RiderSetupId==0x02000001?"Human male":p.RiderSetupId==0x0200004E?"Human female":$"Setup {p.RiderSetupId:X8}":p.RiderName,NativeRiderScale=p.NativeRiderScale,CommandKey=p.CommandKey,
        RiderSetupId=p.RiderSetupId,MountSetupId=p.MountSetupId,MountScale=p.MountScale,RiderPartCount=p.RiderPartCount,Parts=p.Parts,SeatPartIndex=p.SeatPartIndex,SeatAnchorLocal=p.SeatAnchorLocal,
        Clips=p.Clips.Select(c=>new MountBakeClip{Name=c.Name,Command=c.Command,Fps=c.Fps,Velocity=c.Velocity,FrameCount=c.Frames.Count>0?c.Frames.Count:c.FrameCount,Frames=[]}).ToList()
    };
}
