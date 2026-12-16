using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed partial class AssetRecord
{
    public RigEdit? Rig { get; set; }
    public AnimationEdit? Animation { get; set; }
    public MotionTableEdit? MotionTable { get; set; }
}

public sealed class TransformEdit
{
    public float[] Position { get; set; } = [0, 0, 0];
    // Quaternion components are X, Y, Z, W. They are not Euler angles.
    public float[] Rotation { get; set; } = [0, 0, 0, 1];
}
public sealed class PlacementEdit
{
    public uint Placement { get; set; }
    public List<TransformEdit> Parts { get; set; } = [];
}
public sealed class AttachmentEdit
{
    public int Key { get; set; }
    public int Part { get; set; }
    public TransformEdit Transform { get; set; } = new();
}
public sealed class RigEdit
{
    // An empty list removes the parent-index array. -1 represents AC's 0xFFFFFFFF root.
    public List<int> ParentIndices { get; set; } = [];
    public List<PlacementEdit> PlacementFrames { get; set; } = [];
    public List<AttachmentEdit> HoldingLocations { get; set; } = [];
    public List<AttachmentEdit> ConnectionPoints { get; set; } = [];
    public string DefaultAnimation { get; set; } = "0x00000000";
    public string DefaultMotionTable { get; set; } = "0x00000000";
    public string DefaultSoundTable { get; set; } = "0x00000000";
    public string DefaultScript { get; set; } = "0x00000000";
    public string DefaultScriptTable { get; set; } = "0x00000000";
}
public sealed class AnimationFrameEdit
{
    // Hooks are copied from this original frame. -1 creates a frame without hooks.
    // This makes timing edits explicit and keeps arbitrary polymorphic hooks lossless.
    public int SourceFrame { get; set; } = -1;
    public TransformEdit? Root { get; set; }
    public List<TransformEdit> Parts { get; set; } = [];
}
public sealed class AnimationEdit
{
    public uint PartCount { get; set; }
    public List<AnimationFrameEdit> Frames { get; set; } = [];
    public string? FrameDocument { get; set; }
    public string? FrameDocumentHash { get; set; }
    public int FrameCount { get; set; }
}
public sealed class AnimationSegmentEdit
{
    public string AnimationId { get; set; } = "0x03000000";
    public int LowFrame { get; set; }
    // -1 means the end of the clip; negative framerates permit reverse playback.
    public int HighFrame { get; set; } = -1;
    public float Framerate { get; set; } = 30;
}
public sealed class MotionDataEdit
{
    public byte Bitfield { get; set; }
    public byte Flags { get; set; }
    public float[] Velocity { get; set; } = [0, 0, 0];
    public float[] Omega { get; set; } = [0, 0, 0];
    public List<AnimationSegmentEdit> Animations { get; set; } = [];
}
public sealed class MotionEntryEdit
{
    public int Key { get; set; }
    public MotionDataEdit Data { get; set; } = new();
}
public sealed class MotionTransitionEdit
{
    public int Key { get; set; }
    public List<MotionEntryEdit> Motions { get; set; } = [];
}
public sealed class StyleDefaultEdit
{
    public uint Style { get; set; }
    public uint Motion { get; set; }
}
public sealed class MotionTableEdit
{
    public uint DefaultStyle { get; set; }
    public List<StyleDefaultEdit> StyleDefaults { get; set; } = [];
    public List<MotionEntryEdit> Cycles { get; set; } = [];
    public List<MotionEntryEdit> Modifiers { get; set; } = [];
    public List<MotionTransitionEdit> Transitions { get; set; } = [];
}

