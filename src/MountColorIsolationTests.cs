using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static class MountColorIsolationTests
{
    /// <summary>Verifies an already-isolated project. The second Apply must be a complete no-op.</summary>
    public static IReadOnlyList<string> Run(string source,string projectFolder,string reportFolder)
    {
        if(Directory.Exists(reportFolder)||File.Exists(reportFolder))throw new IOException("Choose a new color-isolation report folder.");
        Directory.CreateDirectory(reportFolder);var checks=new List<string>();using var engine=new Engine(source);
        var hashes=Engine.DatNames.ToDictionary(n=>n,n=>Engine.Hash(Path.Combine(source,n)));
        string manifest=Path.Combine(projectFolder,"project.json"),manifestHash=Engine.Hash(manifest);
        var project=JsonFiles.Read<AssetProject>(manifest);var records=project.Records.ToDictionary(r=>JsonFiles.Id(r.Id));var objects=engine.PreviewObjects(projectFolder);
        var roots=project.Records.Where(r=>r.Kind==nameof(Setup)&&r.GeneratedTopology!=null).ToArray();Check(roots.Length>0,"The project contains generated mount setups");
        var meshes=new HashSet<uint>();var surfaces=new HashSet<uint>();var textures=new HashSet<uint>();var images=new HashSet<uint>();
        foreach(var root in roots)
        {
            var setup=(Setup)objects[JsonFiles.Id(root.Id)];var marker=root.MountColorIsolation??throw new InvalidDataException("Apply mount color isolation before running its verifier.");
            int prefix=marker.RiderPartCount;Check(prefix==34&&marker.PrefixParts.Count==prefix&&marker.PrefixScales.Count==prefix,$"{root.GeneratedTopology!.ProfileKey}: complete human-prefix audit");
            Check(setup.Parts.Take(prefix).Select(p=>JsonFiles.Hex(p.DataId)).SequenceEqual(marker.PrefixParts),$"{root.GeneratedTopology.ProfileKey}: all human mesh slots retain their pre-isolation IDs");
            Check(root.Setup!.DefaultScales.Take(prefix).Zip(marker.PrefixScales).All(p=>p.First.SequenceEqual(p.Second)),$"{root.GeneratedTopology.ProfileKey}: human part scales remain unchanged");
            Check(setup.Parts.Skip(prefix).Select(p=>JsonFiles.Hex(p.DataId)).SequenceEqual(marker.SuffixParts),$"{root.GeneratedTopology.ProfileKey}: suffix matches its isolation audit");
            Check(File.Exists(Engine.SafePath(projectFolder,marker.AuditFile)),$"{root.GeneratedTopology.ProfileKey}: isolation audit file exists");
            foreach(uint meshId in setup.Parts.Skip(prefix).Select(p=>p.DataId))
            {
                var mesh=(GfxObj)objects[meshId];var record=records[meshId];
                if(record.MountHiddenMesh)continue;
                meshes.Add(meshId);Check(record.SourceId!=null&&record.MountPaletteIndependentMesh,$"Mesh {meshId:X8}: private palette-independent copy");
                Check(mesh.DIDDegrade==0&&!mesh.Flags.HasFlag(GfxObjFlags.HasDIDDegrade),$"Mesh {meshId:X8}: no native LOD fallback can reintroduce indexed colors");
                foreach(uint surfaceId in mesh.Surfaces.Select(s=>s.DataId))
                {
                    if(!surfaces.Add(surfaceId))continue;var surface=(Surface)objects[surfaceId];
                    Check(records[surfaceId].SourceId!=null&&surface.OrigPaletteId.DataId==0,$"Surface {surfaceId:X8}: private material without palette override");
                    if(surface.OrigTextureId.DataId==0)continue;uint textureId=surface.OrigTextureId;var texture=(SurfaceTexture)objects[textureId];
                    if(textures.Add(textureId))
                    {
                        var textureRecord=records[textureId];var template=(SurfaceTexture)engine.Read(JsonFiles.Id(textureRecord.SourceId!));
                        Check(textureRecord.SourceId!=null&&texture.Textures.Count==template.Textures.Count,$"Texture {textureId:X8}: every source resolution/mip entry is retained");
                    }
                    foreach(uint imageId in texture.Textures.Select(i=>i.DataId))
                    {
                        if(!images.Add(imageId))continue;var image=(RenderSurface)objects[imageId];var imageRecord=records[imageId];
                        Check(image.Format==PixelFormat.PFID_A8R8G8B8&&image.DefaultPaletteId==0&&image.SourceData.Length==checked(image.Width*image.Height*4),$"Image {imageId:X8}: valid full RGBA payload with no palette dependency");
                        Check(imageRecord.SourceId!=null&&imageRecord.GuidedTrueColor&&imageRecord.Texture!=null&&imageRecord.Texture.StartsWith("guided/",StringComparison.Ordinal),$"Image {imageId:X8}: private canonical PNG drives true-color import");
                        Check(imageRecord.TextureAliases.Count==0,$"Image {imageId:X8}: inherited material aliases cannot override the baked colors");
                    }
                }
            }
        }
        Check(images.Count>0&&meshes.Count>0,"The test exercises actual mount meshes and texture images");
        int fileCount=Directory.EnumerateFiles(projectFolder,"*",SearchOption.AllDirectories).Count(),directoryCount=Directory.EnumerateDirectories(projectFolder,"*",SearchOption.AllDirectories).Count();
        var repeat=MountColorIsolation.Apply(source,projectFolder);
        Check(!repeat.Changed&&repeat.MeshCount==0&&repeat.SurfaceCount==0&&repeat.ImageCount==0,"Repeat isolation reuses the completed graph without cloning more records");
        Check(Engine.Hash(manifest)==manifestHash,"Repeat isolation leaves project.json byte-for-byte unchanged");
        Check(fileCount==Directory.EnumerateFiles(projectFolder,"*",SearchOption.AllDirectories).Count()&&directoryCount==Directory.EnumerateDirectories(projectFolder,"*",SearchOption.AllDirectories).Count(),"Repeat isolation adds no files or empty operation directories");
        Check(hashes.All(p=>p.Value==Engine.Hash(Path.Combine(source,p.Key))),"All four source DAT files remain byte-for-byte unchanged");
        JsonFiles.Write(Path.Combine(reportFolder,"mount-color-isolation-results.json"),new {Passed=true,Setups=roots.Length,Meshes=meshes.Count,Surfaces=surfaces.Count,Textures=textures.Count,Images=images.Count,Checks=checks});return checks;
        void Check(bool passed,string label){if(!passed)throw new InvalidDataException("Mount color isolation regression failed: "+label);checks.Add(label);Console.WriteLine("PASS: "+label);}
    }
}
