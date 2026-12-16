using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ACAssetTool;

internal sealed partial class ArmorPainterWindow
{
    private sealed record BrushPreset(string Name, double? Hardness);
    private static readonly BrushPreset[] BrushPresets =
    [
        new("Soft round", 0), new("Medium round", ArmorPaintSurface.DefaultHardness), new("Hard round", 1), new("Custom round", null)
    ];
    private readonly Dictionary<string, Button> toolButtons = [];
    private readonly ComboBox brushPreset = new() { MinWidth = 137, DisplayMemberPath = nameof(BrushPreset.Name) };
    private readonly Slider hardness = new() { Minimum = 0, Maximum = 1, Value = ArmorPaintSurface.DefaultHardness, Width = 92, SmallChange = .01 };
    private readonly Ellipse brushProfile = new() { Width = 27, Height = 27, Margin = new(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly ScaleTransform uvScale = new(1, 1);
    private readonly TranslateTransform uvOffset = new();
    private readonly TextBlock uvZoomLabel = new() { Text = "100%", MinWidth = 40, Margin = new(2, 7, 0, 0) };
    private double customHardness = .5;
    private TabControl inspector = null!;

    private FrameworkElement BuildWorkspace(string title, string surfaceLabel, string applyLabel)
    {
        var root = new DockPanel { Margin = new(12) };
        var footer = new DockPanel { Margin = new(0, 6, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var done = Button(applyLabel, Finish, true);
        DockPanel.SetDock(done, Dock.Right);
        footer.Children.Add(done);
        status.Foreground = StudioTheme.Brush("Muted");
        footer.Children.Add(status);

        var header = new StackPanel { Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var commandBar = new WrapPanel { Margin = new(4, 4, 4, 4) };
        commandBar.Children.Add(new TextBlock
        {
            Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new(4, 3, 12, 0)
        });
        commandBar.Children.Add(ToolLabel(surfaceLabel));
        surfaces.MaxWidth = 385;
        commandBar.Children.Add(surfaces);
        AddHistoryControls(commandBar);
        commandBar.Children.Add(Button("Import art…", Import));
        commandBar.Children.Add(Button("Copy", Copy));
        commandBar.Children.Add(Button("Paste", Paste));
        header.Children.Add(commandBar);
        header.Children.Add(WorkspacePanel(BuildBrushBar()));

        var toolRail = new StackPanel { Margin = new(5, 8, 5, 8) };
        AddTool(toolRail, "Brush", "B", "Paint on the selected layer");
        AddTool(toolRail, "Clone", "C", "Alt-click to sample, then paint the sampled pixels");
        AddTool(toolRail, "Eraser", "E", "Erase from the active layer");
        AddTool(toolRail, "Select", "M", "Draw a rectangle on the UV texture");
        SelectTool("Brush");
        var rail = WorkspacePanel(toolRail);
        rail.Width = 94;
        rail.Margin = new(0, 0, 7, 0);
        DockPanel.SetDock(rail, Dock.Left);
        root.Children.Add(rail);

        inspector = new TabControl { Width = 275, Margin = new(7, 0, 0, 0) };
        inspector.Items.Add(new TabItem { Header = "Layers", Content = ScrollInspector(BuildLayersPanel()) });
        inspector.Items.Add(new TabItem { Header = "Palettes", Content = ScrollInspector(palettes.Controls) });
        inspector.SelectedIndex = 0;
        DockPanel.SetDock(inspector, Dock.Right);
        root.Children.Add(inspector);

        var centerPanel = new DockPanel();
        root.Children.Add(centerPanel);
        var displayBar = new WrapPanel { Margin = new(5, 4, 5, 4) };
        var viewBar = WorkspacePanel(displayBar);
        DockPanel.SetDock(viewBar, Dock.Top);
        centerPanel.Children.Add(viewBar);
        var canvas = new Grid { Margin = new(0, 5, 0, 0) };
        var modelColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var splitColumn = new ColumnDefinition { Width = new GridLength(7) };
        var uvColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        canvas.ColumnDefinitions.Add(modelColumn);
        canvas.ColumnDefinitions.Add(splitColumn);
        canvas.ColumnDefinitions.Add(uvColumn);
        var modelPanel = Panel("3D model · right-drag to orbit", view);
        canvas.Children.Add(modelPanel);
        var splitter = new GridSplitter
        {
            Width = 7, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.Transparent, ShowsPreview = true, ToolTip = "Resize the 3D and UV views"
        };
        Grid.SetColumn(splitter, 1);
        canvas.Children.Add(splitter);
        var uvPanel = Panel("UV texture · wheel to zoom, middle-drag to pan", BuildUVViewport());
        Grid.SetColumn(uvPanel, 2);
        canvas.Children.Add(uvPanel);
        centerPanel.Children.Add(canvas);

        var layoutButtons = new List<Button>();
        layoutButtons.Add(Button("Split", () => SetLayout(true, true)));
        layoutButtons.Add(Button("3D", () => SetLayout(true, false)));
        layoutButtons.Add(Button("UV", () => SetLayout(false, true)));
        void SetLayout(bool model, bool uv)
        {
            if (stroke) return;
            modelPanel.Visibility = model ? Visibility.Visible : Visibility.Collapsed;
            uvPanel.Visibility = uv ? Visibility.Visible : Visibility.Collapsed;
            splitter.Visibility = model && uv ? Visibility.Visible : Visibility.Collapsed;
            modelColumn.Width = model ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            uvColumn.Width = uv ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            splitColumn.Width = new GridLength(model && uv ? 7 : 0);
            layoutButtons[0].IsEnabled = !(model && uv);
            layoutButtons[1].IsEnabled = !model || uv;
            layoutButtons[2].IsEnabled = model || !uv;
        }
        SetLayout(true, true);
        foreach (var button in layoutButtons) displayBar.Children.Add(button);
        displayBar.Children.Add(Button("Fit views", () => { FitCamera(); SetUVZoom(1); }));
        displayBar.Children.Add(showUV);
        displayBar.Children.Add(Button("−", () => SetUVZoom(uvScale.ScaleX / 1.25)));
        displayBar.Children.Add(uvZoomLabel);
        displayBar.Children.Add(Button("+", () => SetUVZoom(uvScale.ScaleX * 1.25)));
        showUV.Checked += (_, _) => uvEdges.Visibility = Visibility.Visible;
        showUV.Unchecked += (_, _) => uvEdges.Visibility = Visibility.Collapsed;
        return root;
    }

    private FrameworkElement BuildBrushBar()
    {
        var settings = new DockPanel { Margin = new(6, 4, 6, 4) };
        var brushBar = new WrapPanel();
        DockPanel.SetDock(brushBar, Dock.Top);
        settings.Children.Add(brushBar);
        brushPreset.ItemsSource = BrushPresets;
        brushPreset.SelectedIndex = 1;
        brushPreset.SelectionChanged += (_, _) =>
        {
            if (brushPreset.SelectedItem is BrushPreset preset) hardness.Value = preset.Hardness ?? customHardness;
        };
        hardness.ValueChanged += (_, _) =>
        {
            var matching = BrushPresets.FirstOrDefault(preset =>
                preset.Hardness is double value && Math.Abs(value - hardness.Value) < .001);
            if (matching == null) customHardness = hardness.Value;
            brushPreset.SelectedItem = matching ?? BrushPresets[^1];
            UpdateBrushProfile();
        };
        opacity.ValueChanged += (_, _) => UpdateBrushProfile();
        brushBar.Children.Add(ToolLabel("Brush"));
        brushBar.Children.Add(brushPreset);
        brushBar.Children.Add(brushProfile);
        AppendSlider(brushBar, "Radius", radius, value => value.ToString("0", CultureInfo.InvariantCulture) + " px");
        AppendSlider(brushBar, "Hardness", hardness, value => value.ToString("0%", CultureInfo.InvariantCulture));
        AppendSlider(brushBar, "Opacity", opacity, value => value.ToString("0%", CultureInfo.InvariantCulture));
        brushBar.Children.Add(ToolLabel("Color"));
        brushBar.Children.Add(color);
        brushBar.Children.Add(brushSwatch);
        brushBar.Children.Add(Button("CMYK…", PickBrushColor));
        color.TextChanged += (_, _) => { UpdateSwatch(); UpdateBrushProfile(); };
        UpdateSwatch();
        UpdateBrushProfile();

        decalControls.Children.Add(ToolLabel("Scale"));
        decalControls.Children.Add(decalSize);
        decalControls.Children.Add(ToolLabel("Rotation"));
        decalControls.Children.Add(decalAngle);
        decalControls.Children.Add(Button("Place artwork", Place));
        decalControls.Children.Add(Button("Cancel placement", ClearPlacement));
        settings.Children.Add(decalControls);
        decalSize.ValueChanged += (_, _) => UpdatePlacement();
        decalAngle.ValueChanged += (_, _) => UpdatePlacement();
        return settings;
    }

    private static void AppendSlider(Panel toolbar, string name, Slider slider, Func<double, string> format)
    {
        var value = new TextBlock { Text = format(slider.Value), MinWidth = 37, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, _) => value.Text = format(slider.Value);
        toolbar.Children.Add(ToolLabel(name));
        toolbar.Children.Add(slider);
        toolbar.Children.Add(value);
    }

    private void UpdateBrushProfile()
    {
        if (!ArmorCmykPaletteWindow.TryParseHex(color.Text, out var rgb)) rgb = Colors.White;
        brushProfile.Opacity = opacity.Value;
        brushProfile.Fill = new RadialGradientBrush { GradientStops = new GradientStopCollection
        {
            new(rgb, 0), new(rgb, Math.Min(.999, hardness.Value)), new(Color.FromArgb(0, rgb.R, rgb.G, rgb.B), 1)
        } };
    }

    private FrameworkElement BuildUVViewport()
    {
        var transforms = new TransformGroup();
        transforms.Children.Add(uvScale);
        transforms.Children.Add(uvOffset);
        var image = new Viewbox { Child = atlas, Stretch = Stretch.Uniform, Margin = new(10), RenderTransformOrigin = new(.5, .5), RenderTransform = transforms };
        var clip = new Grid { ClipToBounds = true, Background = StudioTheme.Brush("WindowBg") };
        clip.Children.Add(image);
        Point panStart = default;
        clip.PreviewMouseWheel += (_, e) =>
        {
            if (!stroke) SetUVZoom(uvScale.ScaleX * Math.Pow(1.15, e.Delta / 120d));
            e.Handled = true;
        };
        clip.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || stroke) return;
            panStart = e.GetPosition(clip);
            clip.CaptureMouse();
            e.Handled = true;
        };
        clip.MouseMove += (_, e) =>
        {
            if (!clip.IsMouseCaptured || e.MiddleButton != MouseButtonState.Pressed) return;
            Point now = e.GetPosition(clip);
            uvOffset.X += now.X - panStart.X;
            uvOffset.Y += now.Y - panStart.Y;
            panStart = now;
        };
        clip.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && clip.IsMouseCaptured) clip.ReleaseMouseCapture();
        };
        return clip;
    }

    private void SetUVZoom(double value)
    {
        uvScale.ScaleX = uvScale.ScaleY = Math.Clamp(value, .5, 8);
        if (Math.Abs(uvScale.ScaleX - 1) < .001) uvOffset.X = uvOffset.Y = 0;
        uvZoomLabel.Text = uvScale.ScaleX.ToString("0%", CultureInfo.InvariantCulture);
    }

    private void AddTool(Panel rail, string name, string key, string description)
    {
        var button = Button(name, () => SelectTool(name));
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new(1, 2, 1, 4);
        button.ToolTip = $"{description} · {key}";
        rail.Children.Add(button);
        toolButtons.Add(name, button);
    }

    private void SelectTool(string tool)
    {
        if (stroke) return;
        currentTool = tool;
        foreach (var (name, button) in toolButtons)
        {
            if (name == tool) button.Style = StudioTheme.PrimaryButton;
            else button.ClearValue(StyleProperty);
        }
    }

    private static Border WorkspacePanel(UIElement element) => new()
    {
        Child = element, Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush("Border"), BorderThickness = new(1)
    };

    private static ScrollViewer ScrollInspector(FrameworkElement element) => new()
    {
        Content = element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
}
