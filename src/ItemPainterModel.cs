using System.Numerics;
using System.Text.Json.Serialization;
using System.Windows.Media;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;
using PF = DatReaderWriter.Enums.PixelFormat;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ItemPaintFiles? ItemPaint { get; set; }
}

public sealed class ItemPaintFiles
{
    public string Png { get; set; } = "";
    public string PngHash { get; set; } = "";
    public string? Layers { get; set; }
    public string? LayerHash { get; set; }
    public uint NativePaletteTexture { get; set; }
    public uint NativePalette { get; set; }
}

internal sealed class ItemPainterModel
{
    private readonly Dictionary<uint, int> materialIndices = [];
    private readonly Dictionary<int, PixelImage> basis = [];
    private readonly HashSet<int> paintableMaterials = [];
    private readonly List<Meshes.Face> faces = [];

    public ArmorBuilderDocument Document { get; } = new();
    public ArmorPreviewFrame Preview { get; }
    public IReadOnlyDictionary<int, PixelImage> Basis => basis;
    public IReadOnlySet<int> PaintableMaterials => paintableMaterials;
    public uint AssetId { get; }
    public string Name => $"{(AssetId >> 24 == 2 ? "Setup" : "Mesh")} {AssetId:X8}";

    public ItemPainterModel(Engine engine, uint assetId, uint? animationId, int animationFrame,
        string? projectFolder, IReadOnlyDictionary<uint, DBObj>? staged)
    {
        AssetId = assetId;
        var records = projectFolder == null ? new Dictionary<uint, AssetRecord>() :
            JsonFiles.Read<AssetProject>(Path.Combine(projectFolder, "project.json")).Records.ToDictionary(r => JsonFiles.Id(r.Id));
        T? Read<T>(uint id) where T : DBObj => id == 0 ? null :
            staged?.TryGetValue(id, out var replacement) == true ? replacement as T : engine.Dats.Get<T>(id);

        var part = new ArmorBuilderPart { Index = 0, Name = "Item", PreserveBodyUnderlay = false };
        Document.Parts.Add(part);
        Document.PreserveBodyUnderlay = false;

        Animation? animation = null;
        int frame = 0;
        if (assetId >> 24 == 2 && Read<Setup>(assetId) is { } setup)
        {
            Document.SetupId = assetId;
            animation = Read<Animation>(animationId ?? setup.DefaultAnimation.DataId);
            if (animation != null && (animation.NumParts != setup.Parts.Count || animation.PartFrames.Count == 0)) animation = null;
            frame = animation == null ? 0 : Math.Clamp(animationFrame, 0, animation.PartFrames.Count - 1);
            var pose = RigAnimationEditing.BuildPose(setup, animation, frame);
            for (int i = 0; i < setup.Parts.Count; i++)
                AddMesh(Read<GfxObj>(setup.Parts[i]) ?? throw new InvalidDataException($"Item part {i} is missing its drawable mesh."), pose[i]);
        }
        else if (assetId >> 24 == 1 && Read<GfxObj>(assetId) is { } mesh) AddMesh(mesh, Matrix4x4.Identity);
        else throw new InvalidDataException("Choose an item setup or rigid mesh in the Asset Library.");

        if (paintableMaterials.Count == 0)
            throw new InvalidDataException("The selected item has no drawable image textures that Studio can paint.");
        Preview = new ArmorPreviewFrame
        {
            SetupId = Document.SetupId, AnimationId = animation?.Id ?? 0, Frame = frame,
            Parts = [new ArmorPreviewPart { Index = 0, ArmorFaces = faces, HasArmor = true }]
        };

        void AddMesh(GfxObj mesh, Matrix4x4 transform)
        {
            if (!Matrix4x4.Invert(transform, out var inverse))
                throw new InvalidDataException($"Item mesh {mesh.Id:X8} has a singular pose transform.");
            var normalMatrix = Matrix4x4.Transpose(inverse);
            foreach (var face in ArmorProjects.NativeFaces(mesh))
            {
                if (face.Material < 0 || face.Material >= mesh.Surfaces.Count) continue;
                uint surfaceId = mesh.Surfaces[face.Material];
                if (!materialIndices.TryGetValue(surfaceId, out int index))
                {
                    index = Document.Materials.Count;
                    if (index > short.MaxValue) throw new InvalidDataException("The item contains too many material slots.");
                    materialIndices.Add(surfaceId, index);
                    AddMaterial(index, surfaceId);
                }
                var corners = new List<Meshes.Corner>(face.Corners.Count);
                foreach (var corner in face.Corners)
                {
                    var normal = Vector3.TransformNormal(corner.Normal, normalMatrix);
                    normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitZ;
                    corners.Add(new Meshes.Corner(Vector3.Transform(corner.Position, transform), normal, corner.UV));
                }
                if (transform.GetDeterminant() < 0) corners.Reverse();
                faces.Add(new Meshes.Face(corners, (short)index));
            }
        }

        void AddMaterial(int index, uint surfaceId)
        {
            var surface = Read<Surface>(surfaceId);
            uint textureId = surface?.OrigTextureId.DataId ?? 0;
            uint paletteId = surface?.OrigPaletteId.DataId ?? 0;
            var material = new ArmorBuilderMaterial
            {
                Index = index, Name = $"Surface {surfaceId:X8}", UseNativeTexture = true,
                NativeSurfaceId = surfaceId, NativeTextureId = textureId, NativePaletteId = paletteId
            };
            Document.Materials.Add(material);
            if (projectFolder != null && records.GetValueOrDefault(surfaceId)?.ItemPaint is { } saved)
            {
                material.TexturePath = ExistingFile(projectFolder, saved.Png, saved.PngHash);
                material.TextureSHA256 = saved.PngHash;
                material.PaintLayerPath = saved.Layers == null ? null : ExistingFile(projectFolder, saved.Layers, saved.LayerHash);
                material.PaintLayerSHA256 = saved.LayerHash;
                material.UseNativeTexture = false;
                material.NativeTextureId = saved.NativePaletteTexture;
                material.NativePaletteId = saved.NativePalette;
                material.Name = $"Painted surface {surfaceId:X8}";
                paintableMaterials.Add(index);
                return;
            }

            var texture = Read<SurfaceTexture>(textureId);
            if (texture != null)
            {
                foreach (var image in texture.Textures.Select(id => Read<RenderSurface>(id)).OfType<RenderSurface>()
                    .OrderByDescending(image => (long)image.Width * image.Height))
                {
                    try
                    {
                        basis[index] = PixelImage.FromBitmap(StudioPreview.TextureBitmap(engine, image, paletteId, staged));
                        material.Name = $"{textureId:X8} · {image.Width} × {image.Height} · surface {surfaceId:X8}";
                        bool indexed = image.Format is PF.PFID_P8 or PF.PFID_INDEX16;
                        if (image.Width <= 2048 && image.Height <= 2048 && (indexed ||
                            ((image.Width & (image.Width - 1)) == 0 && (image.Height & (image.Height - 1)) == 0)))
                            paintableMaterials.Add(index);
                        return;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
                    {
                        // Some links contain unsupported image variants. Try the next usable entry.
                    }
                }
            }

            var color = surface is { Type: var type } && type.HasFlag(SurfaceType.Base1Solid)
                ? Color.FromArgb(surface.ColorValue.Alpha, surface.ColorValue.Red, surface.ColorValue.Green, surface.ColorValue.Blue)
                : Colors.SlateGray;
            basis[index] = new PixelImage(1, 1, [color.B, color.G, color.R, color.A]);
        }
    }

    private static string ExistingFile(string projectFolder, string relative, string? hash)
    {
        var path = Engine.SafePath(projectFolder, relative);
        if (string.IsNullOrWhiteSpace(hash) || !File.Exists(path) || Engine.Hash(path) != hash)
            throw new InvalidDataException($"The saved item-paint file {relative} has changed or is missing.");
        return path;
    }
}
