using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ACAssetTool;

/// <summary>Selectable, read-only-source content installer with a reviewed build step.</summary>
public sealed class ContentPatcherWindow : Window
{
    public static string DefaultCatalogPath => Path.Combine(AppContext.BaseDirectory, "content", "catalog.json");
    private readonly TextBox source = new() { IsReadOnly = true };
    private readonly TextBox catalogPath = new() { IsReadOnly = true };
    private readonly TextBox destination = new();
    private readonly TextBox search = new() { ToolTip = "Search item names, descriptions and tags" };
    private readonly ComboBox category = new() { MinWidth = 160 };
    private readonly WrapPanel cards = new();
    private readonly TextBlock count = Muted("");
    private readonly TextBlock selectedCount = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock status = Muted("Choose content to begin.");
    private readonly TextBlock planSummary = Muted("Review checks the selected packages, linked assets and available IDs.");
    private readonly TextBox planDetails = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, MinHeight = 90, MaxHeight = 180 };
    private readonly TextBox logs = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 120, FontSize = 11 };
    private readonly Expander planExpander = new() { Header = "Changes and assigned IDs", IsExpanded = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Image detailImage = new() { Height = 260, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 14) };
    private readonly TextBlock detailName = new() { Text = "Explore the library", FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detailCategory = Muted("Select a card to see its details.");
    private readonly TextBlock detailDescription = Muted("");
    private readonly WrapPanel detailTags = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock detailRuntimeText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18 };
    private readonly Border detailRuntime = new() { Visibility = Visibility.Collapsed, Background = StudioTheme.Brush("PanelRaised"), BorderBrush = StudioTheme.Brush("Accent"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(10), Margin = new Thickness(0, 12, 0, 0) };
    private readonly CheckBox detailInclude = new() { Content = "Include this item", Margin = new Thickness(0, 16, 0, 8), Visibility = Visibility.Collapsed, FontWeight = FontWeights.SemiBold };
    private readonly ProgressBar progress = new() { Height = 3, IsIndeterminate = true, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button reviewButton;
    private readonly Button buildButton;
    private readonly List<Button> controls = [];
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);
    private readonly ColumnDefinition detailsColumn = new() { Width = new GridLength(330) };
    private ContentCatalog? contentCatalog;
    private ContentCatalogItem? detailItem;
    private ContentPatchPlan? reviewedPlan;
    private string? reviewedInputs;
    private bool busy;
    private bool updating;
    private bool rendering;
    private double cardWidth = 245;

    public ContentPatcherWindow(string? datFolder = null, string? libraryPath = null)
    {
        Title = "AC DAT Studio · Content Patcher"; Width = 1300; Height = 930; MinWidth = 940; MinHeight = 730;
        StudioTheme.Apply(this);
        source.Text = datFolder ?? Engine.DefaultDats;
        catalogPath.Text = libraryPath ?? DefaultCatalogPath;
        destination.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AC-Patched-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        reviewButton = ActionButton("1  Review selected", ReviewAsync);
        buildButton = ActionButton("2  Build DAT copies", BuildAsync, true);
        Content = CreateLayout();
        search.TextChanged += (_, _) => RefreshCards();
        category.SelectionChanged += (_, _) => { if (!updating) RefreshCards(); };
        destination.TextChanged += (_, _) => InvalidateReview();
        detailInclude.Click += (_, _) => { if (detailItem != null && !updating) SetSelected(detailItem, detailInclude.IsChecked == true); };
        SizeChanged += (_, _) => ApplyWidth(ActualWidth);
        Closing += (_, e) => { if (busy) { e.Cancel = true; status.Text = "Please let the current check or build finish before closing."; } };
        Loaded += (_, _) => { if (!rendering) LoadLibrary(); };
        InputBindings.Add(new KeyBinding(new RelayCommand(() => search.Focus()), new KeyGesture(Key.F, ModifierKeys.Control)));
        UpdateActions();
    }

    private FrameworkElement CreateLayout()
    {
        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 16) };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        var title = new DockPanel();
        var badge = new TextBlock { Text = "SOURCE DATs STAY READ-ONLY", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = StudioTheme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(badge, Dock.Right); title.Children.Add(badge);
        title.Children.Add(new TextBlock { Text = "Content Patcher", FontSize = 29, FontWeight = FontWeights.SemiBold }); top.Children.Add(title);
        top.Children.Add(Muted("Pick the looks and items you want. Review the changes, then build a separate DAT folder."));
        var paths = new StackPanel { Margin = new Thickness(0, 15, 0, 10) };
        paths.Children.Add(PathRow("Your DAT folder", source, ActionButton("Browse", PickSource)));
        paths.Children.Add(PathRow("Content library", catalogPath, ActionButton("Browse", PickLibrary)));
        paths.Children.Add(PathRow("New output folder", destination, ActionButton("Choose parent", PickDestination)));
        top.Children.Add(paths);
        top.Children.Add(new Border { Child = Muted("For a shard, build once and share the same DAT pack and matching ACE item data with every player."), Background = StudioTheme.Brush("PanelRaised"), CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 5, 12, 9), Margin = new Thickness(0, 0, 0, 14) });
        top.Children.Add(progress);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var actionRow = new DockPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right }; DockPanel.SetDock(actions, Dock.Right); actionRow.Children.Add(actions); actions.Children.Add(reviewButton); actions.Children.Add(buildButton);
        var summary = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 15, 0) }; summary.Children.Add(selectedCount); summary.Children.Add(status); actionRow.Children.Add(summary); footer.Children.Add(actionRow);
        var planBody = new StackPanel { Margin = new Thickness(0, 7, 0, 0) }; planBody.Children.Add(planSummary); planBody.Children.Add(planDetails);
        planExpander.Content = planBody; footer.Children.Add(planExpander);
        footer.Children.Add(new Expander { Header = "Activity", Content = logs, Margin = new Thickness(0, 4, 0, 0) });

        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); body.ColumnDefinitions.Add(detailsColumn); root.Children.Add(body);
        var library = new DockPanel(); body.Children.Add(library);
        var filters = new StackPanel { Margin = new Thickness(0, 0, 0, 10) }; DockPanel.SetDock(filters, Dock.Top); library.Children.Add(filters);
        var filterRow = new Grid(); filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var searchLabel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) }; searchLabel.Children.Add(new TextBlock { Text = "Search", FontSize = 11, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 5) }); searchLabel.Children.Add(search); filterRow.Children.Add(searchLabel);
        var categoryLabel = new StackPanel(); categoryLabel.Children.Add(new TextBlock { Text = "Category", FontSize = 11, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 5) }); categoryLabel.Children.Add(category); Grid.SetColumn(categoryLabel, 1); filterRow.Children.Add(categoryLabel); filters.Children.Add(filterRow);
        count.Margin = new Thickness(1, 7, 0, 0); filters.Children.Add(count);
        var selectionTools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) }; selectionTools.Children.Add(ActionButton("Select visible", () => { foreach (var item in VisibleItems()) selected.Add(item.Id); SelectionChanged(); return Task.CompletedTask; })); selectionTools.Children.Add(ActionButton("Clear selection", () => { selected.Clear(); SelectionChanged(); return Task.CompletedTask; })); DockPanel.SetDock(selectionTools, Dock.Bottom); library.Children.Add(selectionTools);
        library.Children.Add(new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var detail = new StackPanel { Margin = new Thickness(2) }; detail.Children.Add(new TextBlock { Text = "ITEM PREVIEW", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 12) }); detail.Children.Add(detailImage); detail.Children.Add(detailName); detailCategory.Margin = new Thickness(0, 6, 0, 10); detail.Children.Add(detailCategory); detailDescription.LineHeight = 20; detail.Children.Add(detailDescription); detail.Children.Add(detailTags); detailRuntime.Child = detailRuntimeText; detail.Children.Add(detailRuntime); detail.Children.Add(detailInclude); detail.Children.Add(Muted("Previews show the actual item or a DAT render. Final appearance should be checked in the game."));
        var detailBorder = new Border { Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(18), Child = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }; Grid.SetColumn(detailBorder, 2); body.Children.Add(detailBorder);
        return root;
    }

    private Task PickSource()
    {
        var picker = new OpenFolderDialog { Title = "Choose the source DAT folder (read-only)" };
        if (picker.ShowDialog(this) == true) { source.Text = picker.FolderName; InvalidateReview(); }
        return Task.CompletedTask;
    }
    private Task PickLibrary()
    {
        var picker = new OpenFileDialog { Title = "Open a content library", Filter = "Content catalog (catalog.json)|catalog.json|JSON catalog (*.json)|*.json" };
        if (picker.ShowDialog(this) == true) { catalogPath.Text = picker.FileName; LoadLibrary(); }
        return Task.CompletedTask;
    }
    private Task PickDestination()
    {
        var picker = new OpenFolderDialog { Title = "Choose a parent folder for a NEW patched DAT folder" };
        if (picker.ShowDialog(this) == true) destination.Text = Path.Combine(picker.FolderName, "AC-Patched-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        return Task.CompletedTask;
    }
    private void LoadLibrary()
    {
        try
        {
            var loaded = ContentPatcher.LoadCatalog(catalogPath.Text);
            contentCatalog = loaded; selected.Clear(); InvalidateReview(); updating = true;
            category.ItemsSource = new[] { "All content" }.Concat(loaded.Items.Select(i => i.Category).Distinct().OrderBy(c => c, StringComparer.OrdinalIgnoreCase)).ToArray(); category.SelectedIndex = 0; updating = false;
            RefreshCards(); if (loaded.Items.Count > 0) ShowDetails(loaded.Items[0]);
            status.Text = $"{loaded.Title} · {loaded.Items.Count} items available";
        }
        catch (Exception ex)
        {
            contentCatalog = null; selected.Clear(); cards.Children.Clear(); InvalidateReview();
            status.Text = "Choose a content catalog to begin."; count.Text = ex.GetBaseException().Message; Log(ex.GetBaseException().Message);
        }
    }
    private IEnumerable<ContentCatalogItem> VisibleItems()
    {
        var query = search.Text.Trim(); var chosenCategory = category.SelectedItem as string;
        return (contentCatalog?.Items ?? []).Where(item => (string.IsNullOrEmpty(chosenCategory) || chosenCategory == "All content" || item.Category == chosenCategory) && (query.Length == 0 || (item.Name + " " + item.Description + " " + string.Join(" ", item.Tags)).Contains(query, StringComparison.OrdinalIgnoreCase)));
    }
    private void RefreshCards()
    {
        if (updating) return;
        cards.Children.Clear(); var visible = VisibleItems().ToArray();
        foreach (var item in visible) cards.Children.Add(CreateCard(item));
        if (contentCatalog != null && visible.Length == 0) cards.Children.Add(Muted("No matching items. Try another search or category."));
        count.Text = $"{visible.Length} of {contentCatalog?.Items.Count ?? 0} items shown · selection stays when filtering";
        UpdateActions();
    }
    private FrameworkElement CreateCard(ContentCatalogItem item)
    {
        bool included = selected.Contains(item.Id);
        var body = new StackPanel();
        var image = new Image { Source = LoadImage(item.PreviewImage), Stretch = Stretch.Uniform, Height = 145, Margin = new Thickness(0, 0, 0, 8) };
        FrameworkElement thumbnail = image.Source == null ? new TextBlock { Text = "Preview unavailable", Height = 145, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 60, 4, 0), Foreground = StudioTheme.Brush("Muted"), FontSize = 11 } : image;
        body.Children.Add(new Border { Child = thumbnail, CornerRadius = new CornerRadius(5), Background = StudioTheme.Brush("WindowBg") });
        var checkbox = new CheckBox { Content = new TextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, MaxWidth = cardWidth - 63 }, IsChecked = included, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 5) };
        checkbox.Click += (_, _) => { SetSelected(item, checkbox.IsChecked == true); ShowDetails(item); };
        body.Children.Add(checkbox); body.Children.Add(new TextBlock { Text = item.Category, FontSize = 11, Foreground = StudioTheme.Brush("Muted") });
        if (item.RuntimeRequirements.Count > 0) body.Children.Add(new TextBlock { Text = "Requires server feature", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = StudioTheme.Brush("Accent"), Margin = new Thickness(0, 6, 0, 0), ToolTip = string.Join(Environment.NewLine, item.RuntimeRequirements) });
        var preview = new Button { Content = "View details", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 9, 0, 0), MinHeight = 26 };
        preview.Click += (_, _) => ShowDetails(item); body.Children.Add(preview);
        return new Border { Width = cardWidth, MinHeight = 245, Child = body, Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush(included ? "Accent" : "Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(12), Margin = new Thickness(0, 0, 10, 10) };
    }
    private BitmapSource? LoadImage(string relative)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(relative)) return null;
            var path = Engine.SafePath(Path.GetDirectoryName(Path.GetFullPath(catalogPath.Text))!, relative);
            var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 640; bitmap.UriSource = new Uri(path); bitmap.EndInit(); bitmap.Freeze(); return bitmap;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or FileFormatException or FormatException or System.Runtime.InteropServices.COMException) { return null; }
    }
    private void ShowDetails(ContentCatalogItem item)
    {
        detailItem = item; detailName.Text = item.Name; detailCategory.Text = item.Category; detailDescription.Text = item.Description; detailImage.Source = LoadImage(item.PreviewImage); detailTags.Children.Clear();
        foreach (var tag in item.Tags) detailTags.Children.Add(new Border { Background = StudioTheme.Brush("PanelRaised"), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 5, 5), Child = new TextBlock { Text = tag, FontSize = 10 } });
        detailRuntime.Visibility = item.RuntimeRequirements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        detailRuntimeText.Text = item.RuntimeRequirements.Count > 0 ? "Server support required\n" + string.Join("\n", item.RuntimeRequirements.Select(FriendlyRequirement)) + "\n\nThe exported support files are for the shard operator. Patching DATs alone does not install these server features. The retail client stays unmodified." : "";
        updating = true; detailInclude.IsChecked = selected.Contains(item.Id); detailInclude.Visibility = Visibility.Visible; updating = false;
    }
    private void SetSelected(ContentCatalogItem item, bool included)
    {
        if (included) selected.Add(item.Id); else selected.Remove(item.Id);
        SelectionChanged();
    }
    private void SelectionChanged()
    {
        InvalidateReview(); RefreshCards(); if (detailItem != null) ShowDetails(detailItem);
    }
    private string Inputs() => source.Text + "\n" + catalogPath.Text + "\n" + destination.Text + "\n" + string.Join("\n", selected.OrderBy(i => i, StringComparer.Ordinal));
    private void InvalidateReview()
    {
        reviewedPlan = null; reviewedInputs = null;
        planSummary.Text = "Review checks the selected packages, linked assets and available IDs."; planDetails.Clear(); UpdateActions();
    }
    private void UpdateActions()
    {
        selectedCount.Text = $"{selected.Count} item{(selected.Count == 1 ? "" : "s")} selected";
        reviewButton.IsEnabled = !busy && contentCatalog != null && selected.Count > 0;
        buildButton.IsEnabled = !busy && reviewedPlan != null && reviewedInputs == Inputs() && IsNewOutputFolder();
    }
    private bool IsNewOutputFolder()
    {
        try { return !string.IsNullOrWhiteSpace(destination.Text) && !Directory.Exists(Path.GetFullPath(destination.Text)) && !File.Exists(Path.GetFullPath(destination.Text)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }
    private async Task ReviewAsync()
    {
        if (selected.Count == 0) return;
        if (!IsNewOutputFolder()) throw new IOException("Choose a new output folder before reviewing. Existing folders are never overwritten.");
        var dats = source.Text; var library = catalogPath.Text; var ids = selected.OrderBy(i => i, StringComparer.Ordinal).ToArray(); var stamp = Inputs();
        await BusyAsync(async () =>
        {
            status.Text = "Checking packages and scanning your DAT IDs…";
            var plan = await Task.Run(() => ContentPatcher.Plan(dats, library, ids, Log));
            if (Inputs() != stamp) throw new InvalidOperationException("The selection changed while reviewing. Review it again.");
            reviewedPlan = plan; reviewedInputs = stamp; planSummary.Text = plan.Summary;
            planDetails.Text = string.Join(Environment.NewLine, plan.Warnings.Concat(plan.Entries.Select(e => $"{e.PackageId}  {e.Action,-8}  {e.SourceId} → {e.TargetId}  [{e.Database}]")));
            planExpander.IsExpanded = true;
            status.Text = "Review passed. Ready to build separate DAT copies.";
        });
    }
    private async Task BuildAsync()
    {
        if (reviewedPlan == null || reviewedInputs != Inputs()) throw new InvalidOperationException("Review the current selection before building.");
        var plan = reviewedPlan; var output = Path.GetFullPath(destination.Text);
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new output folder. Existing folders are never overwritten.");
        await BusyAsync(async () =>
        {
            status.Text = "Building DAT copies and checking the written records…";
            var result = await Task.Run(() => ContentPatcher.Build(plan, output, Log));
            if (!result.Passed) throw new IOException("The build did not pass verification. Do not use its DAT files.");
            reviewedPlan = null; reviewedInputs = null;
            status.Text = $"Complete · {result.AddedRecords} added, {result.ReplacedRecords} replaced · source DATs preserved";
            planSummary.Text = "Verified output: " + result.OutputFolder; Log("Build report: " + result.ReportPath);
            MessageBox.Show(this, $"Your patched DAT copies are ready:\n\n{result.OutputFolder}\n\nThe original DATs are unchanged. Use the exported matching ACE data for new items, and share this same pack with players on that shard.", "Patch complete", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }
    private async Task BusyAsync(Func<Task> action)
    {
        busy = true; progress.Visibility = Visibility.Visible; foreach (var control in controls) control.IsEnabled = false; search.IsEnabled = category.IsEnabled = destination.IsEnabled = cards.IsEnabled = detailInclude.IsEnabled = false; UpdateActions();
        try { await action(); }
        finally { busy = false; progress.Visibility = Visibility.Collapsed; foreach (var control in controls) control.IsEnabled = true; search.IsEnabled = category.IsEnabled = destination.IsEnabled = cards.IsEnabled = detailInclude.IsEnabled = true; UpdateActions(); }
    }
    private void Log(string message) => Dispatcher.InvokeAsync(() => { logs.AppendText(message + Environment.NewLine); logs.ScrollToEnd(); });
    private Button ActionButton(string label, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = label, Margin = new Thickness(5, 0, 0, 0) }; if (primary) button.Style = StudioTheme.PrimaryButton;
        controls.Add(button); button.Click += async (_, _) => { try { await action(); } catch (Exception ex) { reviewedPlan = null; reviewedInputs = null; status.Text = ex.GetBaseException().Message; Log(ex.GetBaseException().Message); UpdateActions(); MessageBox.Show(this, ex.GetBaseException().Message, "Content Patcher", MessageBoxButton.OK, MessageBoxImage.Error); } }; return button;
    }
    private static FrameworkElement PathRow(string label, FrameworkElement field, Button browse)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(125) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }); Grid.SetColumn(field, 1); row.Children.Add(field); Grid.SetColumn(browse, 2); row.Children.Add(browse); return row;
    }
    private static TextBlock Muted(string text) => new() { Text = text, Foreground = StudioTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
    private static string FriendlyRequirement(string id) => id switch
    {
        "derpace.head-attachment" => "DerpACE head attachment and palette support",
        "derpace.combat-appearance" => "DerpACE combat appearance support",
        "derpace.crystal-ascension" => "DerpACE crystal weapon animation support",
        _ => id.StartsWith("derpace.", StringComparison.Ordinal) ? "DerpACE " + id[8..].Replace('-', ' ') + " support" : id
    };
    private void ApplyWidth(double width)
    {
        double next = width < 1120 ? 240 : 245; detailsColumn.Width = new GridLength(width < 1120 ? 285 : 330);
        if (next != cardWidth) { cardWidth = next; RefreshCards(); }
    }
    private sealed class RelayCommand(Action run) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }

    /// <summary>CPU-only rendering; never shows or activates a desktop window.</summary>
    public static void CaptureForVerification(string dats, string library, string outputPng, int width = 1300, int height = 930)
    {
        var window = new ContentPatcherWindow(dats, library) { rendering = true };
        window.LoadLibrary();
        if (window.contentCatalog?.Items.FirstOrDefault() is { } first) { window.selected.Add(first.Id); window.SelectionChanged(); window.ShowDetails(first); }
        window.destination.Text = @"C:\AC-Content\My-shard-pack";
        window.ApplyWidth(width);
        var content = (FrameworkElement)window.Content; window.Content = null;
        var surface = new Border { Child = content, Width = width, Height = height, Background = StudioTheme.Brush("WindowBg") }; StudioTheme.ApplyTo(surface); surface.Measure(new Size(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPng))!); using var stream = File.Create(outputPng); encoder.Save(stream);
    }
    public static void RenderForVerification(string dats, string library, string outputPng) => CaptureForVerification(dats, library, outputPng);

    public static IReadOnlyList<string> VerifyInputWorkflow(string dats, string library, string reportPath)
    {
        var window = new ContentPatcherWindow(dats, library) { rendering = true };
        window.LoadLibrary();
        var checks = new List<string>();
        var first = window.contentCatalog?.Items.FirstOrDefault() ?? throw new InvalidDataException("UI verification requires a nonempty content catalog.");
        Need(!window.buildButton.IsEnabled, "Build starts disabled before a review");
        var firstCard = (Border)window.cards.Children[0];
        var checkbox = (CheckBox)((StackPanel)firstCard.Child).Children[1];
        checkbox.IsChecked = true; checkbox.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Need(window.selected.SetEquals([first.Id]) && window.detailInclude.IsChecked == true, "Card checkbox includes its item and synchronizes the detail checkbox");
        window.search.Text = "__no-matching-item-for-ui-verification__";
        Need(window.VisibleItems().Count() == 0 && window.selected.Contains(first.Id), "Search filtering preserves included items outside the current results");
        window.search.Text = "";
        var otherCategory = window.contentCatalog!.Items.Select(i => i.Category).FirstOrDefault(c => c != first.Category);
        if (otherCategory != null)
        {
            window.category.SelectedItem = otherCategory;
            Need(window.VisibleItems().All(i => i.Category == otherCategory) && window.selected.Contains(first.Id), "Category filtering preserves selections in other categories");
            window.category.SelectedIndex = 0;
        }
        window.detailInclude.IsChecked = false; window.detailInclude.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Need(window.selected.Count == 0 && window.detailInclude.IsChecked == false, "The detail checkbox removes the same catalog selection");
        window.SetSelected(first, true);
        window.destination.Text = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "new-ui-output-" + Guid.NewGuid().ToString("N"));
        window.reviewedPlan = new ContentPatchPlan(); window.reviewedInputs = window.Inputs(); window.UpdateActions();
        Need(window.buildButton.IsEnabled, "A reviewed unchanged selection and unused output enables Build");
        window.destination.Text += "-changed";
        Need(window.reviewedPlan == null && !window.buildButton.IsEnabled, "Changing the output invalidates the reviewed plan");
        window.reviewedPlan = new ContentPatchPlan(); window.reviewedInputs = window.Inputs(); window.UpdateActions();
        window.SetSelected(first, false);
        Need(window.reviewedPlan == null && !window.buildButton.IsEnabled, "Changing a checkbox invalidates the reviewed plan");
        window.SetSelected(first, true); window.destination.Text = dats;
        window.reviewedPlan = new ContentPatchPlan(); window.reviewedInputs = window.Inputs(); window.UpdateActions();
        Need(!window.buildButton.IsEnabled, "An existing output folder cannot enable Build even with a reviewed plan");
        Need(window.LoadImage("../outside-the-library.png") == null, "Preview paths outside the catalog are refused");
        if (window.contentCatalog.Items.FirstOrDefault(item => item.RuntimeRequirements.Count > 0) is { } required)
        {
            window.ShowDetails(required);
            Need(window.detailRuntime.Visibility == Visibility.Visible && window.detailRuntimeText.Text.Contains("Server support required") && window.detailRuntimeText.Text.Contains("Patching DATs alone"), "Required server features are visible in item details with their installation boundary");
            Need(((StackPanel)((Border)window.CreateCard(required)).Child).Children.OfType<TextBlock>().Any(t => t.Text == "Requires server feature"), "Items requiring server support receive a catalog badge");
            window.ShowDetails(first);
            Need((first.RuntimeRequirements.Count > 0) == (window.detailRuntime.Visibility == Visibility.Visible), "The server-feature notice follows the displayed item rather than a previous card");
        }
        window.ApplyWidth(960);
        Need(window.detailsColumn.Width.Value == 285 && window.cardWidth == 240, "Compact layout keeps the preview and catalog controls sized for a 960-pixel window");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        JsonFiles.Write(reportPath, new { Passed = true, Count = checks.Count, Checks = checks, WindowWasShown = false, ToolAssemblySHA256 = Engine.Hash(typeof(ContentPatcherWindow).Assembly.Location) });
        return checks;
        void Need(bool condition, string message) { if (!condition) throw new InvalidDataException("Content patcher UI: " + message); checks.Add(message); }
    }
}
