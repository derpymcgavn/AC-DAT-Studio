using DatReaderWriter.DBObjs;
using PF = DatReaderWriter.Enums.PixelFormat;

namespace ACAssetTool;

public static partial class GuidedAssets
{
    internal static void StageItemPaint(string source, string projectFolder, ItemPainterModel model,
        IReadOnlyList<ArmorPaintEdit> edits, string expectedManifestHash)
    {
        if (edits.Count == 0) return;
        var manifest = Path.Combine(projectFolder, "project.json");
        if (Engine.Hash(manifest) != expectedManifestHash)
            throw new InvalidOperationException("The project changed while you were painting. Keep the draft open and restore the project to the version you began painting.");

        using var context = new Context(source, projectFolder);
        uint item = model.AssetId;
        var root = context.Require(item);
        var modelIds = context.Read(root) switch
        {
            Setup setup => setup.Parts.Select(part => part.DataId).ToArray(),
            GfxObj => [item],
            _ => throw new InvalidDataException("An item-paint draft needs a setup or a rigid mesh root.")
        };
        var meshes = modelIds.Distinct().ToDictionary(id => id, id => (GfxObj)context.Read(context.Ensure(id)));
        var validSurfaces = meshes.Values.SelectMany(mesh => mesh.Surfaces.Select(surface => surface.DataId)).ToHashSet();
        var replacements = new Dictionary<uint, uint>();
        foreach (var edit in edits)
        {
            int index = edit.Key.Material;
            if (edit.Key.Part != 0 || !model.PaintableMaterials.Contains(index))
                throw new InvalidDataException("The painted texture is no longer mapped to the selected item.");
            var material = model.Document.Materials[index];
            uint surfaceId = material.NativeSurfaceId;
            if (!validSurfaces.Contains(surfaceId) || replacements.ContainsKey(surfaceId))
                throw new InvalidDataException("The item model changed or has duplicate paint edits for one surface.");
            context.BeginIsolationScope();
            var stagedSurface = StageSurface(context, surfaceId, material, edit);
            replacements.Add(surfaceId, JsonFiles.Id(stagedSurface.Id));
        }

        context.BeginIsolationScope();
        var replacedMeshes = new Dictionary<uint, string>();
        foreach (var (meshId, mesh) in meshes)
        {
            if (!mesh.Surfaces.Any(surface => replacements.ContainsKey(surface.DataId))) continue;
            var meshRecord = context.Require(meshId, nameof(GfxObj));
            var target = item == meshId ? meshRecord : context.Duplicate(meshRecord);
            target.GuidedSurfaces = mesh.Surfaces.Select(surface => JsonFiles.Hex(replacements.GetValueOrDefault(surface.DataId, surface.DataId))).ToList();
            replacedMeshes.Add(meshId, target.Id);
        }
        if (root.Setup is { } setupEdit)
            setupEdit.Parts = modelIds.Select(id => replacedMeshes.GetValueOrDefault(id, JsonFiles.Hex(id))).ToList();
        else if (root.Kind == nameof(Setup)) throw new InvalidDataException("Export the setup with its complete native rig before painting.");

        if (Engine.Hash(manifest) != expectedManifestHash)
            throw new InvalidOperationException("The project changed while the painted textures were being staged. Its manifest is still intact.");
        context.Commit($"Item Painter · {item:X8} · {replacements.Count} painted material(s). Editable layers retained with the project.");
    }

    private static AssetRecord StageSurface(Context context, uint surfaceId, ArmorBuilderMaterial material, ArmorPaintEdit edit)
    {
        var template = context.Ensure(surfaceId);
        var surface = (Surface)context.Read(template);
        var textureTemplate = context.Ensure(surface.OrigTextureId);
        var texture = (SurfaceTexture)context.Read(textureTemplate);
        var outputSurface = context.Duplicate(template);
        var outputTexture = context.Duplicate(textureTemplate);
        outputSurface.Material ??= new MaterialEdit
        {
            PaletteId = JsonFiles.Hex(surface.OrigPaletteId), Translucency = surface.Translucency,
            Luminosity = surface.Luminosity, Diffuse = surface.Diffuse
        };
        outputSurface.Material.TextureId = outputTexture.Id;

        string composition = context.RelativeFile($"paint-{outputSurface.Id[2..]}.png");
        var compositionPath = Engine.SafePath(context.Folder, composition);
        edit.Image.SavePng(compositionPath);
        var files = new ItemPaintFiles
        {
            Png = composition, PngHash = Engine.Hash(compositionPath),
            NativePaletteTexture = material.NativeTextureId, NativePalette = material.NativePaletteId
        };
        if (edit.Layers != null)
        {
            files.Layers = context.RelativeFile($"paint-{outputSurface.Id[2..]}.layers");
            var path = Engine.SafePath(context.Folder, files.Layers);
            ArmorPaintLayerArchive.Save(path, edit.Layers);
            files.LayerHash = Engine.Hash(path);
        }
        outputSurface.ItemPaint = files;

        var imageIds = new Dictionary<uint, string>();
        foreach (uint imageId in texture.Textures.Select(id => id.DataId).Distinct())
        {
            var imageTemplate = context.Ensure(imageId);
            var image = (RenderSurface)context.Read(imageTemplate);
            bool indexed = image.Format is PF.PFID_P8 or PF.PFID_INDEX16;
            if (image.Width < 1 || image.Height < 1 || image.Width > 2048 || image.Height > 2048 ||
                (!indexed && (!PowerOfTwo(image.Width) || !PowerOfTwo(image.Height)))) continue;
            uint palette = surface.OrigPaletteId != 0 ? surface.OrigPaletteId : image.DefaultPaletteId;
            if (indexed && palette == 0) continue;

            var outputImage = context.Duplicate(imageTemplate);
            outputImage.ArmorIndexedImage = null;
            outputImage.PaletteAdapterImage = null;
            outputImage.Texture = null;
            outputImage.TextureHash = null;
            outputImage.TextureAliases = [];
            outputImage.GuidedTrueColor = !indexed;
            string paintPng = composition;
            if (image.Width != edit.Image.Width || image.Height != edit.Image.Height)
            {
                paintPng = context.RelativeFile($"image-{outputImage.Id[2..]}.png");
                Resize(edit.Image, image.Width, image.Height).SavePng(Engine.SafePath(context.Folder, paintPng));
            }
            if (indexed)
                outputImage.TextureAliases.Add(new TextureAlias { File = paintPng, PaletteId = JsonFiles.Hex(palette) });
            else outputImage.Texture = paintPng;
            _ = context.Read(outputImage);
            imageIds.Add(image.Id, outputImage.Id);
        }
        if (imageIds.Count == 0) throw new InvalidDataException($"Surface {surfaceId:X8} has no image that Studio can export as paint.");
        outputTexture.GuidedImages = texture.Textures.Select(id => imageIds.GetValueOrDefault(id.DataId, JsonFiles.Hex(id))).ToList();
        return outputSurface;
    }

    private static bool PowerOfTwo(int size) => (size & (size - 1)) == 0;
}
