using System.Numerics;
using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public sealed record PartKey(int Part, int Frame, Vector3 Offset, Quaternion Rotation);

public sealed class PartKeyframeProject
{
    public int Version { get; init; } = 1;
    public uint SetupId { get; init; }
    public string SetupHash { get; init; } = "";
    public uint SourceClipId { get; init; }
    public string? SourceClipHash { get; init; }
    public int FrameCount { get; init; }
    public double FramesPerSecond { get; set; } = 30;
    public List<PartKey> Keys { get; init; } = [];
}

public sealed class PartKeyframes
{
    private static readonly System.Text.Json.JsonSerializerOptions ProjectJson = new(JsonFiles.Options)
        { IncludeFields = true, IgnoreReadOnlyProperties = true };
    public PartKeyframeProject Project { get; }
    public Setup Setup { get; }
    private readonly Animation? source;
    private readonly IReadOnlyList<Frame> reference;
    private readonly SortedList<int, PartKey>[] tracks;

    public PartKeyframes(Engine engine, uint setupId, uint clipId, int frameCount = 90)
        : this(engine, Create(engine, setupId, clipId, frameCount)) { }

    internal PartKeyframes(Engine engine, PartKeyframeProject project)
    {
        Project = project;
        if (project.Version != 1 || project.SetupId >> 24 != 2
            || project.SourceClipId != 0 && project.SourceClipId >> 24 != 3
            || project.FrameCount is < 1 or > 1800)
            throw new InvalidDataException("Choose a compatible setup and a clip of 1–1800 frames.");
        Setup = (Setup)engine.Read(project.SetupId);
        if (project.SetupHash != Fingerprint(engine, project.SetupId)
            || project.SourceClipId != 0 && project.SourceClipHash != Fingerprint(engine, project.SourceClipId))
            throw new InvalidDataException("This keyframe project was saved against a different setup or source clip.");
        if (project.SourceClipId != 0)
        {
            source = (Animation)engine.Read(project.SourceClipId);
            if (source.NumParts != Setup.Parts.Count || source.PartFrames.Count != project.FrameCount)
                throw new InvalidDataException("The setup and source clip must have the same number of parts.");
            RigAnimationEditing.Validate(source);
        }
        RigAnimationEditing.Validate(Setup);
        var placement = Setup.PlacementFrames.GetValueOrDefault(Placement.Resting)
            ?? Setup.PlacementFrames.GetValueOrDefault(Placement.Default)
            ?? Setup.PlacementFrames.Values.FirstOrDefault();
        reference = placement is not null ? placement.Frames : Enumerable.Range(0, Setup.Parts.Count)
            .Select(_ => new Frame { Origin = Vector3.Zero, Orientation = Quaternion.Identity }).ToArray();
        tracks = Enumerable.Range(0, Setup.Parts.Count).Select(_ => new SortedList<int, PartKey>()).ToArray();
        CheckRate(project.FramesPerSecond);
        foreach (var key in Project.Keys)
        {
            CheckKey(key);
            if (!tracks[key.Part].TryAdd(key.Frame, key))
                throw new InvalidDataException("A part already has a key on that frame.");
        }
    }

    public void Set(PartKey key)
    {
        CheckKey(key);
        tracks[key.Part][key.Frame] = key with { Rotation = Quaternion.Normalize(key.Rotation) };
    }

    public void Remove(int part, int frame) => tracks[part].Remove(frame);
    public IReadOnlyList<int> KeyedFrames(int part) => tracks[part].Keys.ToArray();

    public PartKey Sample(int part, int frame)
    {
        var track = tracks[part];
        if (track.TryGetValue(frame, out var exact)) return exact;
        var before = new PartKey(part, 0, Vector3.Zero, Quaternion.Identity);
        foreach (var next in track.Values)
        {
            if (next.Frame > frame)
            {
                float t = (float)(frame - before.Frame) / (next.Frame - before.Frame);
                return new(part, frame, Vector3.Lerp(before.Offset, next.Offset, t),
                    Quaternion.Normalize(Quaternion.Slerp(before.Rotation, next.Rotation, t)));
            }
            before = next;
        }
        return before with { Frame = frame };
    }

    public Matrix4x4[] Pose(int frame)
    {
        // Keep the rig in view for pose edits. The native root-motion deltas are baked untouched.
        return Enumerable.Range(0, Setup.Parts.Count).Select(part =>
        {
            var scale = Setup.DefaultScale.Count > part ? Setup.DefaultScale[part] : Vector3.One;
            return Matrix4x4.CreateScale(scale) * Matrix(Transform(part, frame));
        }).ToArray();
    }

    public void Save(string path)
    {
        CheckRate(Project.FramesPerSecond);
        Project.Keys.Clear();
        Project.Keys.AddRange(tracks.SelectMany(track => track.Values));
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(pending, System.Text.Json.JsonSerializer.Serialize(Project, ProjectJson));
        File.Move(pending, path, true);
    }

    public static PartKeyframes Open(Engine engine, string path) => new(engine,
        System.Text.Json.JsonSerializer.Deserialize<PartKeyframeProject>(File.ReadAllText(path), ProjectJson)
        ?? throw new InvalidDataException("The keyframe project is empty."));

