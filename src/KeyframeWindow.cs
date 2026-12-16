using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.Win32;
using Quaternion = System.Numerics.Quaternion;

namespace ACAssetTool;

public sealed class KeyframeWindow : Window
{
    private readonly Engine engine;
    private readonly TextBox setup = NumberBox("02000001", 105);
    private readonly TextBox clip = NumberBox("", 105);
    private readonly TextBox duration = NumberBox("90", 68);
    private readonly TextBox rate = NumberBox("30", 55);
    private readonly ComboBox parts = new() { MinWidth = 180 };
    private readonly ComboBox keyFrames = new() { MinWidth = 80, ToolTip = "Jump to an existing key on the selected part." };
    private readonly TextBox[] move = [NumberBox(), NumberBox(), NumberBox()];
    private readonly TextBox[] rotate = [NumberBox(), NumberBox(), NumberBox()];
    private readonly Slider timeline = new() { IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true };
    private readonly TextBlock position = new() { MinWidth = 90 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button play = new() { Content = "Play" };
    private readonly Viewport3D view = new() { ClipToBounds = true };
    private readonly ModelVisual3D model = new();
    private readonly ModelVisual3D marker = new() { Content = Pivot() };
    private readonly OrthographicCamera camera = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch playback = new();
    private PartKeyframes? editor;
    private StudioPreview? scene;
    private Point3D center;
    private Point lastMouse;
    private PartKey? dragKey;
    private double yaw = 104, elevation = 8, sceneWidth = 2.3;
    private double playbackRate;
    private int fromFrame;
    private int frame => (int)timeline.Value;
    private int part => Math.Max(0, parts.SelectedIndex);
    private bool orbiting, refreshing, dirty, building;

    public KeyframeWindow(string datFolder, uint? setupId = null, uint? clipId = null)
    {
        engine = new Engine(datFolder);
        Title = "AC DAT Studio · Keyframe editor";
        Width = 1130;
        Height = 740;
        MinWidth = 810;
        MinHeight = 560;
        StudioTheme.Apply(this);
        setup.Text = (setupId ?? 0x02000001).ToString("X8");
        clip.Text = clipId?.ToString("X8") ?? "";
        view.Camera = camera;
        view.Children.Add(model);
        view.Children.Add(marker);
        Content = Layout();
        WireInput();
        timer.Tick += (_, _) =>
        {
            if (editor != null)
                timeline.Value = (fromFrame + (int)(playback.Elapsed.TotalSeconds * playbackRate)) % editor.Project.FrameCount;
        };
        Closing += (_, e) => e.Cancel = building || !AllowDiscard();
        Closed += (_, _) => { timer.Stop(); engine.Dispose(); };
        Run(LoadFields);
    }

    private FrameworkElement Layout()
    {
        var root = new DockPanel { Margin = new Thickness(14) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Labelled("Setup ID", setup));
        top.Children.Add(Labelled("Base animation ID", clip));
        top.Children.Add(Labelled("New clip frames", duration));
        top.Children.Add(Action("Load setup", LoadFields));
        top.Children.Add(Action("Open keys…", OpenKeys));
        top.Children.Add(Action("Save keys…", SaveKeys));
        top.Children.Add(Action("Build DAT copies…", Build, true));
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var lower = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        lower.Children.Add(timeline);
        var playbackBar = new WrapPanel();
        play.Margin = new Thickness(0, 3, 5, 0);
        play.VerticalAlignment = VerticalAlignment.Bottom;
        play.Click += (_, _) => Run(TogglePlay);
        playbackBar.Children.Add(play);
        playbackBar.Children.Add(Action("◀", () => Step(-1)));
        playbackBar.Children.Add(Action("▶", () => Step(1)));
        playbackBar.Children.Add(Labelled("Frame", position));
        playbackBar.Children.Add(Labelled("FPS", rate));
        lower.Children.Add(playbackBar);
        status.Foreground = StudioTheme.Brush("Muted");
        status.Margin = new Thickness(0, 7, 0, 0);
        lower.Children.Add(status);
        DockPanel.SetDock(lower, Dock.Bottom);
        root.Children.Add(lower);

        var pose = new StackPanel { Margin = new Thickness(14), MinWidth = 210 };
        pose.Children.Add(new TextBlock { Text = "Part pose", FontSize = 19, FontWeight = FontWeights.SemiBold });
        pose.Children.Add(Labelled("Part", parts));
        pose.Children.Add(Labelled("Position offset · meters", Axes(move)));
        pose.Children.Add(Labelled("Rotation offset · degrees", Axes(rotate)));
        var poseButtons = new WrapPanel();
        poseButtons.Children.Add(Action("Set key", SetKey, true));
        poseButtons.Children.Add(Action("Remove key", RemoveKey));
        pose.Children.Add(poseButtons);
        pose.Children.Add(Labelled("Keys on this part", keyFrames));
        var posePanel = new Border { Background = StudioTheme.Brush("Panel"), CornerRadius = new CornerRadius(8), Child = pose,
            Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(posePanel, Dock.Right);
        root.Children.Add(posePanel);

        var preview = new DockPanel();
        var help = new TextBlock { Text = "Click a part to select · Shift-drag to move and key · Right-drag to orbit · Scroll to zoom",
            Foreground = StudioTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(9, 6, 9, 6) };
        DockPanel.SetDock(help, Dock.Bottom);
        preview.Children.Add(help);
        preview.Children.Add(view);
        root.Children.Add(new Border { Child = preview, Background = StudioTheme.Brush("Panel"), CornerRadius = new CornerRadius(8) });
        return root;
    }

    private void LoadFields()
    {
        if (!AllowDiscard()) return;
        uint setupId = JsonFiles.Id(setup.Text);
        uint clipId = string.IsNullOrWhiteSpace(clip.Text) ? 0 : JsonFiles.Id(clip.Text);
        LoadEditor(new PartKeyframes(engine, setupId, clipId, clipId == 0 ? int.Parse(duration.Text, CultureInfo.InvariantCulture) : 90));
    }

    private void LoadEditor(PartKeyframes next)
    {
        var project = next.Project;
        var nextScene = project.SourceClipId == 0
            ? StudioPreview.Load(engine, next.Setup) : StudioPreview.Load(engine, engine.Read(project.SourceClipId), project.SetupId);
        Pause();
        editor = next;
        scene = nextScene;
        refreshing = true;
        try
        {
            setup.Text = project.SetupId.ToString("X8");
            clip.Text = project.SourceClipId == 0 ? "" : project.SourceClipId.ToString("X8");
            duration.Text = project.FrameCount.ToString(CultureInfo.InvariantCulture);
            rate.Text = project.FramesPerSecond.ToString(CultureInfo.InvariantCulture);
            parts.ItemsSource = next.Setup.Parts.Select((id, i) => $"{i:D2} · {PartName(next.Setup.Id, i)} · {id.DataId:X8}").ToArray();
            parts.SelectedIndex = 0;
            timeline.Maximum = project.FrameCount - 1;
            timeline.Value = 0;
            model.Content = scene.Model;
            scene.SetPose(next.Pose(0));
            var bounds = scene.Model.Bounds;
            center = bounds.IsEmpty ? new() : new(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
            sceneWidth = bounds.IsEmpty ? 2.3 : Math.Max(.15, Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ)) * 1.22);
            dirty = false;
        }
        finally { refreshing = false; }
        UpdateCamera();
        UpdateKeys();
        Draw();
        status.Text = project.SourceClipId == 0 ? "Reference pose loaded. Set keys on individual parts to start a clip."
            : $"Animation {project.SourceClipId:X8} loaded. The preview stays in place and the baked clip retains root motion.";
    }

    private void SetKey()
    {
        var animation = RequireEditor();
        Pause();
        var delta = ReadAxes(move);
        var euler = ReadAxes(rotate) * (MathF.PI / 180);
        animation.Set(new(part, frame, delta, Quaternion.CreateFromYawPitchRoll(euler.Y, euler.X, euler.Z)));
        MarkKeyChange();
    }

    private void RemoveKey()
    {
        if (!RequireEditor().KeyedFrames(part).Contains(frame)) return;
        Pause();
        editor!.Remove(part, frame);
        MarkKeyChange();
    }

    private void MarkKeyChange()
    {
        dirty = true;
        UpdateKeys();
        Draw();
    }

    private void UpdateKeys()
    {
        if (editor == null || refreshing) return;
        refreshing = true;
        keyFrames.ItemsSource = editor.KeyedFrames(part);
        keyFrames.SelectedItem = frame;
        refreshing = false;
    }

    private void Draw()
    {
        if (editor == null || scene == null || refreshing) return;
        var transforms = editor.Pose(frame);
        scene.SetPose(transforms);
        var selected = transforms[part].Translation;
        marker.Transform = new TranslateTransform3D(selected.X, selected.Y, selected.Z);
        bool keyed = editor.KeyedFrames(part).Contains(frame);
        position.Text = $"{frame} / {editor.Project.FrameCount - 1}" + (keyed ? "  ◆" : "");
        refreshing = true;
        keyFrames.SelectedItem = keyed ? frame : null;
        refreshing = false;
        var value = editor.Sample(part, frame);
        SetAxes(move, value.Offset);
        SetAxes(rotate, Euler(value.Rotation));
    }

    private void WireInput()
    {
        timeline.ValueChanged += (_, _) => Draw();
        parts.SelectionChanged += (_, _) => { UpdateKeys(); Draw(); };
        keyFrames.SelectionChanged += (_, _) =>
        {
            if (refreshing || keyFrames.SelectedItem is not int key) return;
            Pause();
            timeline.Value = key;
        };
        rate.TextChanged += (_, _) => { if (!refreshing && editor != null) dirty = true; };
        view.SizeChanged += (_, _) => UpdateCamera();
        view.MouseWheel += (_, e) => { sceneWidth = Math.Clamp(sceneWidth * Math.Pow(.88, e.Delta / 120d), .05, 180); UpdateCamera(); };
        view.MouseRightButtonDown += (_, e) =>
        {
            lastMouse = e.GetPosition(view);
            orbiting = view.CaptureMouse();
            e.Handled = true;
        };
        view.MouseRightButtonUp += (_, _) => EndDrag();
        view.MouseLeftButtonDown += (_, e) =>
        {
            if (editor == null || scene == null) return;
            Pause();
            lastMouse = e.GetPosition(view);
            int hit = -1;
            VisualTreeHelper.HitTest(view, null, result =>
            {
                if (result is RayMeshGeometry3DHitTestResult mesh) hit = scene.PartFromHit(mesh.ModelHit);
                return hit >= 0 ? HitTestResultBehavior.Stop : HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(lastMouse));
            if (hit >= 0) parts.SelectedIndex = hit;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && view.CaptureMouse())
                dragKey = editor.Sample(part, frame);
        };
        view.MouseLeftButtonUp += (_, _) => EndDrag();
        view.LostMouseCapture += (_, _) => { dragKey = null; orbiting = false; };
        view.MouseMove += (_, e) =>
        {
            var point = e.GetPosition(view);
            var delta = point - lastMouse;
            lastMouse = point;
            if (orbiting)
            {
                yaw -= delta.X * .45;
                elevation = Math.Clamp(elevation + delta.Y * .35, -80, 80);
                UpdateCamera();
            }
            else if (dragKey is { } key && editor != null && delta.LengthSquared > 0 && view.ActualWidth > 0)
            {
                Run(() =>
                {
                    var forward = camera.LookDirection;
                    forward.Normalize();
                    var right = Vector3D.CrossProduct(forward, camera.UpDirection);
                    right.Normalize();
                    var vertical = Vector3D.CrossProduct(right, forward);
                    var movement = (delta.X * right - delta.Y * vertical) * camera.Width / view.ActualWidth;
                    var offset = new Vector3((float)movement.X, (float)movement.Y, (float)movement.Z);
                    var edited = key with { Offset = key.Offset + offset };
                    editor.Set(edited);
                    dragKey = edited;
                    MarkKeyChange();
                });
            }
        };
    }

    private void EndDrag()
    {
        dragKey = null;
        orbiting = false;
        view.ReleaseMouseCapture();
    }

    private void UpdateCamera()
    {
        double azimuth = yaw * Math.PI / 180, tilt = elevation * Math.PI / 180;
        double distance = Math.Max(8, sceneWidth * 2);
        var offset = new Vector3D(Math.Cos(azimuth) * Math.Cos(tilt), Math.Sin(azimuth) * Math.Cos(tilt), Math.Sin(tilt)) * distance;
        camera.Position = center + offset;
        camera.LookDirection = -offset;
        camera.UpDirection = new Vector3D(0, 0, 1);
        camera.Width = sceneWidth * Math.Max(1, view.ActualWidth / Math.Max(1, view.ActualHeight));
    }

    private void Step(int delta)
    {
        Pause();
        timeline.Value = Math.Clamp(frame + delta, 0, RequireEditor().Project.FrameCount - 1);
    }

    private void TogglePlay()
    {
        var animation = RequireEditor();
        if (timer.IsEnabled) { Pause(); return; }
        playbackRate = GetRate();
        animation.Project.FramesPerSecond = playbackRate;
        fromFrame = frame;
        playback.Restart();
        timer.Start();
        play.Content = "Pause";
    }

    private void Pause()
    {
        timer.Stop();
        playback.Stop();
        play.Content = "Play";
    }

    private void OpenKeys()
    {
        if (!AllowDiscard()) return;
        var dialog = new OpenFileDialog { Filter = "Keyframe projects (*.acanim.json)|*.acanim.json" };
        if (dialog.ShowDialog(this) == true) LoadEditor(PartKeyframes.Open(engine, dialog.FileName));
    }

    private void SaveKeys()
    {
        var animation = RequireEditor();
        animation.Project.FramesPerSecond = GetRate();
        var dialog = new SaveFileDialog { Filter = "Keyframe projects (*.acanim.json)|*.acanim.json", FileName = "Animation.acanim.json" };
        if (dialog.ShowDialog(this) != true) return;
        animation.Save(dialog.FileName);
        dirty = false;
        status.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
    }

    private void Build()
    {
        var animation = RequireEditor();
        animation.Project.FramesPerSecond = GetRate();
        var dialog = new OpenFolderDialog { Title = "Choose a parent folder for the new animation DAT copies" };
        if (dialog.ShowDialog(this) != true) return;
        Pause();
        string output = Path.Combine(dialog.FolderName, "AC-Animation-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        building = true;
        IsEnabled = false;
        _ = BuildAsync();
        async Task BuildAsync()
        {
            try
            {
                uint id = await Task.Run(() => { using var source = new Engine(engine.Source);
                    return animation.WriteDatCopies(source, output, message => Dispatcher.Invoke(() => status.Text = message)); });
                status.Text = $"Built animation {id:X8}. Use it in a motion table at {animation.Project.FramesPerSecond:g} fps. {output}";
            }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
            finally { building = false; IsEnabled = true; }
        }
    }

    private bool AllowDiscard() => !dirty || MessageBox.Show(this, "Discard the unsaved keyframe changes?",
        "Keyframe editor", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private PartKeyframes RequireEditor() => editor ?? throw new InvalidOperationException("Load a setup first.");
    private double GetRate()
    {
        double value = double.Parse(rate.Text, CultureInfo.InvariantCulture);
        PartKeyframes.CheckRate(value);
        return value;
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
    }

    private Button Action(string text, Action run, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 3, 5, 0), VerticalAlignment = VerticalAlignment.Bottom };
        if (primary) button.Style = StudioTheme.PrimaryButton;
        button.Click += (_, _) => Run(run);
        return button;
    }

    private static FrameworkElement Labelled(string caption, FrameworkElement element)
    {
        var group = new StackPanel { Margin = new Thickness(0, 5, 9, 4) };
        group.Children.Add(new TextBlock { Text = caption, Foreground = StudioTheme.Brush("Muted") });
        group.Children.Add(element);
        return group;
    }

    private static FrameworkElement Axes(TextBox[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < controls.Length; i++) row.Children.Add(Labelled("XYZ"[i].ToString(), controls[i]));
        return row;
    }

    private static TextBox NumberBox(string value = "0", double width = 74)
        => new() { Text = value, Width = width, VerticalContentAlignment = VerticalAlignment.Center };

    private static string PartName(uint setupId, int part)
    {
        if (setupId is not (0x02000001 or 0x0200004E)) return "Part";
        return part switch
        {
            0 => "Waist", 1 => "Upper leg A", 2 => "Lower leg A", 5 => "Upper leg B", 6 => "Lower leg B",
            9 => "Chest", 10 => "Left upper arm", 11 => "Left forearm", 12 => "Left hand",
            13 => "Right upper arm", 14 => "Right forearm", 15 => "Right hand", 16 => "Head", _ => "Part"
        };
    }

    internal static void Capture(string datFolder, string output, PartKey left, PartKey right)
    {
        var window = new KeyframeWindow(datFolder, 0x02000001, 0x030007A3);
        try
        {
            window.RequireEditor().Set(left);
            window.RequireEditor().Set(right);
            window.parts.SelectedIndex = right.Part;
            window.timeline.Value = right.Frame;
            window.status.Text = "Warm Hands · right forearm selected at a keyed frame.";
            var layout = (FrameworkElement)window.Content;
            window.Content = null;
            var surface = new Border { Background = StudioTheme.Brush("WindowBg"), Child = layout, Width = 1130, Height = 680 };
            StudioTheme.ApplyTo(surface);
            surface.Measure(new Size(1130, 680));
            surface.Arrange(new Rect(0, 0, 1130, 680));
            surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(1130, 680, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(output);
            encoder.Save(stream);
        }
        finally { window.Close(); }
    }

    private static Vector3 ReadAxes(TextBox[] boxes) => new(
        float.Parse(boxes[0].Text, CultureInfo.InvariantCulture), float.Parse(boxes[1].Text, CultureInfo.InvariantCulture),
        float.Parse(boxes[2].Text, CultureInfo.InvariantCulture));

    private static void SetAxes(TextBox[] boxes, Vector3 values)
    {
        boxes[0].Text = Display(values.X);
        boxes[1].Text = Display(values.Y);
        boxes[2].Text = Display(values.Z);
        static string Display(float value) => MathF.Abs(value) < .00005f ? "0" : value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private static Vector3 Euler(Quaternion rotation)
    {
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        var x = MathF.Asin(Math.Clamp(-m.M32, -1, 1));
        if (MathF.Abs(MathF.Cos(x)) < .0001f)
            return new Vector3(x, MathF.Atan2(-m.M13, m.M11), 0) * (180 / MathF.PI);
        return new Vector3(x, MathF.Atan2(m.M31, m.M33), MathF.Atan2(m.M12, m.M22)) * (180 / MathF.PI);
    }

    private static GeometryModel3D Pivot()
    {
        const double r = .015;
        var geo = new MeshGeometry3D
        {
            Positions = new Point3DCollection([new(r, 0, 0), new(0, r, 0), new(-r, 0, 0), new(0, -r, 0), new(0, 0, r), new(0, 0, -r)]),
            TriangleIndices = new Int32Collection([4, 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 5, 1, 0, 5, 2, 1, 5, 3, 2, 5, 0, 3])
        };
        var mat = new EmissiveMaterial(StudioTheme.Brush("Accent"));
        return new GeometryModel3D(geo, mat) { BackMaterial = mat };
    }
}