public static class RigAnimationEditing
{
    public static void Export(DBObj obj, AssetRecord record)
    {
        if (obj is Setup setup)
        {
            record.Rig = new RigEdit
            {
                ParentIndices = setup.ParentIndex.Select(p => unchecked((int)p)).ToList(),
                PlacementFrames = setup.PlacementFrames.Select(p => new PlacementEdit { Placement = (uint)p.Key, Parts = p.Value.Frames.Select(FromFrame).ToList() }).ToList(),
                HoldingLocations = setup.HoldingLocations.Select(p => new AttachmentEdit { Key = (int)p.Key, Part = p.Value.PartId, Transform = FromFrame(p.Value.Frame) }).ToList(),
                ConnectionPoints = setup.ConnectionPoints.Select(p => new AttachmentEdit { Key = (int)p.Key, Part = p.Value.PartId, Transform = FromFrame(p.Value.Frame) }).ToList(),
                DefaultAnimation = JsonFiles.Hex(setup.DefaultAnimation), DefaultMotionTable = JsonFiles.Hex(setup.DefaultMotionTable),
                DefaultSoundTable = JsonFiles.Hex(setup.DefaultSoundTable), DefaultScript = JsonFiles.Hex(setup.DefaultScript), DefaultScriptTable = JsonFiles.Hex(setup.DefaultScriptTable)
            };
        }
        if (obj is Animation animation)
        {
            record.Animation = new AnimationEdit
            {
                PartCount = animation.NumParts,
                Frames = animation.PartFrames.Select((f, i) => new AnimationFrameEdit
                {
                    SourceFrame = i,
                    Root = animation.Flags.HasFlag(AnimationFlags.PosFrames) ? FromFrame(animation.PosFrames[i]) : null,
                    Parts = f.Frames.Select(FromFrame).ToList()
                }).ToList()
            };
        }
        if (obj is MotionTable motion)
        {
            record.MotionTable = new MotionTableEdit
            {
                DefaultStyle = (uint)motion.DefaultStyle,
                StyleDefaults = motion.StyleDefaults.Select(p => new StyleDefaultEdit { Style = (uint)p.Key, Motion = (uint)p.Value }).ToList(),
                Cycles = motion.Cycles.Select(p => new MotionEntryEdit { Key = p.Key, Data = FromMotion(p.Value) }).ToList(),
                Modifiers = motion.Modifiers.Select(p => new MotionEntryEdit { Key = p.Key, Data = FromMotion(p.Value) }).ToList(),
                Transitions = motion.Links.Select(p => new MotionTransitionEdit { Key = p.Key, Motions = p.Value.MotionData.Select(m => new MotionEntryEdit { Key = m.Key, Data = FromMotion(m.Value) }).ToList() }).ToList()
            };
        }
    }