    public Animation Bake(uint id)
    {
        if (id >> 24 != 3) throw new InvalidDataException("Animation IDs begin with 03.");
        CheckRate(Project.FramesPerSecond);
        var animation = new Animation { Id = id, NumParts = (uint)Setup.Parts.Count };
        if (source != null)
        {
            animation.Flags = source.Flags;
            animation.PosFrames = source.PosFrames.ToList();
        }
        for (int i = 0; i < Project.FrameCount; i++)
        {
            int frame = i;
            animation.PartFrames.Add(new AnimationFrame(animation.NumParts)
            {
                Frames = Enumerable.Range(0, Setup.Parts.Count).Select(part => Transform(part, frame)).ToList(),
                Hooks = source is null ? [] : source.PartFrames[frame].Hooks.ToList()
            });
        }
        RigAnimationEditing.Validate(animation);
        return animation;
    }

    public uint WriteDatCopies(Engine engine, string output, Action<string> log)
    {
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new DAT output folder.");
        var used = Engine.DatNames.SelectMany(name => engine.Database(name).Tree)
            .Where(entry => entry.Id >> 24 == 3).Select(entry => entry.Id).ToHashSet();
        uint id = Enumerable.Range(0x0300F800, 0x800).Select(value => (uint)value).FirstOrDefault(value => !used.Contains(value));
        if (id == 0) throw new InvalidDataException("No free animation IDs remain in the custom allocation range.");
        byte[] payload = VerifiedBytes(id);
        var manifest = new AssetProject
        {
            RootId = JsonFiles.Hex(id),
            RootIds = [JsonFiles.Hex(id)],
            SourceHashes = Engine.DatNames.ToDictionary(name => name, name => Engine.Hash(Path.Combine(engine.Source,name)))
        };
        DatPublisher.Publish(engine, manifest, Path.GetFullPath(output), new() { [id] = payload },
            new() { [id] = "client_portal.dat" }, new() { [id] = id }, false, log);
        JsonFiles.Write(Path.Combine(output, "animation-binding.json"), new
        {
            Animation = JsonFiles.Hex(id), Setup = JsonFiles.Hex(Project.SetupId),
            Project.FrameCount, Project.FramesPerSecond, LowFrame = 0, HighFrame = Project.FrameCount - 1
        });
        return id;
    }

    internal byte[] VerifiedBytes(uint id)
    {
        byte[] payload = Engine.Pack(Bake(id));
        var readback = (Animation)ContentPatcher.Parse(id, payload);
        RigAnimationEditing.Validate(readback);
        if (readback.PartFrames.Count != Project.FrameCount || readback.NumParts != Setup.Parts.Count
            || !Engine.Pack(readback).SequenceEqual(payload))
            throw new InvalidDataException("The native animation did not round-trip.");
        return payload;
    }

    private Frame Transform(int part, int frame)
    {
        var basis = source is null ? reference[part] : source.PartFrames[frame].Frames[part];
        if (tracks[part].Count == 0) return basis;
        var edited = Sample(part, frame);
        return new Frame { Origin = basis.Origin + edited.Offset,
            Orientation = edited.Rotation == Quaternion.Identity ? basis.Orientation : Quaternion.Normalize(edited.Rotation * basis.Orientation) };
    }

    private void CheckKey(PartKey key)
    {
        if (key.Part < 0 || key.Part >= Setup.Parts.Count || key.Frame < 0 || key.Frame >= Project.FrameCount
            || !float.IsFinite(key.Offset.LengthSquared()) || key.Offset.LengthSquared() > 10000
            || !float.IsFinite(key.Rotation.LengthSquared()) || Math.Abs(key.Rotation.LengthSquared() - 1) > .001)
            throw new InvalidDataException("The selected part or frame is outside the clip, or its transform is invalid.");
    }

    internal static void CheckRate(double rate)
    {
        if (!double.IsFinite(rate) || rate is < 1 or > 120)
            throw new InvalidDataException("Enter a preview and motion-table rate from 1 to 120 fps.");
    }

    private static Matrix4x4 Matrix(Frame frame) => Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(frame.Orientation))
        * Matrix4x4.CreateTranslation(frame.Origin);

    private static PartKeyframeProject Create(Engine engine, uint setup, uint clip, int frameCount)
    {
        if (setup >> 24 != 2 || clip != 0 && clip >> 24 != 3)
            throw new InvalidDataException("Use a 02 Setup ID and optionally a 03 animation ID.");
        return new() { SetupId = setup, SetupHash = Fingerprint(engine, setup),
            SourceClipId = clip, SourceClipHash = clip == 0 ? null : Fingerprint(engine, clip),
            FrameCount = clip == 0 ? frameCount : ((Animation)engine.Read(clip)).PartFrames.Count };
    }

    private static string Fingerprint(Engine engine, uint id)
    {
        if (!engine.Dats.Portal.TryGetFileBytes(id, out var raw))
            throw new InvalidDataException($"Record {id:X8} is missing from the portal DAT.");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw));
    }
}
