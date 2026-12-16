namespace ACAssetTool;

/// <summary>Portable, sampled rigid-part poses. Coordinates are AC XYZ (Z up), rotations XYZW.</summary>
public sealed class MountBakeDocument
{
    public int Version { get; set; } = 1;
    public string SourcePortalHash { get; set; } = "";
    public Dictionary<string,string> PoseSourceHashes { get; set; } = [];
    public List<MountBakeProfile> Profiles { get; set; } = [];
}

public sealed class MountBakeProfile
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseProfileKey { get; set; } = "";
    public string VariantName { get; set; } = "Native";
    public string RiderKey { get; set; } = "";
    public string RiderName { get; set; } = "";
    public float NativeRiderScale { get; set; } = 1;
    public string CommandKey { get; set; } = "";
    // Native mount-part index, excluding the rider prefix; null retains legacy form-specific policy.
    public int? SeatPartIndex { get; set; }
    public float[]? SeatAnchorLocal { get; set; }
    public uint RiderSetupId { get; set; }
    public uint MountSetupId { get; set; }
    // The source collision scale. Part transforms and Part.Scale already contain final visual scale.
    public float MountScale { get; set; } = 1;
    public int RiderPartCount { get; set; }
    public List<MountBakePart> Parts { get; set; } = [];
    public List<MountBakeClip> Clips { get; set; } = [];
}

public sealed class MountBakePart
{
    // Zero without ObjFile retains an invisible part slot; zero with ObjFile creates a solid mesh.
    public uint MeshId { get; set; }
    public float[] Scale { get; set; } = [1,1,1];
    public string? ObjFile { get; set; }
    // Packed AARRGGBB, used only for the single material of an OBJ part.
    public uint? Color { get; set; }
}

public sealed class MountBakeClip
{
    public string Name { get; set; } = "";
    public uint Command { get; set; }
    public float Fps { get; set; } = 30;
    public float[] Velocity { get; set; } = [0,0,0];
    public List<List<TransformEdit>> Frames { get; set; } = [];
    public int FrameCount { get; set; }
}

public sealed class MountBakeBundle
{
    public string Kind {get;set;}="ACAssetTool.MountBodyBundle";
    public int Version {get;set;}=1;
    public string SourcePortalHash {get;set;}="";
    public List<MountBakeBodyPack> BodyPacks {get;set;}=[];
}
public sealed class MountBakeBodyPack
{
    public string RiderKey {get;set;}="";
    public string RiderName {get;set;}="";
    public uint RiderSetupId {get;set;}
    public float NativeRiderScale {get;set;}=1;
    public string File {get;set;}="";
    public string Sha256 {get;set;}="";
    public List<MountBakeProfile> Profiles {get;set;}=[];
}

public sealed partial class AssetRecord
{
    public GeneratedTopologyEdit? GeneratedTopology { get; set; }
    public bool MountHiddenMesh { get; set; }
    public uint? MountSolidColor { get; set; }
}

/// <summary>Explicit topology authoring on private staged templates, validated as one complete group.</summary>
public sealed class GeneratedTopologyEdit
{
    public int Version { get; set; } = 1;
    public string Group { get; set; } = "";
    public string OwnerSetupId { get; set; } = "";
    public string ProfileKey { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public string BaseProfileKey { get; set; } = "";
    public string VariantName { get; set; } = "Native";
    public string RiderKey { get; set; } = "";
    public string RiderName { get; set; } = "";
    public float NativeRiderScale { get; set; } = 1;
    public int RiderPartCount { get; set; }
    public string CommandKey { get; set; } = "";
    public int PartCount { get; set; }
    // Appearance-only setup with an otherwise identical validated base rig and clips.
    public string? SharedFromSetupId { get; set; }
    // Optional alternate controls; the normal setup motion binding remains unchanged.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FlightMotionTableId { get; set; }
    public uint RiderSetupId { get; set; }
    public uint MountSetupId { get; set; }
    public float CollisionScale { get; set; } = 1;
    public bool UseRiderCollision { get; set; }
    public float[] BoundsCenter { get; set; } = [0,0,0];
    public float BoundsRadius { get; set; }
    public Dictionary<string,string> PoseSourceHashes { get; set; } = [];
}