    public static void Apply(DBObj obj, AssetRecord record,string? projectFolder=null)
    {
        if (obj is Setup setup && record.Rig is { } rig)
        {
            bool changedParents = !rig.ParentIndices.SequenceEqual(setup.ParentIndex.Select(p => unchecked((int)p)));
            ValidateParents(rig.ParentIndices, setup.Parts.Count, changedParents);
            setup.ParentIndex = rig.ParentIndices.Select(p => unchecked((uint)p)).ToList();
            if (setup.ParentIndex.Count == 0) setup.Flags &= ~SetupFlags.HasParent; else setup.Flags |= SetupFlags.HasParent;
            var placements = new Dictionary<Placement, AnimationFrame>();
            foreach (var edit in rig.PlacementFrames)
            {
                RequirePartCount(edit.Parts.Count, setup.Parts.Count, "placement frame");
                var key = (Placement)edit.Placement;
                var frame = new AnimationFrame((uint)setup.Parts.Count) { Frames = edit.Parts.Select(ToFrame).ToList() };
                if (setup.PlacementFrames.TryGetValue(key, out var original)) frame.Hooks = original.Hooks;
                if (!placements.TryAdd(key, frame)) throw new InvalidDataException($"Duplicate placement {edit.Placement}.");
            }
            setup.PlacementFrames = placements;
            setup.HoldingLocations = ToAttachments(rig.HoldingLocations, setup.Parts.Count);
            setup.ConnectionPoints = ToAttachments(rig.ConnectionPoints, setup.Parts.Count);
            setup.DefaultAnimation = TypedId(rig.DefaultAnimation, 3);
            setup.DefaultMotionTable = TypedId(rig.DefaultMotionTable, 9);
            setup.DefaultSoundTable = TypedId(rig.DefaultSoundTable, 0x20);
            setup.DefaultScript = TypedId(rig.DefaultScript, 0x33);
            setup.DefaultScriptTable = TypedId(rig.DefaultScriptTable, 0x34);
        }
        if (obj is Animation animation && record.Animation is { } storedClip)
        {
            var clip=storedClip.FrameDocument==null?storedClip:AnimationFrameDocuments.Read(projectFolder??throw new InvalidDataException("An external animation needs its project folder."),storedClip,record.GeneratedTopology!=null);
            if (clip.PartCount != animation.NumParts) throw new InvalidDataException("Keep animation PartCount unchanged. Changing the bone count requires compatible rigs and hooks, which this editor does not author automatically.");
            if (clip.Frames.Count is < 1 or > 100000) throw new InvalidDataException("Animation must contain 1–100,000 frames.");
            bool hasRoot = clip.Frames[0].Root != null;
            if (clip.Frames.Any(f => (f.Root != null) != hasRoot)) throw new InvalidDataException("Provide root motion for every frame, or for none of them.");
            var original = animation.PartFrames.ToArray();
            var frames = new List<AnimationFrame>();
            foreach (var edit in clip.Frames)
            {
                RequirePartCount(edit.Parts.Count, (int)clip.PartCount, "animation frame");
                if (edit.SourceFrame < -1 || edit.SourceFrame >= original.Length) throw new InvalidDataException($"Invalid SourceFrame {edit.SourceFrame}; use -1 for no hooks or an original frame index.");
                var frame = new AnimationFrame(clip.PartCount) { Frames = edit.Parts.Select(ToFrame).ToList() };
                if (edit.SourceFrame >= 0) frame.Hooks = original[edit.SourceFrame].Hooks;
                frames.Add(frame);
            }
            animation.PartFrames = frames;
            animation.PosFrames = hasRoot ? clip.Frames.Select(f => ToFrame(f.Root!)).ToList() : [];
            if (hasRoot) animation.Flags |= AnimationFlags.PosFrames; else animation.Flags &= ~AnimationFlags.PosFrames;
        }
        if (obj is MotionTable motion && record.MotionTable is { } table)
        {
            motion.DefaultStyle = (MotionCommand)table.DefaultStyle;
            var defaults = new Dictionary<MotionCommand, MotionCommand>();
            foreach (var entry in table.StyleDefaults)
                if (!defaults.TryAdd((MotionCommand)entry.Style, (MotionCommand)entry.Motion)) throw new InvalidDataException("Duplicate style-default key.");
            motion.StyleDefaults = defaults;
            motion.Cycles = ToMotions(table.Cycles);
            motion.Modifiers = ToMotions(table.Modifiers);
            motion.Links = [];
            foreach (var transition in table.Transitions)
                if (!motion.Links.TryAdd(transition.Key, new MotionCommandData { MotionData = ToMotions(transition.Motions) })) throw new InvalidDataException("Duplicate motion transition key.");
        }
        Validate(obj);
    }

    public static void Validate(DBObj obj)
    {
        if (obj is Setup setup)
        {
            // Some retail setups contain cycles in this relationship array. Preserve them;
            // Apply rejects new cycles when the user actually changes the array.
            ValidateParents(setup.ParentIndex.Select(p => unchecked((int)p)).ToList(), setup.Parts.Count, false);
            foreach (var placement in setup.PlacementFrames.Values)
            {
                RequirePartCount(placement.Frames.Count, setup.Parts.Count, "placement frame");
                foreach (var frame in placement.Frames) ValidateFrame(frame);
            }
            foreach (var attachment in setup.HoldingLocations.Values.Concat(setup.ConnectionPoints.Values))
            {
                if (attachment.PartId < -1 || attachment.PartId >= setup.Parts.Count) throw new InvalidDataException("Attachment Part index is outside the setup.");
                ValidateFrame(attachment.Frame);
            }
        }
        if (obj is Animation animation)
        {
            if (animation.NumParts > 32767 || animation.PartFrames.Count is < 1 or > 100000) throw new InvalidDataException("Invalid animation part/frame count.");
            if (animation.Flags.HasFlag(AnimationFlags.PosFrames)) RequirePartCount(animation.PosFrames.Count, animation.PartFrames.Count, "root-motion track");
            foreach (var frame in animation.PosFrames) ValidateFrame(frame);
            foreach (var frame in animation.PartFrames)
            {
                RequirePartCount(frame.Frames.Count, (int)animation.NumParts, "animation frame");
                foreach (var transform in frame.Frames) ValidateFrame(transform);
            }
        }
        if (obj is MotionTable motion)
            foreach (var data in MotionDataValues(motion))
            {
                if (data.Anims.Count > 255) throw new InvalidDataException("A motion entry can contain at most 255 animation segments.");
                CheckVector(data.Velocity, "motion velocity"); CheckVector(data.Omega, "motion angular velocity");
                foreach (var segment in data.Anims)
                {
                    TypedId(JsonFiles.Hex(segment.AnimId), 3, false);
                    if (!float.IsFinite(segment.Framerate) || Math.Abs(segment.Framerate) > 10000) throw new InvalidDataException("Motion framerate must be finite and within ±10,000.");
                    // Retail tables use descending endpoints for reverse motion, count-valued
                    // hold/end boundaries, and -1 for the whole-clip sentinel.
                    if (segment.LowFrame < -1 || segment.HighFrame < -1) throw new InvalidDataException("Invalid animation segment frame range; the minimum sentinel is -1.");
                }
            }
    }

