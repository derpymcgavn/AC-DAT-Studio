using System.Numerics;

namespace ACAssetTool;

public sealed record ArmorPainterDonorResult(
    ArmorBuilderDocument Document,
    IReadOnlyDictionary<int, int> RetainedMaterialIndices,
    IReadOnlyList<int> ReplacedParts);

/// <summary>Combines drawable native replacement pieces on one verified body and bind pose.</summary>
public static class ArmorPainterDonors
{
    public static ArmorPainterDonorResult ReplaceParts(
        Engine engine,
        ArmorBuilderDocument document,
        uint donorClothingTableId,
        IEnumerable<int> partIndices)
    {
        var replacements = partIndices.Distinct().Order().ToArray();
        if (replacements.Length == 0)
            throw new InvalidDataException("Choose at least one native donor part.");

        ArmorGeometry.ValidateNative(document, engine);
        var merged = ArmorGeometry.Clone(document);
        var donor = ArmorGeometry.Clone(document);
        ArmorGeometry.ImportNativeExample(engine, donor, donorClothingTableId);
        var donorParts = donor.Assignments.Select(assignment => assignment.PartIndex).ToHashSet();
        if (replacements.Any(part => !donorParts.Contains(part)))
            throw new InvalidDataException("The selected donor has no drawable geometry for one or more of those body parts.");

        var selected = replacements.ToHashSet();
        var retainedAssignments = merged.Assignments.Where(assignment => !selected.Contains(assignment.PartIndex))
            .ToDictionary(assignment => assignment.TriangleId);
        var addedAssignments = donor.Assignments.Where(assignment => selected.Contains(assignment.PartIndex))
            .ToDictionary(assignment => assignment.TriangleId);
        var retainedTriangles = merged.Triangles.Where(triangle => retainedAssignments.ContainsKey(triangle.Id)).ToArray();
        var addedTriangles = donor.Triangles.Where(triangle => addedAssignments.ContainsKey(triangle.Id)).ToArray();

        var retainedMaterials = retainedTriangles.Select(triangle => triangle.Material).ToHashSet();
        var addedMaterials = addedTriangles.Select(triangle => triangle.Material).ToHashSet();
        var materials = new List<ArmorBuilderMaterial>();
        var retainedIndices = new Dictionary<int, int>();
        var addedIndices = new Dictionary<int, int>();
        var nativeIndices = new Dictionary<(uint Surface, uint Texture, uint Palette, uint Clothing), int>();
        foreach (var material in merged.Materials.Where(material => retainedMaterials.Contains(material.Index)))
        {
            retainedIndices.Add(material.Index, materials.Count);
            material.Index = materials.Count;
            if (material.NativeClothingTableId == 0 && material.NativeTextureId != 0)
                material.NativeClothingTableId = merged.NativeClothingTableId;
            materials.Add(material);
            if (material.UseNativeTexture && string.IsNullOrWhiteSpace(material.TexturePath))
                nativeIndices.TryAdd(NativeMaterialKey(material), material.Index);
        }
        foreach (var material in donor.Materials.Where(material => addedMaterials.Contains(material.Index)))
        {
            var key = NativeMaterialKey(material);
            if (!nativeIndices.TryGetValue(key, out int index))
            {
                index = materials.Count;
                nativeIndices.Add(key, index);
                materials.Add(material);
            }
            addedIndices.Add(material.Index, index);
            material.Index = index;
        }
        if (materials.Count > short.MaxValue)
            throw new InvalidDataException("The assembled armor has too many material slots.");

        // Imported native corners are already in the body's bind pose. Store them
        // in the document's source space so its existing source fit does not move them.
        var sourceFit = ArmorGeometry.Matrix(merged.SourceTransform);
        if (!Matrix4x4.Invert(sourceFit, out var sourceSpace))
            throw new InvalidDataException("The current source fit cannot be inverted.");
        if (sourceFit != Matrix4x4.Identity)
        {
            var toSourceNormal = Matrix4x4.Transpose(sourceFit);
            foreach (var corner in addedTriangles.SelectMany(triangle => triangle.Corners))
            {
                var position = Vector3.Transform(new Vector3(corner.Position), sourceSpace);
                var normal = Vector3.Normalize(Vector3.TransformNormal(new Vector3(corner.Normal), toSourceNormal));
                corner.Position = [position.X, position.Y, position.Z];
                corner.Normal = [normal.X, normal.Y, normal.Z];
            }
        }
        foreach (int part in replacements)
        {
            merged.Parts[part].FitTransform = ArmorGeometry.Identity;
            merged.Parts[part].PreserveBodyUnderlay = false;
        }

        merged.Materials = materials;
        merged.Triangles = [];
        merged.Assignments = [];
        Append(merged, retainedTriangles, retainedAssignments, retainedIndices);
        Append(merged, addedTriangles, addedAssignments, addedIndices);
        foreach (var pin in donor.NativeRecordHashes)
            merged.NativeRecordHashes[pin.Key] = pin.Value;

        if (retainedTriangles.Length == 0)
        {
            merged.SourceObjPath = donor.SourceObjPath;
            merged.SourceSHA256 = donor.SourceSHA256;
            merged.NativeClothingTableId = donorClothingTableId;
            merged.PreserveBodyUnderlay = donor.PreserveBodyUnderlay;
        }
        else if (merged.NativeClothingTableId != donorClothingTableId)
        {
            merged.NativeClothingTableId = 0;
            if (string.IsNullOrWhiteSpace(merged.SourceObjPath))
                merged.SourceSHA256 = "";
        }

        ArmorGeometry.Validate(merged);
        return new(merged, retainedIndices, replacements);
    }

    private static (uint Surface, uint Texture, uint Palette, uint Clothing) NativeMaterialKey(ArmorBuilderMaterial material) =>
        (material.NativeSurfaceId, material.NativeTextureId, material.NativePaletteId, material.NativeClothingTableId);

    private static void Append(
        ArmorBuilderDocument target,
        IEnumerable<ArmorBuilderTriangle> triangles,
        IReadOnlyDictionary<int, ArmorTriangleAssignment> assignments,
        IReadOnlyDictionary<int, int> materials)
    {
        foreach (var triangle in triangles)
        {
            var assignment = assignments[triangle.Id];
            triangle.Id = target.Triangles.Count;
            triangle.Material = materials[triangle.Material];
            assignment.TriangleId = triangle.Id;
            target.Triangles.Add(triangle);
            target.Assignments.Add(assignment);
        }
    }
}
