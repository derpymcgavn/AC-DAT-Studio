using DatReaderWriter.DBObjs;
using DatReaderWriter.Enums;
using DatReaderWriter.Lib.IO;
using DatReaderWriter.Types;
using Animation = DatReaderWriter.DBObjs.Animation;

namespace ACAssetTool;

public static class RigTests
{
    public static IReadOnlyList<string> Run(Engine engine, string folder)
    {
        Directory.CreateDirectory(folder);
        var passed = new List<string>();
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("Rig test failed: " + name);
            passed.Add(name);
        }
        void Reject(Action action, string name)
        {
            bool rejected = false;
            try { action(); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, name);
        }
        T Copy<T>(T obj) where T : DBObj, new()
        {
            var copy = new T(); copy.Unpack(new DatBinReader(Engine.Pack(obj))); copy.Id = obj.Id; return copy;
        }
        foreach (uint id in new[] { 0x02000001u, 0x02000240u, 0x0200185Au, 0x02000003u, 0x02001720u, 0x02000F2Fu })
        {
            var original = engine.Dats.Get<Setup>(id) ?? throw new InvalidDataException($"Missing rig fixture {id:X8}.");
            var setup = Copy(original); var record = new AssetRecord();
            RigAnimationEditing.Export(setup, record);
            // Exercise actual JSON serialization/deserialization, not just in-memory DTOs.
            string path = Path.Combine(folder, $"rig-{id:X8}.json");
            JsonFiles.Write(path, record); record = JsonFiles.Read<AssetRecord>(path);
            RigAnimationEditing.Apply(setup, record);
            Check(Engine.Pack(setup).SequenceEqual(Engine.Pack(original)), $"Rig {id:X8} JSON/binary round trip retains placements, attachments, and parent array");
            var pose = RigAnimationEditing.BuildPose(setup);
            Check(pose.Length == setup.Parts.Count, $"Rig {id:X8} produces one stored-frame preview transform per mesh part");
        }
        var setupEdit = Copy(engine.Dats.Get<Setup>(0x02000240u)!);
        var rigRecord = new AssetRecord(); RigAnimationEditing.Export(setupEdit, rigRecord);
        rigRecord.Rig!.ParentIndices = Enumerable.Repeat(-1, setupEdit.Parts.Count).ToList();
        rigRecord.Rig.ParentIndices[0] = 1; rigRecord.Rig.ParentIndices[1] = 0;
        Reject(() => RigAnimationEditing.Apply(setupEdit, rigRecord), "Hierarchy cycles are rejected");
        rigRecord.Rig.ParentIndices = Enumerable.Repeat(-1, setupEdit.Parts.Count).ToList();
        if (rigRecord.Rig.PlacementFrames.Count > 0)
        {
            rigRecord.Rig.PlacementFrames[0].Parts[0].Rotation = [0, 0, 0, 0];
            Reject(() => RigAnimationEditing.Apply(setupEdit, rigRecord), "Zero-length rig quaternions are rejected");
        }

        foreach (uint id in new[] { 0x03000514u, 0x0300055Bu, 0x03000DD8u })
        {
            var original = engine.Dats.Get<Animation>(id) ?? throw new InvalidDataException($"Missing animation fixture {id:X8}.");
            var clip = Copy(original); var record = new AssetRecord(); RigAnimationEditing.Export(clip, record);
            string path = Path.Combine(folder, $"animation-{id:X8}.json");
            JsonFiles.Write(path, record); record = JsonFiles.Read<AssetRecord>(path);
            RigAnimationEditing.Apply(clip, record);
            Check(Engine.Pack(clip).SequenceEqual(Engine.Pack(original)), $"Animation {id:X8} transform JSON retains binary data and polymorphic hooks");
            record.Animation!.Frames[0].Parts[0].Position[0] += 0.125f;
            RigAnimationEditing.Apply(clip, record);
            var reread = Copy(clip);
            Check(reread.PartFrames[0].Frames[0].Origin.X == original.PartFrames[0].Frames[0].Origin.X + 0.125f, $"Animation {id:X8} edited transform survives serialization");
            Check(reread.PartFrames[0].Hooks.Select(h => h.GetType()).SequenceEqual(original.PartFrames[0].Hooks.Select(h => h.GetType())), $"Animation {id:X8} retains hook types while editing transforms");
            record.Animation.PartCount++;
            Reject(() => RigAnimationEditing.Apply(clip, record), $"Animation {id:X8} incompatible part-count change rejected");
        }