    public static void ValidateCompatibility(DBObj obj, Func<uint, DBObj?> resolve, DBObj? original = null, Func<uint, DBObj?>? resolveOriginal = null)
    {
        var baselineRanges = new HashSet<(uint Id, int Low, int High)>();
        MotionTable? baselineTable = original as MotionTable;
        if (original is Setup originalSetup && originalSetup.DefaultMotionTable.DataId != 0 && resolveOriginal?.Invoke(originalSetup.DefaultMotionTable) is MotionTable originalTable) baselineTable = originalTable;
        if (baselineTable != null)
            foreach (var old in MotionDataValues(baselineTable).SelectMany(m => m.Anims)) baselineRanges.Add((old.AnimId, old.LowFrame, old.HighFrame));
        void CheckSegment(AnimData segment, int? expectedParts, bool preservePartException = false)
        {
            if (resolve(segment.AnimId) is not Animation clip) throw new InvalidDataException($"Missing animation {segment.AnimId.DataId:X8}.");
            bool unchangedPartException = preservePartException && resolveOriginal?.Invoke(segment.AnimId) is Animation sourceClip && sourceClip.NumParts == clip.NumParts;
            if (expectedParts.HasValue && clip.NumParts != expectedParts.Value && !unchangedPartException) throw new InvalidDataException($"Animation {clip.Id:X8} has {clip.NumParts} parts; setup requires {expectedParts.Value}.");
            bool legacyRange = baselineRanges.Contains((segment.AnimId, segment.LowFrame, segment.HighFrame))
                && resolveOriginal?.Invoke(segment.AnimId) is Animation originalClip && originalClip.PartFrames.Count == clip.PartFrames.Count;
            if ((segment.LowFrame > clip.PartFrames.Count || segment.HighFrame > clip.PartFrames.Count) && !legacyRange) throw new InvalidDataException($"Motion frame range exceeds animation {clip.Id:X8} ({clip.PartFrames.Count} frames). Existing retail clamped ranges may be preserved, but new out-of-range endpoints are rejected.");
        }
        if (obj is MotionTable motion)
            foreach (var segment in MotionDataValues(motion).SelectMany(m => m.Anims)) CheckSegment(segment, null);
        if (obj is Setup setup)
        {
            var baseline = original as Setup;
            bool samePartCount = baseline != null && baseline.Parts.Count == setup.Parts.Count;
            if (setup.DefaultAnimation.DataId != 0)
            {
                if (resolve(setup.DefaultAnimation) is not Animation animation) throw new InvalidDataException("Setup default animation was not found.");
                bool unchangedDefault = samePartCount && baseline!.DefaultAnimation.DataId == setup.DefaultAnimation.DataId
                    && resolveOriginal?.Invoke(baseline.DefaultAnimation) is Animation sourceAnimation && sourceAnimation.NumParts == animation.NumParts;
                if (animation.NumParts != setup.Parts.Count && !unchangedDefault) throw new InvalidDataException("Setup and default animation have different part counts.");
            }
            if (setup.DefaultMotionTable.DataId != 0)
            {
                if (resolve(setup.DefaultMotionTable) is not MotionTable table) throw new InvalidDataException("Setup default motion table was not found.");
                var baselineIds = new HashSet<uint>();
                if (samePartCount && baseline!.DefaultMotionTable.DataId == setup.DefaultMotionTable.DataId && resolveOriginal?.Invoke(baseline.DefaultMotionTable) is MotionTable baselineMotion)
                    baselineIds.UnionWith(MotionDataValues(baselineMotion).SelectMany(m => m.Anims).Select(a => a.AnimId.DataId));
                foreach (var segment in MotionDataValues(table).SelectMany(m => m.Anims)) CheckSegment(segment, setup.Parts.Count, baselineIds.Contains(segment.AnimId));
            }
        }
    }

