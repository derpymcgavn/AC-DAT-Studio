using DatReaderWriter.DBObjs;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;

namespace ACAssetTool;

public static partial class MountAssets
{
    private static void ValidateSharedAppearance(AssetRecord record,AssetProject project,IReadOnlyDictionary<uint,DBObj> objects)
    {
        var variant=record.GeneratedTopology!;
        uint sharedId=JsonFiles.Id(variant.SharedFromSetupId!);
        var source=project.Records.SingleOrDefault(r=>JsonFiles.Id(r.Id)==sharedId);
        if(source?.GeneratedTopology is not { } basis||basis.SharedFromSetupId!=null||source.Kind!=nameof(Setup)||
            !objects.TryGetValue(sharedId,out var sourceObject)||sourceObject is not Setup original||
            !objects.TryGetValue(JsonFiles.Id(record.Id),out var variantObject)||variantObject is not Setup appearance)
            throw new InvalidDataException("A shared mount appearance must reference a complete nonvariant generated setup in the same project.");
        string baseKey=string.IsNullOrWhiteSpace(basis.BaseProfileKey)?basis.ProfileKey:basis.BaseProfileKey;
        if(variant.BaseProfileKey!=baseKey||string.IsNullOrWhiteSpace(variant.VariantName)||variant.VariantName.Length>100||
            variant.PartCount!=basis.PartCount||variant.RiderSetupId!=basis.RiderSetupId||variant.MountSetupId!=basis.MountSetupId||
            RiderPartCount(variant)!=RiderPartCount(basis)||variant.NativeRiderScale!=basis.NativeRiderScale||variant.RiderKey!=basis.RiderKey||
            variant.CollisionScale!=basis.CollisionScale||variant.UseRiderCollision!=basis.UseRiderCollision||
            record.SourceId!=source.SourceId||record.BinaryHash!=source.BinaryHash||
            variant.PoseSourceHashes.Count!=basis.PoseSourceHashes.Count||variant.PoseSourceHashes.Any(p=>!basis.PoseSourceHashes.TryGetValue(p.Key,out var hash)||hash!=p.Value))
            throw new InvalidDataException("A shared mount appearance must retain its base body, collision policy, source identity and pose provenance.");
        int prefix=RiderPartCount(basis);
        if(appearance.Parts.Count!=basis.PartCount||original.Parts.Count!=basis.PartCount||basis.PartCount<=prefix||
            !appearance.Parts.Take(prefix).SequenceEqual(original.Parts.Take(prefix))||
            !CanonicalSetup(appearance).SequenceEqual(CanonicalSetup(original)))
            throw new InvalidDataException("A shared mount appearance must preserve all rider slots, rig placements, scales, collision and motion bindings; only suffix materials may differ.");
        for(int index=prefix;index<appearance.Parts.Count;index++)
        {
            uint a=appearance.Parts[index],b=original.Parts[index];
            if(a==b)continue;
            if(!objects.TryGetValue(a,out var ao)||ao is not GfxObj am||!objects.TryGetValue(b,out var bo)||bo is not GfxObj bm||
                !CanonicalGeometry(am).SequenceEqual(CanonicalGeometry(bm)))
                throw new InvalidDataException("A mount color variant may change suffix materials but must retain the exact native suffix geometry.");
        }
    }

    private static byte[] CanonicalSetup(Setup source)
    {
        var copy=new Setup();copy.Unpack(new DatBinReader(Engine.Pack(source)));copy.Id=0;
        copy.Parts=copy.Parts.Select(_=>(QualifiedDataId<GfxObj>)0u).ToList();
        copy.DefaultScript=0;
        return Engine.Pack(copy);
    }

    private static byte[] CanonicalGeometry(GfxObj source)
    {
        var copy=new GfxObj();copy.Unpack(new DatBinReader(Engine.Pack(source)));copy.Id=0;
        copy.Surfaces=copy.Surfaces.Select(_=>(QualifiedDataId<Surface>)0u).ToList();
        return Engine.Pack(copy);
    }
}
