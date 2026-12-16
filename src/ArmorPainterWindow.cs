using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using DatReaderWriter.DBObjs;
using ShapePath = System.Windows.Shapes.Path;

namespace ACAssetTool;

/// <summary>Paints a frozen fitting pose and the matching native UV layouts.</summary>
internal sealed partial class ArmorPainterWindow : Window
{
    private sealed class Target(ArmorPaintKey key, string label, List<Meshes.Face> faces, ArmorBuilderMaterial material, PixelImage original)
    {
        public ArmorPaintKey Key { get; } = key;
        public List<Meshes.Face> Faces { get; } = faces;
        public GeometryModel3D Model { get; set; } = null!;
        public ArmorBuilderMaterial Material { get; } = material;
        public PixelImage Original { get; } = original;
        public ArmorPaintLayerStack? Pixels { get; set; }
        public WriteableBitmap? Bitmap { get; set; }
        public PixelImage? PreviewPixels { get; set; }
        public PixelImage? DyedBasis { get; set; }
        public long PaletteVersion { get; set; } = -1;
        public override string ToString() => label;
    }

    private readonly Engine engine;
    private readonly ArmorBuilderDocument document;
    private readonly Dictionary<GeometryModel3D, Target> paintable = [];
    private readonly List<Target> armorSurfaces = [];
    private readonly List<(uint Mesh, Model3DGroup Group)> bodies = [];
    private readonly ArmorPaintHistory history = new();
    private readonly ArmorPaintPalettePreview palettes;
    private readonly Action<IReadOnlyList<ArmorPaintEdit>>? applyEdits;
    private long paletteVersion;
    private readonly Viewport3D view = new() { ClipToBounds = true };
    private readonly OrthographicCamera camera = new() { UpDirection = new(0, 0, 1), NearPlaneDistance = .01, FarPlaneDistance = 100 };
    private readonly Model3DGroup scene = new();
    private readonly ComboBox surfaces = new() { MinWidth = 255, Margin = new(4, 2, 8, 2) };
    private string currentTool = "Brush";
    private readonly TextBox color = new() { Text = "#A86C49", Width = 105, ToolTip = "Brush color in RGB hex" };
    private ArmorCmykColor? cmykMix;
    private readonly Border brushSwatch = new() { Width = 17, Height = 17, Margin = new(5, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider radius = new() { Minimum = 1, Maximum = 100, Value = 12, Width = 94, ToolTip = "Brush radius in texture pixels" };
    private readonly Slider opacity = new() { Minimum = .05, Maximum = 1, Value = .75, Width = 94 };
    private readonly CheckBox showUV = new() { Content = "UV edges", IsChecked = true, Margin = new(8, 5, 8, 0) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(6, 8, 6, 2) };
    private readonly Canvas atlas = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Image texture = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly ShapePath uvEdges = new() { Stroke = new SolidColorBrush(Color.FromArgb(151, 119, 226, 252)), IsHitTestVisible = false };
    private readonly System.Windows.Shapes.Rectangle selectionBox = new()
    {
        Stroke = Brushes.White, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly Image decalPreview = new() { IsHitTestVisible = false, Opacity = .72, Visibility = Visibility.Collapsed };
    private readonly StackPanel decalControls = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly Slider decalSize = new() { Minimum = .05, Maximum = 4, Value = 1, Width = 135 };
    private readonly Slider decalAngle = new() { Minimum = -180, Maximum = 180, Value = 0, Width = 135 };
    private Target? active, cloneTarget;
    private Point? cloneSource, lastPointer;
    private Point strokeStart, orbitStart, selectionStart, decalCenter;
    private Vector cloneOffset;
    private byte[]? clonePixels;
    private PixelImage? copied, pendingDecal;
    private Int32Rect selection;
    private bool stroke, orbit, selecting, positioning, applied;
    private double yaw = 18, pitch = 8, viewWidth = 2.2;
    private Point3D center = new(0, 0, 1);

    public IReadOnlyList<ArmorPaintEdit> Edits { get; private set; } = [];
    public int UndoLevels => history.Limit;

    public ArmorPainterWindow(Engine engine, ArmorBuilderDocument document, uint animation, int frame,
        IReadOnlySet<int> lockedParts, int undoLevels = 30, uint donorClothingTable = 0,
        IReadOnlyDictionary<int, ArmorPaletteInput>? paletteInputs = null)
        : this(engine, document, ArmorGeometry.BuildPreviewFrame(engine, document, animation, frame),
            lockedParts, undoLevels, donorClothingTable, paletteInputs)
    { }

    internal ArmorPainterWindow(Engine engine, ArmorBuilderDocument document, ArmorPreviewFrame preview,
        IReadOnlySet<int> lockedParts, int undoLevels = 30, uint donorClothingTable = 0,
        IReadOnlyDictionary<int, ArmorPaletteInput>? paletteInputs = null, string? itemName = null,
        IReadOnlyDictionary<int, PixelImage>? itemTextureBasis = null, IReadOnlySet<int>? paintableMaterials = null,
        Action<IReadOnlyList<ArmorPaintEdit>>? applyEdits = null)
    {
        this.engine = engine;
        this.document = document;
        this.applyEdits = applyEdits;
        history.Limit = undoLevels;
        bool itemMode = itemName != null;
        palettes = new ArmorPaintPalettePreview(engine, document, donorClothingTable, paletteInputs,
            itemMode: itemMode, collapseControls: false);
        string title = itemMode ? "Item Painter" : "Armor Painter";
        Title = itemMode ? $"{title} — {itemName} — AC DAT Studio" : $"{title} — AC DAT Studio";
        Width = 1440; Height = 920; MinWidth = 1040; MinHeight = 650;
        StudioTheme.Apply(this);
        view.Camera = camera;
        view.Children.Add(new ModelVisual3D { Content = scene });
        atlas.Children.Add(texture); atlas.Children.Add(uvEdges); atlas.Children.Add(selectionBox); atlas.Children.Add(decalPreview);
        Content = BuildWorkspace(title, itemMode ? "Item surface" : "Fitted surface", itemMode ? "Save item textures…" : "Apply textures");

        BuildScene(preview, lockedParts, itemTextureBasis, paintableMaterials);
        if (itemMode)
        {
            var bounds = scene.Bounds;
            yaw = bounds.SizeX >= bounds.SizeY ? 10 : 80;
            pitch = bounds.SizeZ < Math.Min(bounds.SizeX, bounds.SizeY) * .4 ? 72 : 5;
        }
        palettes.Changed += (_, _) =>
        {
            try { RefreshPalettePreview(); }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
        };
        surfaces.SelectionChanged += (_, _) =>
        {
            if (surfaces.SelectedItem is Target next)
            {
                try { Select(next); }
                catch (Exception ex) { status.Text = ex.Message; }
            }
        };
        surfaces.SelectedIndex = 0;
        view.MouseRightButtonDown += (_, e) =>
        {
            orbit = true; orbitStart = e.GetPosition(view); view.CaptureMouse(); e.Handled = true;
        };
        view.MouseRightButtonUp += (_, e) => { orbit = false; view.ReleaseMouseCapture(); e.Handled = true; };
        view.MouseWheel += (_, e) => { viewWidth = Math.Clamp(viewWidth * Math.Pow(.9, e.Delta / 120d), .07, 80); UpdateCamera(); };
        HookPointer(view, true);
        HookPointer(atlas, false);
        view.SizeChanged += (_, _) => UpdateCamera();
        Loaded += (_, _) => FitCamera();
        Closed += (_, _) => palettes.Stop();
        PreviewKeyDown += KeyPressed;
        Closing += (_, e) =>
        {
            if (!applied && paintable.Values.Any(t => t.Pixels?.Changed == true) &&
                MessageBox.Show(this, "Discard the unapplied texture draft?", title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
    }

    private void UpdateSwatch() =>
        brushSwatch.Background = ArmorCmykPaletteWindow.TryParseHex(color.Text, out var rgb) ? new SolidColorBrush(rgb) : Brushes.Transparent;

    private void PickBrushColor()
    {
        if (!TryColor(out var rgb)) return;
        if (ArmorCmykPaletteWindow.Pick(this, rgb, cmykMix) is not { } mix) return;
        cmykMix = mix;
        color.Text = ArmorCmykPaletteWindow.FormattedHex(mix.ToRgb());
    }

    internal static IReadOnlySet<int>? PickParts(Window owner, IEnumerable<(int Index,string Name)> parts, string heading, string action)
    {
        var choices = new List<(int Index,CheckBox Check)>();
        var window = new Window { Owner = owner, Title = heading, Width = 420, Height = 535, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        StudioTheme.Apply(window);
        var root = new DockPanel { Margin = new(16) };
        window.Content = root;
        var accept = new Button { Content = action, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Padding = new(13, 8, 13, 8) };
        DockPanel.SetDock(accept, Dock.Bottom); root.Children.Add(accept);
        accept.Click += (_, _) =>
        {
            if (choices.Any(row => row.Check.IsChecked == true)) window.DialogResult = true;
        };
        var list = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        foreach (var item in parts)
        {
            var check = new CheckBox { Content = item.Name, IsChecked = true, Margin = new(3, 4, 3, 5) };
            choices.Add((item.Index,check)); list.Children.Add(check);
        }
        return window.ShowDialog() == true ? choices.Where(row => row.Check.IsChecked == true).Select(row => row.Index).ToHashSet() : null;
    }

    private Button Button(string label, Action action, bool primary = false)
    {
        var button = new Button { Content = label, Margin = new(3, 2, 4, 2), Padding = new(10, 5, 10, 5) };
        if (primary) button.Style = StudioTheme.PrimaryButton;
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
        };
        return button;
    }

    private static TextBlock ToolLabel(string value) => new() { Text = value, Margin = new(8, 6, 5, 4), Foreground = StudioTheme.Brush("Muted") };

    private static FrameworkElement Panel(string label, FrameworkElement child)
    {
        var panel = new DockPanel();
        var header = ToolLabel(label);
        DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header); panel.Children.Add(child);
        return new Border { Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush("Border"), BorderThickness = new(1), Child = panel };
    }

    private void BuildScene(ArmorPreviewFrame frame, IReadOnlySet<int> lockedParts,
        IReadOnlyDictionary<int, PixelImage>? itemTextureBasis, IReadOnlySet<int>? paintableMaterials)
    {
        scene.Children.Add(new AmbientLight(Color.FromRgb(117, 117, 117)));
        scene.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-1, -2, -3)));
        var materials = document.Materials.ToDictionary(m => m.Index);
        var sourceTextures = new Dictionary<int, PixelImage>();
        var targets = new List<Target>();
        foreach (var part in frame.Parts)
        {
            var native = document.Parts[part.Index];
            var m = ArmorGeometry.Matrix(part.PartToActor);
            var transform = new MatrixTransform3D(new Matrix3D(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44));
            var group = new Model3DGroup { Transform = transform };
            if (part.ShowNativeBody)
            {
                var body = new Model3DGroup();
                bodies.Add((native.NativeMeshId, body));
                SetBodyPreview(native.NativeMeshId, body);
                group.Children.Add(body);
            }
            foreach (var slot in part.ArmorFaces.GroupBy(f => f.Material))
            {
                var faces = slot.ToList();
                var material = materials[slot.Key];
                if (!sourceTextures.TryGetValue(slot.Key, out var pixel))
                    sourceTextures.Add(slot.Key, pixel = itemTextureBasis?.GetValueOrDefault(slot.Key) ?? ReadTexture(material));
                var preview = MakeMaterial(ToBitmap(palettes.Render(material, pixel)));
                var model = new GeometryModel3D(Geometry(faces), preview) { BackMaterial = preview };
                group.Children.Add(model);
                var target = new Target(new(part.Index, slot.Key), $"{native.Name} · {material.Name}", faces, material, pixel) { Model = model };
                armorSurfaces.Add(target);
                if (!lockedParts.Contains(part.Index) || paintableMaterials?.Contains(slot.Key) == false) continue;
                paintable.Add(model, target); targets.Add(target);
            }
            scene.Children.Add(group);
        }
        if (targets.Count == 0) throw new InvalidDataException("Choose locked armor parts with assigned triangles.");
        surfaces.ItemsSource = targets;
    }

    private void SetBodyPreview(uint mesh, Model3DGroup group)
    {
        var preview = palettes.PreviewBody(mesh);
        group.Children.Clear();
        foreach (var model in preview.Children.Where(item => item is not Light)) group.Children.Add(model);
    }

    private void RefreshPalettePreview()
    {
        paletteVersion++;
        foreach (var (mesh, group) in bodies) SetBodyPreview(mesh, group);
        foreach (var target in armorSurfaces)
        {
            if (target.Pixels == null && palettes.Enabled && target.Material.PaintLayerPath is { Length: > 0 })
                LoadStack(target);
            if (target.Pixels is { } stack) Flush(target, stack.FullArea);
            else
            {
                var preview = MakeMaterial(ToBitmap(palettes.Render(target.Material, target.Original)));
                target.Model.Material = target.Model.BackMaterial = preview;
            }
        }
    }

    private static MeshGeometry3D Geometry(IReadOnlyList<Meshes.Face> faces)
    {
        var geometry = new MeshGeometry3D();
        foreach (var face in faces)
        {
            int first = geometry.Positions.Count;
            foreach (var v in face.Corners)
            {
                geometry.Positions.Add(new(v.Position.X, v.Position.Y, v.Position.Z));
                geometry.Normals.Add(new(v.Normal.X, v.Normal.Y, v.Normal.Z));
                geometry.TextureCoordinates.Add(new(v.UV.X, v.UV.Y));
            }
            for (int i = 1; i < face.Corners.Count - 1; i++)
            {
                geometry.TriangleIndices.Add(first);
                geometry.TriangleIndices.Add(first + i);
                geometry.TriangleIndices.Add(first + i + 1);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private PixelImage ReadTexture(ArmorBuilderMaterial material)
    {
        if (!material.UseNativeTexture && !string.IsNullOrWhiteSpace(material.TexturePath))
        {
            if (!File.Exists(material.TexturePath)) throw new FileNotFoundException("The fitting texture is missing.", material.TexturePath);
            return PixelImage.LoadPng(material.TexturePath);
        }
        if (material.NativeTextureId != 0 && engine.Read(material.NativeTextureId) is SurfaceTexture link)
        {
            var native = link.Textures.Select(t => engine.Read(t.DataId)).OfType<RenderSurface>()
                .OrderByDescending(s => (long)s.Width * s.Height).FirstOrDefault();
            if (native != null) return PixelImage.FromBitmap(StudioPreview.TextureBitmap(engine, native, material.NativePaletteId));
        }
        var fill = material.NativeSurfaceId != 0 && engine.Read(material.NativeSurfaceId) is Surface surface
            ? Color.FromRgb(surface.ColorValue.Red,surface.ColorValue.Green,surface.ColorValue.Blue) : Colors.SlateGray;
        const int size = 256;
        var blank = new byte[size * size * 4];
        for (int i = 0; i < blank.Length; i += 4){blank[i] = fill.B; blank[i + 1] = fill.G; blank[i + 2] = fill.R; blank[i + 3] = 255;}
        return new(size,size,blank);
    }

    private static BitmapSource ToBitmap(PixelImage image) => BitmapSource.Create(
        image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Bgra, image.Width * 4);

    private static Material MakeMaterial(BitmapSource bitmap) => new DiffuseMaterial(new ImageBrush(bitmap)
    {
        TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1)
    });

    private void Select(Target target)
    {
        if (target.Pixels == null) LoadStack(target);
        var stack = target.Pixels!;
        active = target;
        atlas.Width = texture.Width = stack.Width;
        atlas.Height = texture.Height = stack.Height;
        texture.Source = target.Bitmap;
        uvEdges.Data = Outline(target.Faces, stack.Width, stack.Height);
        uvEdges.StrokeThickness = Math.Max(.5, stack.Width / 440d);
        selection = Int32Rect.Empty; selectionBox.Visibility = Visibility.Collapsed;
        ClearPlacement();
        RefreshLayers();
        status.Text = $"{stack.Width} × {stack.Height}  ·  Alt-click to sample for Clone";
    }

    private void LoadStack(Target target)
    {
        var saved = target.Material.PaintLayerPath is { Length: > 0 } path
            ? ArmorPaintLayerArchive.Load(path, target.Material.PaintLayerSHA256)
            : null;
        var stack = new ArmorPaintLayerStack(saved?.Basis ?? target.Original, target.Faces, saved);
        target.Bitmap = new WriteableBitmap(ToBitmap(stack.Image));
        target.Pixels = stack;
        target.Model.Material = target.Model.BackMaterial = MakeMaterial(target.Bitmap);
        Flush(target, stack.FullArea);
    }

    private static StreamGeometry Outline(IEnumerable<Meshes.Face> faces, int width, int height)
    {
        var outline = new StreamGeometry();
        using (var context = outline.Open())
            foreach (var face in faces)
            {
                var uv = face.Corners.Select(c => new Point(c.UV.X * width, c.UV.Y * height)).ToArray();
                context.BeginFigure(uv[0], false, true);
                context.PolyLineTo(uv.Skip(1).ToArray(), true, false);
            }
        outline.Freeze();
        return outline;
    }

    private void HookPointer(FrameworkElement panel, bool in3D)
    {
        panel.MouseLeftButtonDown += (_, e) => PointerDown(panel, in3D, e);
        panel.MouseMove += (_, e) => HandlePointerEdit(panel, () => PointerMove(panel, in3D, e.GetPosition(panel)));
        panel.MouseLeftButtonUp += (_, _) => EndPointer(panel);
        panel.LostMouseCapture += (_, _) =>
        {
            FinishStroke();
            selecting = positioning = false;
            if (in3D) orbit = false;
        };
    }

    private void HandlePointerEdit(FrameworkElement panel, Action edit)
    {
        try { edit(); }
        catch (Exception ex)
        {
            EndPointer(panel);
            status.Text = ex.GetBaseException().Message;
        }
    }

    private Point? TargetPoint(bool in3D, Point pointer)
    {
        if (!in3D) return pointer;
        RayMeshGeometry3DHitTestResult? best = null;
        VisualTreeHelper.HitTest(view, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && (best == null || hit.DistanceToRayOrigin < best.DistanceToRayOrigin)) best = hit;
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(pointer));
        if (best?.ModelHit is not GeometryModel3D model || !paintable.TryGetValue(model, out var target) || target != active)
            return null;
        var uv = best.MeshHit.TextureCoordinates;
        var point = ArmorPaintSurface.InterpolateUV(uv[best.VertexIndex1], uv[best.VertexIndex2], uv[best.VertexIndex3],
            best.VertexWeight1, best.VertexWeight2, best.VertexWeight3);
        return target.Pixels!.UVToPixel(point);
    }

    private void PointerDown(FrameworkElement panel, bool in3D, MouseButtonEventArgs args)
    {
        if (stroke || active?.Pixels is not { } pixels) return;
        Point position = args.GetPosition(panel);
        if (TargetPoint(in3D, position) is not Point pixel) return;
        args.Handled = true;
        if (pendingDecal != null)
        {
            decalCenter = pixel; positioning = true; panel.CaptureMouse(); UpdatePlacement(); return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            cloneSource = pixel; cloneTarget = active; SelectTool("Clone");
            status.Text = "Clone source set. Brush onto another point of this surface.";
            return;
        }
        if (currentTool == "Select")
        {
            if (in3D){ status.Text = "Draw a selection rectangle on the UV texture."; return; }
            selectionStart = pixel; selecting = true; panel.CaptureMouse(); SelectBox(pixel); return;
        }
        if (currentTool == "Clone" && (cloneSource == null || cloneTarget != active))
        {
            status.Text = "Alt-click this surface to choose a clone source first.";
            return;
        }
        if (!CanPaint(pixels) || (currentTool == "Brush" && !TryColor(out _))) return;
        clonePixels = currentTool == "Clone" ? (byte[])pixels.Image.Bgra.Clone() : null;
        cloneOffset = cloneSource.GetValueOrDefault() - pixel;
        history.Begin(pixels);
        stroke = true; strokeStart = position; lastPointer = position;
        panel.CaptureMouse();
        surfaces.IsEnabled = false;
        HandlePointerEdit(panel, () => Flush(active, Dab(pixel)));
    }

    private void PointerMove(FrameworkElement panel, bool in3D, Point point)
    {
        if (in3D && orbit)
        {
            yaw += (point.X - orbitStart.X) * .55; pitch = Math.Clamp(pitch + (point.Y - orbitStart.Y) * .45, -65, 75);
            orbitStart = point; UpdateCamera(); return;
        }
        if (positioning && TargetPoint(in3D, point) is Point decalPosition){decalCenter = decalPosition; UpdatePlacement(); return;}
        if (selecting){SelectBox(point); return;}
        if (!stroke || active == null || lastPointer is not Point previous) return;
        if ((point - previous).LengthSquared < .02 && (point - strokeStart).LengthSquared > .02) return;
        double step = in3D ? 3 : Math.Max(1, radius.Value / 3);
        int count = Math.Clamp((int)Math.Ceiling((point - previous).Length / step), 1, 60);
        Int32Rect dirty = Int32Rect.Empty;
        // Each 3D sample is projected individually. No texture-space lines
        // bridge a UV seam or pass through an occluding armor part.
        for (int i = 1; i <= count; i++)
            if (TargetPoint(in3D, previous + (point - previous) * (i / (double)count)) is Point sample)
                dirty = Union(dirty,Dab(sample));
        lastPointer = point;
        Flush(active, dirty);
    }

    private void EndPointer(FrameworkElement panel)
    {
        FinishStroke();
        selecting = positioning = false;
        if (panel.IsMouseCaptured) panel.ReleaseMouseCapture();
    }

    private bool TryColor(out Color chosen)
    {
        chosen = Colors.White;
        try
        {
            if (ColorConverter.ConvertFromString(color.Text) is Color value){chosen = value; return true;}
        }
        catch (FormatException) { }
        catch (NotSupportedException) { }
        status.Text = "Enter a brush color such as #A86C49.";
        return false;
    }

    private Int32Rect Dab(Point point)
    {
        var chosen = Colors.White;
        if (currentTool == "Brush" && !TryColor(out chosen)) return Int32Rect.Empty;
        return active!.Pixels!.Stamp(point, radius.Value, opacity.Value, chosen, currentTool == "Eraser", clonePixels, cloneOffset,
            hardness: hardness.Value);
    }

    private static Int32Rect Union(Int32Rect a, Int32Rect b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        int x = Math.Min(a.X,b.X), y = Math.Min(a.Y,b.Y);
        return new(x,y,Math.Max(a.X+a.Width,b.X+b.Width)-x,Math.Max(a.Y+a.Height,b.Y+b.Height)-y);
    }

    private void Flush(Target target, Int32Rect area)
    {
        if (area.IsEmpty) return;
        var pixels = target.Pixels!;
        if (target.PaletteVersion != paletteVersion)
        {
            target.DyedBasis = palettes.Render(target.Material, pixels.Basis);
            target.PaletteVersion = paletteVersion;
        }
        if (!palettes.Enabled || ReferenceEquals(target.DyedBasis, pixels.Basis))
        {
            target.PreviewPixels = null;
            target.Bitmap!.WritePixels(area,pixels.Image.Bgra,pixels.Width*4,area.X,area.Y);
            return;
        }
        var output = target.PreviewPixels ??= new PixelImage(pixels.Width, pixels.Height, new byte[pixels.Image.Bgra.Length]);
        pixels.CompositeOver(target.DyedBasis!, output, area);
        target.Bitmap!.WritePixels(area,output.Bgra,pixels.Width*4,area.X,area.Y);
    }

    private void SelectBox(Point end)
    {
        selection = active!.Pixels!.Bounds(Math.Min(selectionStart.X,end.X),Math.Min(selectionStart.Y,end.Y),
            Math.Max(selectionStart.X,end.X),Math.Max(selectionStart.Y,end.Y));
        Canvas.SetLeft(selectionBox,selection.X); Canvas.SetTop(selectionBox,selection.Y);
        selectionBox.Width = selection.Width; selectionBox.Height = selection.Height;
        selectionBox.Visibility = selection.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Copy()
    {
        if (active == null || selection.IsEmpty) throw new InvalidDataException("Use Select to mark an area on the UV texture.");
        var sample = active.Pixels!.Copy(selection);
        Clipboard.SetImage(ToBitmap(sample));
        copied = sample;
        status.Text = $"Copied {selection.Width} × {selection.Height} texture pixels.";
    }

    private void Paste()
    {
        var bitmap = Clipboard.GetImage();
        var pixels = bitmap != null ? PixelImage.FromBitmap(bitmap) : copied;
        if (pixels == null) throw new InvalidDataException("The clipboard does not contain an image.");
        BeginPlacement(pixels);
    }

    private void Import()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose artwork for this UV texture", Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff" };
        if (dialog.ShowDialog(this) != true) return;
        using var file = File.OpenRead(dialog.FileName);
        var decoder = BitmapDecoder.Create(file,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        BeginPlacement(PixelImage.FromBitmap(decoder.Frames[0]));
    }

    private void BeginPlacement(PixelImage image)
    {
        if (stroke || active?.Pixels is not { } pixels || !CanPaint(pixels)) return;
        pendingDecal = image;
        surfaces.IsEnabled = false;
        decalCenter = selection.IsEmpty ? new(pixels.Width / 2d,pixels.Height / 2d)
            : new(selection.X + selection.Width / 2d,selection.Y + selection.Height / 2d);
        decalSize.Minimum = Math.Min(.05, Math.Min(pixels.Width / (double)image.Width,pixels.Height / (double)image.Height) / 8);
        decalSize.Value = Math.Min(1, .75 * Math.Min(pixels.Width / (double)image.Width,pixels.Height / (double)image.Height));
        decalAngle.Value = 0;
        decalPreview.Source = ToBitmap(image);
        decalControls.Visibility = decalPreview.Visibility = Visibility.Visible;
        UpdatePlacement();
        status.Text = "Drag the artwork on the UV texture or click its center on the 3D surface. Place artwork to commit it.";
    }

    private void UpdatePlacement()
    {
        if (pendingDecal is not { } image) return;
        decalPreview.Width = image.Width * decalSize.Value; decalPreview.Height = image.Height * decalSize.Value;
        Canvas.SetLeft(decalPreview,decalCenter.X-decalPreview.Width/2); Canvas.SetTop(decalPreview,decalCenter.Y-decalPreview.Height/2);
        decalPreview.RenderTransformOrigin = new(.5,.5);
        decalPreview.RenderTransform = new RotateTransform(decalAngle.Value);
    }

    private void Place()
    {
        if (pendingDecal is not { } image || active?.Pixels is not { } pixels) return;
        if (!CanPaint(pixels)) return;
        history.Begin(pixels);
        try { Flush(active,pixels.Paste(image,decalCenter,decalSize.Value,decalAngle.Value,opacity.Value)); }
        finally { history.Commit(); RefreshHistory(); }
        ClearPlacement();
        status.Text = "Artwork placed on the selected UV surface.";
    }

    private void ClearPlacement()
    {
        pendingDecal = null; decalPreview.Source = null;
        surfaces.IsEnabled = true;
        decalControls.Visibility = decalPreview.Visibility = Visibility.Collapsed;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase) return;
        try
        {
            if (e.Key == Key.Escape && pendingDecal != null) ClearPlacement();
            else if (e.Key == Key.Enter && pendingDecal != null) Place();
            else if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                string? tool = e.Key switch { Key.B => "Brush", Key.C => "Clone", Key.E => "Eraser", Key.M => "Select", _ => null };
                if (tool == null || Keyboard.Modifiers != ModifierKeys.None) return;
                SelectTool(tool);
            }
            else if (e.Key == Key.C) Copy();
            else if (e.Key == Key.V) Paste();
            else if (e.Key == Key.Z) Step((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            else if (e.Key == Key.Y) Step(true);
            else return;
            e.Handled = true;
        }
        catch (Exception ex){status.Text = ex.GetBaseException().Message;}
    }

    private void FitCamera()
    {
        var bounds = scene.Bounds;
        if (bounds.IsEmpty) return;
        center = new(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);
        double aspect = Math.Max(.2,view.ActualWidth/Math.Max(1,view.ActualHeight));
        viewWidth = 1.16*Math.Max(Math.Max(bounds.SizeX,bounds.SizeY),bounds.SizeZ*aspect);
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        double x = yaw*Math.PI/180,z = pitch*Math.PI/180;
        var direction = new Vector3D(Math.Sin(x)*Math.Cos(z),Math.Cos(x)*Math.Cos(z),Math.Sin(z));
        camera.Position = center + direction * 10; camera.LookDirection = -direction; camera.Width = viewWidth;
    }

    private void Finish()
    {
        if (stroke) return;
        if (pendingDecal != null){status.Text = "Place or cancel the artwork preview before applying textures.";return;}
        Edits = paintable.Values.Where(t => t.Pixels?.Changed == true)
            .Select(t => new ArmorPaintEdit(t.Key, t.Pixels!.Image, t.Pixels.ToSnapshot())).ToArray();
        if (Edits.Count == 0){status.Text = "Paint or paste some artwork before applying textures.";return;}
        applyEdits?.Invoke(Edits);
        applied = true; DialogResult = true;
    }

    internal static ArmorPaintEdit Verify(Engine engine, ArmorBuilderDocument document, string previewPng, List<string> checks)
    {
        void Check(bool valid, string label)
        {
            if (!valid) throw new InvalidDataException("Armor Painter: " + label);
            checks.Add(label);
        }

        var locked = document.Assignments.Select(a => a.PartIndex).Where(index => index >= 0).ToHashSet();
        var painter = new ArmorPainterWindow(engine, document, document.AnimationId, document.BindFrame, locked);
        try
        {
            const int width = 1440, height = 900;
            var host = painter.CreateVerificationHost(width, height);
            Point? hit = null;
            foreach (var target in painter.paintable.Values.OrderByDescending(target => target.Key.Part == 9))
            {
                painter.surfaces.SelectedItem = target;
                host.UpdateLayout();
                for (double y = 20; y < painter.view.ActualHeight && hit == null; y += 9)
                for (double x = 20; x < painter.view.ActualWidth && hit == null; x += 9)
                    hit = painter.TargetPoint(true, new(x,y));
                if (hit != null) break;
            }
            Check(hit.HasValue && painter.active?.Pixels != null, "A locked native 3D part resolves to its own UV coordinates");
            var surface = painter.active!;
            var pixels = surface.Pixels!;
            var original = (byte[])pixels.Image.Bgra.Clone();
            painter.brushPreset.SelectedIndex = 0;
            Check(painter.hardness.Value == 0, "Soft round preset uses a fully feathered brush");
            painter.brushPreset.SelectedIndex = 2;
            Check(painter.hardness.Value == 1, "Hard round preset uses a crisp brush edge");
            painter.hardness.Value = .74;
            Check(painter.brushPreset.SelectedIndex == 3, "Adjusting hardness keeps a custom brush profile");
            painter.history.Begin(pixels);
            painter.Flush(surface, painter.Dab(hit!.Value));
            painter.history.Commit();
            Check(pixels.Changed, "A projected 3D brush stroke writes to the live UV texture");
            painter.Step(false);
            Check(!pixels.Changed && pixels.Image.Bgra.SequenceEqual(original), "Undo restores the input texture byte for byte");
            painter.Step(true);
            Check(pixels.Changed, "Redo reapplies the stroke to the same part");
            var stroke = (byte[])pixels.Image.Bgra.Clone();
            painter.EditLayers(stack => stack.RenameLayer("Brushwork"));
            painter.EditLayers(stack => stack.AddLayer("Decals"));
            painter.BeginPlacement(new PixelImage(1,1,[84,180,255,255]));
            painter.decalCenter = hit.Value;
            painter.decalSize.Value = Math.Min(4, painter.decalSize.Maximum);
            painter.decalAngle.Value = 22;
            painter.Place();
            var composite = (byte[])pixels.Image.Bgra.Clone();
            Check(!composite.SequenceEqual(stroke), "Decal placement commits a rotated image into a separate layer");
            painter.EditLayers(stack => stack.SetLayerVisible(false));
            Check(pixels.Image.Bgra.SequenceEqual(stroke), "Hiding the decal layer reveals the brushwork beneath it");
            painter.Step(false);
            Check(pixels.Image.Bgra.SequenceEqual(composite), "Undo restores layer visibility and the composite");
            painter.EditLayers(stack => stack.SetLayerOpacity(.4));
            Check(!pixels.Image.Bgra.SequenceEqual(stroke) && !pixels.Image.Bgra.SequenceEqual(composite), "Layer opacity blends the decal over the brushwork");
            var normal = (byte[])pixels.Image.Bgra.Clone();
            painter.layerBlend.SelectedValue = ArmorPaintBlendMode.Screen;
            Check(pixels.ActiveLayer.BlendMode == ArmorPaintBlendMode.Screen && !normal.SequenceEqual(pixels.Image.Bgra),
                "The inspector applies a distinct blend mode to the selected layer");
            painter.Step(false);
            Check(pixels.ActiveLayer.BlendMode == ArmorPaintBlendMode.Normal && normal.SequenceEqual(pixels.Image.Bgra),
                "Undo restores the blend mode and composite pixels");
            painter.Step(true);
            var layered = new ArmorPaintEdit(surface.Key, new PixelImage(pixels.Width, pixels.Height, (byte[])pixels.Image.Bgra.Clone()), pixels.ToSnapshot());
            painter.EditLayers(stack => stack.MoveLayer(-1));
            Check(pixels.Layers[0].Name == "Decals", "Moving a layer changes the saved compositing order");
            painter.Step(false);
            painter.history.Limit = 2;
            Check(painter.history.UndoCount + painter.history.RedoCount == 2, "Changing undo depth trims the existing history");
            painter.history.Limit = 30;
            painter.palettes.SelectPreviewForVerification(2, .8);
            Check(painter.armorSurfaces.Any(target => !painter.palettes.Render(target.Material, target.Original).Bgra.SequenceEqual(target.Original.Bgra)),
                "Native armor palette and shade update indexed preview pixels");
            Check(pixels.Image.Bgra.SequenceEqual(layered.Image.Bgra), "Changing the displayed palette leaves authoring pixels intact");
            painter.RefreshLayers();
            host.UpdateLayout();
            CaptureWorkspace(host, previewPng, width, height);
            painter.inspector.SelectedIndex = 1;
            CaptureWorkspace(host, Path.Combine(Path.GetDirectoryName(previewPng)!, "Painter-Palettes.png"), width, height);
            return layered;
        }
        finally
        {
            painter.applied = true;
            painter.Close();
        }
    }

    internal static ArmorPaintEdit VerifyItem(Engine engine, ArmorBuilderDocument document, ArmorPreviewFrame preview,
        int materialIndex, string itemName, string png, IReadOnlyDictionary<int, PixelImage>? itemTextureBasis = null,
        IReadOnlySet<int>? paintableMaterials = null, uint donorClothingTable = 0)
    {
        var locked = preview.Parts.Select(part => part.Index).ToHashSet();
        var painter = new ArmorPainterWindow(engine, document, preview, locked, donorClothingTable: donorClothingTable,
            itemName: itemName, itemTextureBasis: itemTextureBasis, paintableMaterials: paintableMaterials);
        try
        {
            const int width = 1440, height = 900;
            var host = painter.CreateVerificationHost(width, height);
            var surface = painter.paintable.Values.First(target => target.Key.Material == materialIndex);
            painter.surfaces.SelectedItem = surface;
            var pixels = surface.Pixels!;
            Point? hit = null;
            for (double y = 12; y < painter.view.ActualHeight && hit == null; y += 4)
                for (double x = 12; x < painter.view.ActualWidth && hit == null; x += 4)
                    hit = painter.TargetPoint(true, new(x, y));
            if (hit == null) throw new InvalidDataException("Item Painter could not project the selected texture on the 3D item.");
            painter.EditLayers(stack => stack.AddLayer("Finish"));
            painter.brushPreset.SelectedIndex = 0;
            painter.radius.Value = Math.Max(1, Math.Min(pixels.Height, pixels.Width) / 22);
            painter.history.Begin(pixels);
            painter.Flush(surface, painter.Dab(hit.Value));
            if (!painter.history.Commit()) throw new InvalidDataException("Item Painter did not change the painted texture.");
            var edit = new ArmorPaintEdit(surface.Key,
                new PixelImage(pixels.Width, pixels.Height, (byte[])pixels.Image.Bgra.Clone()), pixels.ToSnapshot());
            if (donorClothingTable != 0) painter.palettes.SelectPreviewForVerification(2, .65);
            painter.RefreshLayers();
            CaptureWorkspace(host, png, width, height);
            return edit;
        }
        finally
        {
            painter.applied = true;
            painter.Close();
        }
    }

    private FrameworkElement CreateVerificationHost(int width, int height)
    {
        var content = (FrameworkElement)Content;
        Content = null;
        var host = new Border { Child = content, Width = width, Height = height, Background = StudioTheme.Brush("WindowBg") };
        StudioTheme.ApplyTo(host);
        host.Measure(new(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        FitCamera();
        return host;
    }

    private static void CaptureWorkspace(FrameworkElement host, string path, int width, int height)
    {
        host.UpdateLayout();
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(host);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = new FileStream(path, FileMode.CreateNew);
        png.Save(stream);
    }

    internal static void VerifyReopened(Engine engine, ArmorBuilderDocument document, int part, int material,
        PixelImage expected, List<string> checks)
    {
        var painter = new ArmorPainterWindow(engine, document, document.AnimationId, document.BindFrame, new HashSet<int> { part });
        try
        {
            var target = painter.paintable.Values.Single(item => item.Key == new ArmorPaintKey(part, material));
            painter.Select(target);
            var stack = target.Pixels!;
            if (stack.Changed || stack.Layers.Count != 2 || !stack.Image.Bgra.SequenceEqual(expected.Bgra))
                throw new InvalidDataException("A reopened painter must show its saved composite without applying its layers twice.");
            checks.Add("Reopening the painter recreates the original editable stack and exact saved composite");
        }
        finally { painter.Close(); }
    }
}