    public static IEnumerable<uint> OwnedDependencies(DBObj obj)
    {
        if (obj is Setup setup) { yield return setup.DefaultAnimation; yield return setup.DefaultMotionTable; }
        if (obj is MotionTable motion) foreach (var segment in MotionDataValues(motion).SelectMany(m => m.Anims)) yield return segment.AnimId;
    }
    public static void Remap(DBObj obj, Dictionary<uint, uint> map)
    {
        uint M(uint id) => map.GetValueOrDefault(id, id);
        if (obj is Setup setup)
        {
            setup.DefaultAnimation = M(setup.DefaultAnimation); setup.DefaultMotionTable = M(setup.DefaultMotionTable);
            setup.DefaultSoundTable = M(setup.DefaultSoundTable); setup.DefaultScript = M(setup.DefaultScript); setup.DefaultScriptTable = M(setup.DefaultScriptTable);
        }
        if (obj is MotionTable motion) foreach (var segment in MotionDataValues(motion).SelectMany(m => m.Anims)) segment.AnimId = M(segment.AnimId);
    }

    /// <summary>Stored AC part-to-setup frames, not a modern skinning retargeter.</summary>
    public static Matrix4x4[] BuildPose(Setup setup, Animation? animation = null, int frame = 0)
    {
        Validate(setup);
        AnimationFrame? pose = null; var root = Matrix4x4.Identity;
        if (animation != null)
        {
            Validate(animation);
            if (animation.NumParts != setup.Parts.Count) throw new InvalidDataException("Preview clip and setup part counts do not match.");
            if (frame < 0 || frame >= animation.PartFrames.Count) throw new InvalidDataException("Preview frame is outside the clip.");
            pose = animation.PartFrames[frame];
            if (animation.Flags.HasFlag(AnimationFlags.PosFrames)) root = Matrix(animation.PosFrames[frame]);
        }
        else if (!setup.PlacementFrames.TryGetValue(Placement.Resting, out pose) && !setup.PlacementFrames.TryGetValue(Placement.Default, out pose)) pose = setup.PlacementFrames.Values.FirstOrDefault();
        var matrices = new Matrix4x4[setup.Parts.Count];
        for (int i = 0; i < matrices.Length; i++)
        {
            var scale = setup.DefaultScale.Count > i ? setup.DefaultScale[i] : Vector3.One;
            matrices[i] = Matrix4x4.CreateScale(scale) * (pose != null && pose.Frames.Count > i ? Matrix(pose.Frames[i]) : Matrix4x4.Identity) * root;
        }
        return matrices;
    }

