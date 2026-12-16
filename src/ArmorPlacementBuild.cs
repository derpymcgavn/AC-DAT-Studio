using System.Numerics;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

internal static class ArmorPlacementBuild
{
    internal static void Build(Engine engine, ArmorPlacementConfig config, string output, Action<string> log)
    {
        output = Path.GetFullPath(output);
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Choose a new folder for the DAT copies.");

        var source = (ClothingTable)engine.Read(config.ClothingTableId);
        var clothing = (ClothingTable)ContentPatcher.Parse(source.Id, Engine.Pack(source));
        var clones = new Dictionary<(uint MeshId, Matrix4x4 Transform), uint>();
        var records = new Dictionary<uint, byte[]>();
        uint nextMeshId = 0x0100FFFF;

        foreach (var (setupId, fit) in config.Fits.OrderBy(route => route.Key))
        {
            var transform = fit.ToMatrix();
            if (transform.IsIdentity) continue;
            if (!clothing.ClothingBaseEffects.TryGetValue(setupId, out var route))
                throw new InvalidDataException($"The clothing table has no fit for body {setupId:X8}.");
            var attachment = route.CloObjectEffects.SingleOrDefault(effect => effect.Index == config.PartIndex)
                ?? throw new InvalidDataException($"Body {setupId:X8} has no clothing on part {config.PartIndex}.");
            var setup = (Setup)engine.Read(setupId);
            if ((uint)config.PartIndex >= setup.Parts.Count)
                throw new InvalidDataException($"Part {config.PartIndex} is outside the rig for body {setupId:X8}.");
            uint meshId = attachment.ModelId.DataId;
            if (meshId == 0) meshId = setup.Parts[config.PartIndex].DataId;
            var key = (meshId, transform);
            if (!clones.TryGetValue(key, out uint cloneId))
            {
                while (nextMeshId > 0x01000000 &&
                       (engine.Dats.Portal.Tree.HasFile(nextMeshId) || engine.Dats.HighRes.Tree.HasFile(nextMeshId)))
                    nextMeshId--;
                if (nextMeshId == 0x01000000)
                    throw new InvalidDataException("The source DATs have no unused rigid mesh IDs.");
                cloneId = nextMeshId--;
                var placed = ArmorPlacement.TransformMesh((GfxObj)engine.Read(meshId), config.SurfaceId, transform);
                placed.Id = cloneId;
                records.Add(cloneId, Engine.Pack(placed));
                clones.Add(key, cloneId);
            }
            attachment.ModelId.DataId = cloneId;
        }

        if (clones.Count == 0)
            throw new InvalidOperationException("Save at least one manual adjustment before building DAT copies.");
        records.Add(clothing.Id, Engine.Pack(clothing));
        var destinations = records.Keys.ToDictionary(id => id, _ => "client_portal.dat");
        string root = JsonFiles.Hex(clothing.Id);
        var project = new AssetProject
        {
            RootId = root, RootIds = [root],
            SourceHashes = Engine.DatNames.ToDictionary(name => name, name => Engine.Hash(Path.Combine(engine.Source, name)))
        };
        DatPublisher.Publish(engine, project, output, records, destinations, records.Keys.ToDictionary(id => id), true, log);
    }
}
