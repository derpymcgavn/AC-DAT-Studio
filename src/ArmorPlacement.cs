using System.IO;
using System.Numerics;
using System.Text.Json;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Plane = System.Numerics.Plane;

namespace ACAssetTool;

public sealed class ArmorPlacementConfig
{
    public uint ClothingTableId { get; set; }
    public uint[] OutfitTableIds { get; set; } = [];
    public int PartIndex { get; set; }
    public uint SurfaceId { get; set; }
    public Dictionary<uint, ArmorPlacementTransform> Fits { get; set; } = [];

    public static ArmorPlacementConfig Load(string path)
    {
        var config = JsonFiles.Read<ArmorPlacementConfig>(path);
        config.Validate();
        return config;
    }

    public void Save(string path)
    {
        Validate();
        string destination = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        string pending = Path.Combine(directory, $".armor-placement-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this, JsonFiles.Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public ArmorPlacementTransform GetFit(uint setupId) =>
        Fits?.GetValueOrDefault(setupId) ?? ArmorPlacementTransform.Identity;

    public void Validate()
    {
        if (ClothingTableId >> 24 != 0x10 || OutfitTableIds is null || OutfitTableIds.Any(id => id >> 24 != 0x10))
            throw new InvalidDataException("Placement needs a native armor clothing table and native outfit table IDs.");
        if (PartIndex is < 0 or >= 255)
            throw new InvalidDataException("Placement part index is outside the native rig range.");
        if (SurfaceId != 0 && SurfaceId >> 24 != 0x08)
            throw new InvalidDataException("Select a native surface or use zero for the whole part.");
        if (Fits is null)
            throw new InvalidDataException("Placement fits must be keyed by native setup ID.");
        foreach (var (setup, fit) in Fits)
        {
            if (setup >> 24 != 0x02 || fit is null)
                throw new InvalidDataException("Every fit needs a native setup ID and a transform.");
            fit.ToMatrix();
        }
    }
}

/// <summary>Joint-local offsets and angles in degrees. Zero translation and rotation and unit scale preserve the native fit.</summary>
public sealed record ArmorPlacementTransform(
    double X = 0, double Y = 0, double Z = 0,
    double Pitch = 0, double Yaw = 0, double Roll = 0,
    double ScaleX = 1, double ScaleY = 1, double ScaleZ = 1)
{
    internal static ArmorPlacementTransform Identity { get; } = new();

    public Matrix4x4 ToMatrix()
    {
        if (!double.IsFinite(Pitch) || !double.IsFinite(Yaw) || !double.IsFinite(Roll))
            throw new InvalidDataException("Placement angles must be finite.");
        // Numerics uses row vectors. Apply local scale and X pitch, Y roll, Z yaw
        // before the final offset. The native joint origin is the pivot.
        var matrix = Matrix4x4.CreateScale((float)ScaleX, (float)ScaleY, (float)ScaleZ)
            * Matrix4x4.CreateRotationX(Radians(Pitch))
            * Matrix4x4.CreateRotationY(Radians(Roll))
            * Matrix4x4.CreateRotationZ(Radians(Yaw))
            * Matrix4x4.CreateTranslation((float)X, (float)Y, (float)Z);
        ArmorPlacement.Inverse(matrix);
        return matrix;
    }

    private static float Radians(double degrees) =>
        (float)(Math.IEEERemainder(degrees, 360) * Math.PI / 180);
}

public static class ArmorPlacement
{
    public static ClothingTable ResolveOutfit(Engine engine, ArmorPlacementConfig config, uint setupId)
    {
        config.Validate();
        var setup = (Setup)engine.Read(setupId);
        var target = (ClothingTable)engine.Read(config.ClothingTableId);
        if (config.PartIndex >= setup.Parts.Count ||
            !target.ClothingBaseEffects.TryGetValue(setupId, out var targetRoute) ||
            !targetRoute.CloObjectEffects.Any(effect => effect.Index == config.PartIndex))
            throw new InvalidDataException($"Clothing {target.Id:X8} has no part {config.PartIndex} on setup {setupId:X8}.");

        var selected = new SortedDictionary<uint, CloObjectEffect>();
        foreach (uint id in config.OutfitTableIds.Where(id => id != target.Id))
        {
            var layer = (ClothingTable)engine.Read(id);
            if (layer.ClothingBaseEffects.TryGetValue(setupId, out var route))
                AddLayer(route);
        }
        AddLayer(targetRoute);

        var merged = (ClothingTable)ContentPatcher.Parse(target.Id, Engine.Pack(target));
        merged.ClothingBaseEffects.Clear();
        merged.ClothingBaseEffects.Add(setupId, new ClothingBaseEffect
        {
            CloObjectEffects = selected.Values.ToList()
        });
        return merged;

        void AddLayer(ClothingBaseEffect route)
        {
            foreach (var effect in route.CloObjectEffects)
            {
                if (effect.Index >= setup.Parts.Count)
                    throw new InvalidDataException($"Clothing part {effect.Index} is outside setup {setupId:X8}.");
                selected[effect.Index] = new CloObjectEffect
                {
                    Index = effect.Index,
                    ModelId = effect.ModelId.DataId,
                    CloTextureEffects = effect.CloTextureEffects.Select(swap => new CloTextureEffect
                    {
                        OldTexture = swap.OldTexture.DataId,
                        NewTexture = swap.NewTexture.DataId
                    }).ToList()
                };
            }
        }
    }

    public static IReadOnlyList<MountRiderBody> FindBodies(Engine engine, ArmorPlacementConfig config)
    {
        config.Validate();
        var target = (ClothingTable)engine.Read(config.ClothingTableId);
        var native = MountRiderBodies.Read(engine).ToDictionary(body => body.SetupId);
        var bodies = new List<MountRiderBody>();
        foreach (var (id, route) in target.ClothingBaseEffects)
        {
            var effect = route.CloObjectEffects.LastOrDefault(effect => effect.Index == config.PartIndex);
            if (effect is null)
                continue;
            var setup = engine.Dats.Get<Setup>(id.DataId);
            if (setup is null || config.PartIndex >= setup.Parts.Count)
                continue;
            // Legacy clothing tables also have folded world-object rows.
            var known = native.GetValueOrDefault(id.DataId);
            if (known is null && setup.Parts.Count is (< 17 or > 255))
                continue;
            uint meshId = effect.ModelId.DataId == 0 ? setup.Parts[config.PartIndex].DataId : effect.ModelId.DataId;
            if (meshId >> 24 != 0x01)
                continue;
            var mesh = engine.Dats.Get<GfxObj>(meshId);
            if (mesh is null || !mesh.Flags.HasFlag(GfxObjFlags.HasDrawing) ||
                !mesh.Polygons.Values.Any(polygon => Sides(mesh, polygon, config.SurfaceId) != (false, false)))
                continue;
            bodies.Add(known ?? new MountRiderBody
            {
                Key = $"native-{setup.Id:X8}",
                Name = $"Native setup {setup.Id:X8}",
                SetupId = setup.Id,
                PartCount = setup.Parts.Count,
                DefaultScriptId = setup.DefaultScript.DataId,
                PoseSourceSetupId = setup.Id
            });
        }
        return bodies.OrderBy(body => body.HeritageId == 0).ThenBy(body => body.HeritageId)
            .ThenBy(body => body.Gender).ThenBy(body => body.SetupId).ToArray();
    }

    public static GfxObj TransformMesh(GfxObj original, uint surfaceId, Matrix4x4 matrix)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (matrix.IsIdentity)
            return original;
        var inverse = Inverse(matrix);
        if (!original.Flags.HasFlag(GfxObjFlags.HasDrawing) || original.Polygons.Count == 0)
            throw new InvalidDataException("The armor part has no drawing polygons.");
        if (surfaceId != 0 && surfaceId >> 24 != 0x08)
            throw new InvalidDataException("Select a native surface or use zero for the whole part.");

        var selections = new List<(ushort Id, bool Front, bool Back, bool Separate)>();
        var fixedVertices = original.PhysicsPolygons.Values.SelectMany(polygon => polygon.VertexIds)
            .Select(id => unchecked((ushort)id)).ToHashSet();
        foreach (var (id, polygon) in original.Polygons)
        {
            var active = Sides(original, polygon, 0);
            var selected = Sides(original, polygon, surfaceId);
            bool separate = selected != active;
            if (separate || selected == (false, false))
                fixedVertices.UnionWith(polygon.VertexIds.Select(vertex => unchecked((ushort)vertex)));
            if (selected != (false, false))
                selections.Add((id, selected.Front, selected.Back, separate));
        }
        if (selections.Count == 0)
            throw new InvalidDataException($"Surface {surfaceId:X8} has no drawable polygons on this armor part.");

        var mesh = (GfxObj)ContentPatcher.Parse(original.Id, Engine.Pack(original));
        var normalMatrix = Matrix4x4.Transpose(inverse);
        var linear = matrix;
        linear.Translation = Vector3.Zero;
        bool mirrored = linear.GetDeterminant() < 0;
        int nextVertex = 0, nextPolygon = 0;
        var moved = new Dictionary<ushort, ushort>();
        foreach (var selection in selections)
        {
            var polygon = mesh.Polygons[selection.Id];
            if (selection.Separate)
            {
                // A polygon may expose two different native surfaces. Keep its
                // unselected side in place and move a copy of the selected side.
                var split = new Polygon
                {
                    Stippling = polygon.Stippling,
                    SidesType = polygon.SidesType,
                    PosSurface = polygon.PosSurface,
                    NegSurface = polygon.NegSurface,
                    VertexIds = polygon.VertexIds.ToList(),
                    PosUVIndices = polygon.PosUVIndices.ToList(),
                    NegUVIndices = polygon.NegUVIndices.ToList()
                };
                DisableSide(polygon, selection.Front);
                DisableSide(split, !selection.Front);
                mesh.Polygons.Add(AllocateId(mesh.Polygons, ref nextPolygon, "polygons"), split);
                polygon = split;
            }
            for (int corner = 0; corner < polygon.VertexIds.Count; corner++)
            {
                ushort source = unchecked((ushort)polygon.VertexIds[corner]);
                if (!moved.TryGetValue(source, out ushort destination))
                {
                    destination = fixedVertices.Contains(source) ? AllocateId(mesh.VertexArray.Vertices, ref nextVertex, "vertices") : source;
                    var old = original.VertexArray.Vertices[source];
                    var normal = old.Normal;
                    if (!linear.IsIdentity && normal != Vector3.Zero)
                    {
                        var transformed = Vector3.TransformNormal(normal, normalMatrix);
                        if (transformed != Vector3.Zero)
                            normal = Vector3.Normalize(transformed);
                    }
                    mesh.VertexArray.Vertices[destination] = new SWVertex
                    {
                        Origin = Vector3.Transform(old.Origin, matrix),
                        Normal = normal,
                        UVs = old.UVs.Select(uv => new Vec2Duv { U = uv.U, V = uv.V }).ToList()
                    };
                    moved.Add(source, destination);
                }
                polygon.VertexIds[corner] = unchecked((short)destination);
            }
            if (mirrored)
            {
                polygon.VertexIds.Reverse();
                polygon.PosUVIndices.Reverse();
                polygon.NegUVIndices.Reverse();
            }
        }

        // Native rendering draws the polygon list. A drawing-only BSP terminal
        // encloses the edited and retained faces without touching physics.
        var points = mesh.Polygons.Values.SelectMany(polygon => polygon.VertexIds).Distinct()
            .Select(id => mesh.VertexArray.Vertices[unchecked((ushort)id)].Origin).ToArray();
        Vector3 center = points.Aggregate(Vector3.Min) * .5f + points.Aggregate(Vector3.Max) * .5f;
        float radius = points.Max(point => Vector3.Distance(point, center)) + .001f;
        if (!float.IsFinite(radius))
            throw new InvalidDataException("The placed armor bounds exceed the native mesh range.");
        mesh.SortCenter = center;
        mesh.DrawingBSP = new DrawingBSPTree
        {
            Root = new DrawingBSPNode
            {
                Type = BSPNodeType.BpIn,
                SplittingPlane = new Plane(Vector3.UnitZ, -center.Z),
                BoundingSphere = new Sphere { Origin = center, Radius = radius },
                Polygons = mesh.Polygons.Keys.Order().ToList()
            }
        };
        DatValidation.Validate(mesh);
        return mesh;
    }

    internal static Matrix4x4 Inverse(Matrix4x4 matrix)
    {
        if (!Finite(matrix) || matrix.M14 != 0 || matrix.M24 != 0 || matrix.M34 != 0 || matrix.M44 != 1 ||
            !Matrix4x4.Invert(matrix, out var inverse) || !Finite(inverse))
            throw new InvalidDataException("Placement needs finite offsets and a nonsingular scale.");
        return inverse;
    }

    private static (bool Front, bool Back) Sides(GfxObj mesh, Polygon polygon, uint surfaceId)
    {
        bool front = !polygon.Stippling.HasFlag(StipplingType.NoPos);
        bool back = polygon.SidesType == CullMode.Clockwise && !polygon.Stippling.HasFlag(StipplingType.NoNeg);
        if (surfaceId == 0)
            return (front, back);
        return (front && Matches(polygon.PosSurface), back && Matches(polygon.NegSurface));

        bool Matches(short slot) => slot >= 0 && slot < mesh.Surfaces.Count && mesh.Surfaces[slot].DataId == surfaceId;
    }

    private static void DisableSide(Polygon polygon, bool front)
    {
        polygon.Stippling |= front ? StipplingType.NoPos : StipplingType.NoNeg;
        (front ? polygon.PosUVIndices : polygon.NegUVIndices).Clear();
    }

    private static ushort AllocateId<T>(Dictionary<ushort, T> values, ref int cursor, string label)
    {
        while (cursor <= ushort.MaxValue && values.ContainsKey((ushort)cursor))
            cursor++;
        if (cursor > ushort.MaxValue)
            throw new InvalidDataException($"Placement exceeds the native limit for mesh {label}.");
        return (ushort)cursor++;
    }

    private static bool Finite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
}