    private static TransformEdit FromFrame(Frame frame) => new() { Position = [frame.Origin.X, frame.Origin.Y, frame.Origin.Z], Rotation = [frame.Orientation.X, frame.Orientation.Y, frame.Orientation.Z, frame.Orientation.W] };
    private static Frame ToFrame(TransformEdit transform)
    {
        if (transform.Position == null || transform.Position.Length != 3 || transform.Rotation == null || transform.Rotation.Length != 4) throw new InvalidDataException("Transform Position must be XYZ and Rotation must be quaternion XYZW.");
        var frame = new Frame { Origin = new Vector3(transform.Position[0], transform.Position[1], transform.Position[2]), Orientation = new Quaternion(transform.Rotation[0], transform.Rotation[1], transform.Rotation[2], transform.Rotation[3]) };
        ValidateFrame(frame); return frame;
    }
    private static void ValidateFrame(Frame frame)
    {
        if (frame == null) throw new InvalidDataException("Missing transform frame.");
        CheckVector(frame.Origin, "frame position");
        var q = frame.Orientation;
        if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W) || Math.Abs(q.LengthSquared() - 1) > 0.02f)
            throw new InvalidDataException("Rotation must be a finite unit quaternion (X,Y,Z,W). Normalize it before importing.");
    }
    private static void CheckVector(Vector3 vector, string name)
    {
        if (!float.IsFinite(vector.X) || !float.IsFinite(vector.Y) || !float.IsFinite(vector.Z) || Math.Abs(vector.X) > 1000000 || Math.Abs(vector.Y) > 1000000 || Math.Abs(vector.Z) > 1000000) throw new InvalidDataException($"Invalid {name}; use finite values within ±1,000,000.");
    }
    private static Matrix4x4 Matrix(Frame frame) => Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(frame.Orientation)) * Matrix4x4.CreateTranslation(frame.Origin);
    private static void RequirePartCount(int actual, int expected, string label) { if (actual != expected) throw new InvalidDataException($"{label} contains {actual} transforms; expected {expected}."); }
    private static void ValidateParents(List<int> parents, int count, bool rejectCycles)
    {
        if (parents.Count == 0) return;
        RequirePartCount(parents.Count, count, "parent array");
        for (int i = 0; i < count; i++)
        {
            if (parents[i] < -1 || parents[i] >= count) throw new InvalidDataException($"Invalid parent index for part {i}. Use -1 or a self-reference for a root.");
            if (rejectCycles)
            {
                var visited = new HashSet<int>(); int part = i;
                while (part >= 0) { if (!visited.Add(part)) throw new InvalidDataException("Rig parent hierarchy contains a cycle."); if (parents[part] == part) break; part = parents[part]; }
            }
        }
    }
    private static uint TypedId(string value, uint type, bool zero = true)
    {
        uint id = JsonFiles.Id(value);
        if (id == 0 && zero) return 0;
        if (id >> 24 != type) throw new InvalidDataException($"Reference {value} must be a type {type:X2} ID."); return id;
    }
    private static Dictionary<ParentLocation, LocationType> ToAttachments(List<AttachmentEdit> edits, int count)
    {
        var result = new Dictionary<ParentLocation, LocationType>();
        foreach (var edit in edits)
        {
            if (edit.Part < -1 || edit.Part >= count) throw new InvalidDataException("Attachment Part index is outside the setup.");
            if (!result.TryAdd((ParentLocation)edit.Key, new LocationType { PartId = edit.Part, Frame = ToFrame(edit.Transform) })) throw new InvalidDataException("Duplicate attachment location key.");
        }
        return result;
    }
    private static MotionDataEdit FromMotion(MotionData data) => new()
    {
        Bitfield = data.Bitfield, Flags = (byte)data.Flags, Velocity = [data.Velocity.X, data.Velocity.Y, data.Velocity.Z], Omega = [data.Omega.X, data.Omega.Y, data.Omega.Z],
        Animations = data.Anims.Select(a => new AnimationSegmentEdit { AnimationId = JsonFiles.Hex(a.AnimId), LowFrame = a.LowFrame, HighFrame = a.HighFrame, Framerate = a.Framerate }).ToList()
    };
    private static Dictionary<int, MotionData> ToMotions(List<MotionEntryEdit> entries)
    {
        var result = new Dictionary<int, MotionData>();
        foreach (var entry in entries)
        {
            var edit = entry.Data;
            if (edit.Velocity == null || edit.Velocity.Length != 3 || edit.Omega == null || edit.Omega.Length != 3) throw new InvalidDataException("Motion Velocity and Omega must be XYZ arrays.");
            var data = new MotionData { Bitfield = edit.Bitfield, Flags = (MotionDataFlags)edit.Flags, Velocity = new Vector3(edit.Velocity[0], edit.Velocity[1], edit.Velocity[2]), Omega = new Vector3(edit.Omega[0], edit.Omega[1], edit.Omega[2]), Anims = edit.Animations.Select(a => new AnimData { AnimId = TypedId(a.AnimationId, 3, false), LowFrame = a.LowFrame, HighFrame = a.HighFrame, Framerate = a.Framerate }).ToList() };
            if (!result.TryAdd(entry.Key, data)) throw new InvalidDataException("Duplicate motion entry key.");
        }
        return result;
    }
    private static IEnumerable<MotionData> MotionDataValues(MotionTable motion) => motion.Cycles.Values.Concat(motion.Modifiers.Values).Concat(motion.Links.Values.SelectMany(l => l.MotionData.Values));
}
