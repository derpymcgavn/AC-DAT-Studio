using DatReaderWriter.DBObjs;

namespace ACAssetTool;

internal static class ItemPainterVerification
{
    public static IReadOnlyList<string> Run(string source, uint asset, string output, uint clothingTable)
    {
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new item-paint verification folder.");
        using var engine = new Engine(source);
        var model = new ItemPainterModel(engine, asset, null, 0, null, null);
        var checks = new List<string>();
        int first = model.PaintableMaterials.OrderByDescending(index => model.Basis[index].Width * model.Basis[index].Height).First();
        Directory.CreateDirectory(output);
        var edit = ArmorPainterWindow.VerifyItem(engine, model.Document, model.Preview, first, model.Name,
            Path.Combine(output, "item-painter.png"), model.Basis, model.PaintableMaterials, clothingTable);
        Check(edit.Layers != null && !edit.Image.Bgra.SequenceEqual(model.Basis[first].Bgra), "The item workspace paints a native UV and captures editable layers");

        string folder = Path.Combine(output, "editable-project");
        engine.Export(asset, folder);
        string manifestPath = Path.Combine(folder, "project.json");
        string sourceHash = Engine.Hash(manifestPath);
        var before = engine.PreviewObjects(folder);
        GuidedAssets.StageItemPaint(source, folder, model, [edit], sourceHash);
        var staged = engine.PreviewObjects(folder);
        uint sourceSurfaceId = model.Document.Materials[first].NativeSurfaceId;
        var manifest = JsonFiles.Read<AssetProject>(manifestPath);
        var editedSurface = manifest.Records.Single(record => record.ItemPaint != null);
        uint editedSurfaceId = JsonFiles.Id(editedSurface.Id);
        Check(editedSurfaceId != sourceSurfaceId && Engine.Pack(staged[sourceSurfaceId]).SequenceEqual(Engine.Pack(before[sourceSurfaceId])),
            "The paint draft stages a distinct material and preserves the original surface record");
        var stagedSurface = (Surface)staged[editedSurfaceId];
        var nativeSurface = (Surface)before[sourceSurfaceId];
        Check(stagedSurface.Type == nativeSurface.Type && stagedSurface.OrigPaletteId.DataId == nativeSurface.OrigPaletteId.DataId &&
            stagedSurface.Translucency == nativeSurface.Translucency && stagedSurface.Luminosity == nativeSurface.Luminosity,
            "The staged material retains native palette, translucency, luminosity and type");
        var stagedTexture = (SurfaceTexture)staged[stagedSurface.OrigTextureId];
        var nativeTexture = (SurfaceTexture)before[nativeSurface.OrigTextureId];
        Check(stagedTexture.Id != nativeTexture.Id && stagedTexture.Textures.Count == nativeTexture.Textures.Count &&
            stagedTexture.Textures.Zip(nativeTexture.Textures).Any(pair => pair.First.DataId != pair.Second.DataId),
            "Painted images replace the chosen material's resolution links while preserving the native branch");
        if (before[asset] is Setup originalSetup && staged[asset] is Setup paintedSetup)
        {
            Check(originalSetup.Parts.Count == paintedSetup.Parts.Count && originalSetup.Parts.Zip(paintedSetup.Parts)
                .Any(pair => pair.First.DataId != pair.Second.DataId) && originalSetup.Parts.All(id => Engine.Pack(before[id]).SequenceEqual(Engine.Pack(staged[id]))),
                "An item setup retains its rig and isolates only painted mesh branches");
        }

        var reopened = new ItemPainterModel(engine, asset, null, 0, folder, staged);
        var material = reopened.Document.Materials.Single(entry => entry.NativeSurfaceId == editedSurfaceId);
        var flat = PixelImage.LoadPng(material.TexturePath!);
        var archive = ArmorPaintLayerArchive.Load(material.PaintLayerPath!, material.PaintLayerSHA256);
        var rebuilt = new ArmorPaintLayerStack(archive.Basis,
            reopened.Preview.Parts.Single().ArmorFaces.Where(face => face.Material == material.Index).ToArray(), archive);
        Check(flat.Bgra.SequenceEqual(edit.Image.Bgra) && rebuilt.Image.Bgra.SequenceEqual(edit.Image.Bgra) &&
            rebuilt.Layers.Count == edit.Layers!.Layers.Count && !rebuilt.Changed,
            "Reopening the item project restores the exact painted pixels and the editable layer stack");

        string committedHash = Engine.Hash(manifestPath);
        bool rejected = false;
        try { GuidedAssets.StageItemPaint(source, folder, model, [edit], sourceHash); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && Engine.Hash(manifestPath) == committedHash, "Saving from an outdated item scene leaves the current project intact");
        JsonFiles.Write(Path.Combine(output, "checks.json"), checks);
        return checks;

        void Check(bool passed, string description)
        {
            if (!passed) throw new InvalidDataException(description);
            checks.Add(description);
        }
    }
}