        var originalMotion = engine.Dats.Get<MotionTable>(0x09000202u) ?? throw new InvalidDataException("Missing motion fixture.");
        var motion = Copy(originalMotion); var motionRecord = new AssetRecord(); RigAnimationEditing.Export(motion, motionRecord);
        string motionPath = Path.Combine(folder, "motion-09000202.json");
        JsonFiles.Write(motionPath, motionRecord); motionRecord = JsonFiles.Read<AssetRecord>(motionPath);
        RigAnimationEditing.Apply(motion, motionRecord);
        Check(Engine.Pack(motion).SequenceEqual(Engine.Pack(originalMotion)), "Motion-table cycles, modifiers, transitions, flags, and timing survive JSON/binary round trip");
        var segment = motionRecord.MotionTable!.Cycles.SelectMany(m => m.Data.Animations).First();
        segment.Framerate = -15;
        RigAnimationEditing.Apply(motion, motionRecord);
        Check(Copy(motion).Cycles.Values.SelectMany(m => m.Anims).Any(a => a.Framerate == -15), "Edited reverse-playback framerate survives binary serialization");
        RigAnimationEditing.ValidateCompatibility(motion, id => id >> 24 == 3 ? engine.Dats.Get<Animation>(id) : null);
        passed.Add("Real motion-table animation references and frame ranges resolve against the source DAT");
        DBObj? Resolve(uint id) => (id >> 24) switch { 3 => engine.Dats.Get<Animation>(id), 9 => engine.Dats.Get<MotionTable>(id), _ => null };
        var baselineMotion = Copy(originalMotion);
        var invalidRange = Copy(originalMotion); var rangeRecord = new AssetRecord(); RigAnimationEditing.Export(invalidRange, rangeRecord);
        rangeRecord.MotionTable!.Cycles.SelectMany(c => c.Data.Animations).First().HighFrame = int.MaxValue;
        RigAnimationEditing.Apply(invalidRange, rangeRecord);
        Reject(() => RigAnimationEditing.ValidateCompatibility(invalidRange, Resolve, baselineMotion, Resolve), "New motion ranges beyond their referenced clip are rejected");
        var legacyRig = Copy(engine.Dats.Get<Setup>(0x02000F2Fu)!);
        var baselineRig = Copy(legacyRig);
        RigAnimationEditing.ValidateCompatibility(legacyRig, Resolve, baselineRig, Resolve);
        passed.Add("Unchanged retail default-clip part-count exception remains buildable");
        legacyRig.DefaultAnimation = legacyRig.DefaultAnimation.DataId == 0x03000514u ? 0x0300055Bu : 0x03000514u;
        Reject(() => RigAnimationEditing.ValidateCompatibility(legacyRig, Resolve, baselineRig, Resolve), "New incompatible default animation assignment is rejected despite legacy exception");
        var badClip = Copy(engine.Dats.Get<Animation>(0x03000514u)!);
        Reject(() => RigAnimationEditing.BuildPose(setupEdit, badClip), "Preview rejects incompatible setup/animation part counts");
        JsonFiles.Write(Path.Combine(folder, "rig-test-results.json"), new { Passed = true, Checks = passed, Limits = "Part counts remain fixed. Pose display uses stored part-to-setup frames; no skin retargeting or client hook execution is simulated." });
        return passed;
    }
}
