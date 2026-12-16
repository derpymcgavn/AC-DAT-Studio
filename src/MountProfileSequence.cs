using System.Collections;

namespace ACAssetTool;

/// <summary>Reopens one small body pack at a time; no all-body frame payload is retained.</summary>
internal sealed class MountProfileSequence:IReadOnlyCollection<MountBakeProfile>
{
    private readonly string path,key;
    private readonly List<MountBakeBodyPack>? selectedPacks;
    public MountBakeDocument Summary {get;}
    public Dictionary<string,string> CurrentPoseSourceHashes {get;private set;}=[];
    public int Count=>Summary.Profiles.Count;
    public MountProfileSequence(string path,string key)
    {
        this.path=Path.GetFullPath(path);this.key=key;
        if(MountBakeBundles.IsIndex(path))Summary=MountBakeBundles.Summary(path);
        else
        {
            var original=MountAssets.Load(path);Summary=new(){SourcePortalHash=original.SourcePortalHash,PoseSourceHashes=original.PoseSourceHashes,Profiles=original.Profiles.Select(MountBakeBundles.ProfileSummary).ToList()};
        }
        if(key.StartsWith("rider:",StringComparison.OrdinalIgnoreCase))Summary.Profiles=Summary.Profiles.Where(p=>p.RiderKey.Equals(key[6..],StringComparison.OrdinalIgnoreCase)).ToList();
        else if(!key.Equals("all",StringComparison.OrdinalIgnoreCase))Summary.Profiles=Summary.Profiles.Where(p=>p.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).ToList();
        if(Count==0)throw new InvalidDataException("The mount profile was not found.");
        if(MountBakeBundles.IsIndex(path))selectedPacks=MountBakeBundles.Load(path).BodyPacks.Where(p=>p.Profiles.Any(profile=>Summary.Profiles.Any(selected=>selected.Key==profile.Key))).ToList();
    }
    public IEnumerator<MountBakeProfile> GetEnumerator()
    {
        var expected=Summary.Profiles.Select(p=>p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);var descriptions=Summary.Profiles.ToDictionary(p=>p.Key,StringComparer.OrdinalIgnoreCase);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> Files()
        {
            if(selectedPacks==null){yield return path;yield break;}
            foreach(var p in selectedPacks)
            {
                string file=Engine.SafePath(Path.GetDirectoryName(path)!,p.File);
                if(!File.Exists(file)||!Engine.Hash(file).Equals(p.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("A selected native body pack is missing or changed.");
                yield return file;
            }
        }
        foreach(string file in Files())
        {
            var document=MountAssets.Load(file);
            if(!document.SourcePortalHash.Equals(Summary.SourcePortalHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("A body pack has a different source portal fingerprint.");
            CurrentPoseSourceHashes=document.PoseSourceHashes;
            foreach(var p in document.Profiles.Where(p=>expected.Contains(p.Key)))
            {
                if(!seen.Add(p.Key))throw new InvalidDataException("Duplicate profile keys across body packs.");
                // The lightweight body picker must describe the exact hashed payload
                // that will be imported, including its native body and clip periods.
                if(selectedPacks!=null&&System.Text.Json.JsonSerializer.Serialize(MountBakeBundles.ProfileSummary(p),JsonFiles.Options)!=System.Text.Json.JsonSerializer.Serialize(descriptions[p.Key],JsonFiles.Options))throw new InvalidDataException("A mount-body index summary differs from its bound profile payload.");
                yield return p;
            }
        }
        if(!seen.SetEquals(expected))throw new InvalidDataException("A body-pack index names profiles absent from its bound file.");
    }
    IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
}
