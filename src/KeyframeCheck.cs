using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using DatReaderWriter.DBObjs;

namespace ACAssetTool;

internal static class KeyframeCheck
{
    internal static void Run(string datFolder, string output)
    {
        Directory.CreateDirectory(output);
        using var engine = new Engine(datFolder);
        const uint setup = 0x02000001, clip = 0x030007A3, privateId = 0x0300F800;
        const int forearm = 14;
        var original = (Animation)engine.Read(clip);
        var edit = new PartKeyframes(engine, setup, clip);
        var start = new PartKey(forearm, 2, new Vector3(.012f, 0, 0), Quaternion.Identity);
        var end = new PartKey(forearm, 8, new Vector3(.072f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .6f));
        edit.Set(start);
        edit.Set(end);
        var midpoint = edit.Sample(forearm, 5);
        Need(Math.Abs(midpoint.Offset.X - .042f) < 1e-6f, "Position interpolation");
        Need(Math.Abs(Quaternion.Dot(midpoint.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .3f))) > .9999f,
            "Quaternion interpolation");
        string saved = Path.Combine(output, "Warm Hands Forearm.acanim.json");
        edit.Project.FramesPerSecond = 28;
        edit.Save(saved);
        var resumed = PartKeyframes.Open(engine, saved);
        Need(resumed.KeyedFrames(forearm).SequenceEqual(new[] { 2, 8 }) && resumed.Sample(forearm, 5) == midpoint,
            "Key positions and quaternions save and reopen losslessly");
        var bytes = resumed.VerifiedBytes(privateId);
        var result = (Animation)ContentPatcher.Parse(privateId, bytes);
        Need(result.PartFrames.Count == original.PartFrames.Count && result.NumParts == original.NumParts
            && result.Flags == original.Flags, "Native clip header");
        Need(result.PosFrames.Zip(original.PosFrames).All(row => row.First.Origin == row.Second.Origin
            && row.First.Orientation == row.Second.Orientation), "Exact native root motion");
        for (int i = 0; i < original.PartFrames.Count; i++)
        {
            var old = original.PartFrames[i];
            var next = result.PartFrames[i];
            Need(old.Hooks.Count == next.Hooks.Count && old.Hooks.Zip(next.Hooks).All(row => row.First.GetType() == row.Second.GetType()),
                "Native hook type and timing");
            for (int j = 0; j < old.Frames.Count; j++)
            {
                Vector3 origin = old.Frames[j].Origin + resumed.Sample(j, i).Offset;
                Need(next.Frames[j].Origin == origin, "Only keyed parts receive translations");
                if (j != forearm) Need(next.Frames[j].Orientation == old.Frames[j].Orientation,
                    "Untouched part orientations retain native precision");
            }
        }
        var noSource = new PartKeyframes(engine, setup, 0, 20);
        Need(noSource.Bake(privateId).PartFrames.Count == 20, "New clips can start from a setup placement");
        resumed.Remove(forearm, 8);
        Need(resumed.KeyedFrames(forearm).SequenceEqual(new[] { 2 }), "Removing a key updates the track");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        KeyframeWindow.Capture(datFolder, Path.Combine(output, "Keyframe-Editor.png"), start, end);
        app.Shutdown();
        JsonFiles.Write(Path.Combine(output, "keyframe-check.json"), new { Passed = true, Source = datFolder,
            NativeClipFrames = result.PartFrames.Count, Parts = result.NumParts, ProjectFramesPerSecond = resumed.Project.FramesPerSecond,
            Validated = new[] { "position interpolation", "quaternion interpolation", "save and reopen", "native byte round-trip",
                "preserved root deltas and hooks", "untouched parts", "reference-pose creation", "key removal", "window render" } });
        Console.WriteLine($"Keyframe tool verified on {result.NumParts} native parts and {result.PartFrames.Count} Warm Hands frames.");
    }

    private static void Need(bool condition, string check)
    {
        if (!condition) throw new InvalidDataException("Keyframe check failed - " + check);
    }
}
