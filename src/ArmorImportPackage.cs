using System.IO.Compression;

namespace ACAssetTool;

public sealed record ArmorImportSource(string ObjFile,string? ExtractedFolder,IReadOnlyList<string> Warnings);

/// <summary>Reads Meshy packages as data only, into a fresh bounded working folder.</summary>
public static class ArmorImportPackage
{
    private const long MaximumFile=256L*1024*1024,MaximumTotal=1024L*1024*1024;
    private static readonly HashSet<string> Extensions=new(StringComparer.OrdinalIgnoreCase){".obj",".mtl",".png",".jpg",".jpeg",".bmp",".tga"};

    public static ArmorImportSource Open(string path,string workingFolder)
    {
        path=Path.GetFullPath(path);
        if(!File.Exists(path))throw new FileNotFoundException("The selected model file is missing.",path);
        if(Path.GetExtension(path).Equals(".obj",StringComparison.OrdinalIgnoreCase))return new(path,null,[]);
        if(!Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a Wavefront OBJ or a Meshy ZIP containing an OBJ.");
        using var zip=ZipFile.OpenRead(path);
        if(zip.Entries.Count>4096)throw new InvalidDataException("The model ZIP contains too many entries (maximum 4,096).");
        var selected=new List<(ZipArchiveEntry Entry,string Relative)>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var entry in zip.Entries)
        {
            string name=entry.FullName.Replace('\\','/');
            if(name.Length==0)continue;
            if(name.StartsWith('/')||name.Contains(':')||name.Split('/').Any(s=>s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')))throw new InvalidDataException("The ZIP contains an unsafe path.");
            if((entry.ExternalAttributes&0x400)!=0||((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new InvalidDataException("Model ZIP links are not supported.");
            if(name.EndsWith('/'))continue;
            if(!Extensions.Contains(Path.GetExtension(name)))continue;
            if(!names.Add(name))throw new InvalidDataException("The ZIP contains duplicate model paths.");
            if(entry.Length>MaximumFile||entry.Length<0||(total=checked(total+entry.Length))>MaximumTotal)throw new InvalidDataException("The model ZIP exceeds the extraction size limit.");
            selected.Add((entry,name));
        }
        var objects=selected.Where(p=>Path.GetExtension(p.Relative).Equals(".obj",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(objects.Length!=1)throw new InvalidDataException(objects.Length==0?"This ZIP has no OBJ. Export an OBJ with textures from Meshy.":"This ZIP has several OBJs. Extract it and choose the armor OBJ you want to fit.");
        string parent=Path.GetFullPath(workingFolder);Engine.RejectReparseAncestors(parent);
        Directory.CreateDirectory(parent);
        string output=Path.Combine(parent,"meshy-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(output);
        var warnings=new List<string>();
        foreach(var item in selected)
        {
            string destination=Path.GetFullPath(Path.Combine(output,item.Relative.Replace('/',Path.DirectorySeparatorChar)));
            if(!destination.StartsWith(output+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("A ZIP path leaves the model workspace.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input=item.Entry.Open();using var target=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            byte[] buffer=new byte[81920];long written=0;int count;
            while((count=input.Read(buffer,0,buffer.Length))>0){written+=count;if(written>item.Entry.Length||written>MaximumFile)throw new InvalidDataException("A ZIP entry exceeds its declared size.");target.Write(buffer,0,count);}
            if(written!=item.Entry.Length)throw new InvalidDataException("A ZIP entry ended before its declared size.");
        }
        if(selected.Any(p=>Path.GetExtension(p.Relative).ToLowerInvariant() is ".jpg" or ".jpeg" or ".bmp" or ".tga"))warnings.Add("Some package textures are not PNG. Convert or replace them with PNG before DAT export.");
        JsonFiles.Write(Path.Combine(output,"import-receipt.json"),new{Version=1,SourceFile=Path.GetFileName(path),SourceSHA256=Engine.Hash(path),Files=selected.Select(p=>new{Path=p.Relative,Bytes=p.Entry.Length,SHA256=Engine.Hash(Path.Combine(output,p.Relative.Replace('/',Path.DirectorySeparatorChar)))}),SourceChanged=false});
        return new(Path.Combine(output,objects[0].Relative.Replace('/',Path.DirectorySeparatorChar)),output,warnings);
    }
}
