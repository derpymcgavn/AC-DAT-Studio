using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ACAssetTool;

/// <summary>Edits the real global skill-table definition through an editable project.</summary>
public sealed class RidingSkillWindow : Window
{
    public string? ProjectFolder { get; private set; }

    private readonly string sourceDirectory;
    private readonly string? activeProjectFolder;
    private readonly RadioButton activeChoice = new() { Content = "Save into the active project", GroupName = "Destination", Foreground = StudioTheme.Brush("Text") };
    private readonly RadioButton newChoice = new() { Content = "Create a NEW skill-table project", GroupName = "Destination", Foreground = StudioTheme.Brush("Text") };
    private readonly TextBox divisor = Number("3");
    private readonly TextBox trainedCost = Number("4");
    private readonly TextBox specializedCost = Number("8");
    private readonly TextBlock formula = Hint("");
    private readonly TextBlock costExplanation = Hint("");
    private readonly TextBlock activePath = Hint("");
    private readonly TextBlock destination = Hint("Choose a parent folder for the new project.");
    private readonly TextBlock status = Hint("Saving enables Riding in the selected project. Build DAT copies afterward.");
    private readonly Button browseParent = new() { Content = "Choose parent folder…", Margin = new Thickness(0, 7, 0, 0) };
    private readonly Button save = new() { Name = "SaveRidingToProject", Content = "Save Riding to project", IsDefault = true };
    private readonly Button cancel = new() { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly string childName = "AC-Riding-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];
    private string? parentFolder;
    private bool busy;
    private bool initialized;

    public RidingSkillWindow(string sourceDirectory, string? projectFolder = null)
    {
        this.sourceDirectory = Path.GetFullPath(sourceDirectory);
        activeProjectFolder = string.IsNullOrWhiteSpace(projectFolder) ? null : Path.GetFullPath(projectFolder);
        StudioTheme.Apply(this);
        Title = "AC DAT Studio — Riding skill";
        Width = 790;
        Height = 810;
        MinWidth = 640;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "Riding skill", FontSize = 26, FontWeight = FontWeights.SemiBold });
        header.Children.Add(Hint("Add the skill to the client DAT and use the matching ACE Riding integration."));

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        footer.Children.Add(new Border
        {
            Background = StudioTheme.Brush("PanelRaised"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11), Child = status, Margin = new Thickness(0, 0, 0, 10)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        save.Style = StudioTheme.PrimaryButton;
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        footer.Children.Add(buttons);

        var form = new StackPanel { Margin = new Thickness(15) };
        root.Children.Add(new Border
        {
            Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush("Border"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Child = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        });
        form.Children.Add(new TextBlock
        {
            Text = "Riding · Skill ID 55 · Other", FontSize = 17, FontWeight = FontWeights.SemiBold,
            Foreground = StudioTheme.Brush("Accent"), TextWrapping = TextWrapping.Wrap
        });
        form.Children.Add(Hint("Written into the actual SkillTable record 0x0E000004. Name, Strength + Coordination attributes and the Run icon are fixed."));
        form.Children.Add(Heading("Formula and skill credits"));
        form.Children.Add(Field("Attribute divisor", divisor, "A whole number from 1 to 100. The skill baseline is (Strength + Coordination) / divisor."));
        formula.FontSize = 16;
        formula.Foreground = StudioTheme.Brush("Text");
        form.Children.Add(formula);
        form.Children.Add(Field("Training credits", trainedCost, "Credits needed to train Riding, from 0 to 100."));
        form.Children.Add(Field("Specialization credits (total)", specializedCost, "Total credits including training, up to 100. A total of 8 with 4 training credits means 4 additional credits to specialize."));
        form.Children.Add(costExplanation);
        form.Children.Add(Hint("Untrained Riding uses its attribute baseline. Training, specialization and invested XP use normal skill advancement."));

        form.Children.Add(Heading("Project destination"));
        activeChoice.Margin = new Thickness(0, 3, 0, 0);
        form.Children.Add(activeChoice);
        activePath.Margin = new Thickness(24, 3, 0, 7);
        activePath.Text = activeProjectFolder ?? "No active project. Create a new project below.";
        form.Children.Add(activePath);
        newChoice.Margin = new Thickness(0, 7, 0, 0);
        form.Children.Add(newChoice);
        destination.Margin = new Thickness(24, 3, 0, 0);
        form.Children.Add(destination);
        form.Children.Add(browseParent);
        form.Children.Add(Hint("Asset projects receive the Riding build option. A portal record workspace must contain SkillTable 0x0E000004. New projects contain that skill-table record."));
        form.Children.Add(Heading("Build separate DAT copies"));
        form.Children.Add(Hint("Source DATs stay read-only: " + this.sourceDirectory));
        form.Children.Add(Hint("Save the project, then Build DAT copies in Studio. Use the matching DATs on client and server; the ACE Riding patch supplies progression and mounted speed behavior."));

        bool hasActiveProject = activeProjectFolder != null && File.Exists(Path.Combine(activeProjectFolder, "project.json"));
        activeChoice.IsEnabled = hasActiveProject;
        activeChoice.IsChecked = hasActiveProject;
        newChoice.IsChecked = !hasActiveProject;
        foreach (var field in new[] { divisor, trainedCost, specializedCost }) field.TextChanged += (_, _) => RefreshExplanation();
        activeChoice.Checked += (_, _) => RefreshDestination();
        newChoice.Checked += (_, _) => RefreshDestination();
        browseParent.Click += (_, _) => ChooseParent();
        save.Click += async (_, _) => await SaveRidingToProject();
        Loaded += async (_, _) =>
        {
            if (initialized) return;
            initialized = true;
            if (hasActiveProject) await LoadSettings();
        };
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        RefreshExplanation();
        RefreshDestination();
    }

    private static TextBox Number(string value) => new() { Text = value, Width = 115, HorizontalAlignment = HorizontalAlignment.Left };
    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 6, 0, 4) };
    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = StudioTheme.Brush("Accent"), Margin = new Thickness(0, 14, 0, 7) };
    private static FrameworkElement Field(string label, TextBox input, string help)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(255) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) });
        input.ToolTip = help;
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        return row;
    }

    private void RefreshExplanation()
    {
        formula.Text = int.TryParse(divisor.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) && d is > 0 and <= 100
            ? $"Riding = (Strength + Coordination) / {d}" : "Enter a whole-number divisor from 1 to 100.";
        costExplanation.Text = int.TryParse(trainedCost.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int train) && train is >= 0 and <= 100 &&
            int.TryParse(specializedCost.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int total) && total >= train && total <= 100
            ? $"{train} credits to train + {total - train} additional credits to specialize = {total} total."
            : "Enter costs from 0 to 100; the specialization total must include the training cost.";
    }

    private void RefreshDestination()
    {
        destination.Text = parentFolder == null ? "Choose a parent folder. A new child project will be created inside it." : Path.Combine(parentFolder, childName);
        browseParent.IsEnabled = !busy && newChoice.IsChecked == true;
        save.IsEnabled = !busy;
    }

    private void ChooseParent()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a parent folder for the NEW Riding skill project" };
        if (dialog.ShowDialog(this) != true) return;
        parentFolder = dialog.FolderName;
        newChoice.IsChecked = true;
        RefreshDestination();
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Cursor = value ? Cursors.Wait : null;
        divisor.IsEnabled = trainedCost.IsEnabled = specializedCost.IsEnabled = newChoice.IsEnabled = cancel.IsEnabled = !value;
        activeChoice.IsEnabled = !value && activeProjectFolder != null && File.Exists(Path.Combine(activeProjectFolder, "project.json"));
        RefreshDestination();
    }

    private async Task LoadSettings()
    {
        SetBusy(true);
        status.Text = "Reading Riding settings from the active project…";
        try
        {
            var settings = await Task.Run(() => RidingSkills.GetSettings(activeProjectFolder!));
            divisor.Text = settings.Divisor.ToString(CultureInfo.InvariantCulture);
            trainedCost.Text = settings.TrainedCost.ToString(CultureInfo.InvariantCulture);
            specializedCost.Text = settings.SpecializedCost.ToString(CultureInfo.InvariantCulture);
            status.Text = "Saving enables Riding in the selected project. Build DAT copies afterward.";
        }
        catch (Exception error)
        {
            status.Text = "Could not read the active project: " + error.GetBaseException().Message + " Choose a new project or reopen a valid project in Studio.";
            newChoice.IsChecked = true;
        }
        finally { SetBusy(false); }
    }

    private RidingSkillEdit ReadSettings()
    {
        int Read(TextBox field, string label, int minimum)
        {
            if (int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= 100) return value;
            field.Focus();
            field.SelectAll();
            throw new InvalidDataException($"{label} must be a whole number from {minimum} to 100.");
        }
        var settings = new RidingSkillEdit { Enabled = true, Divisor = Read(divisor, "The divisor", 1), TrainedCost = Read(trainedCost, "Training credits", 0), SpecializedCost = Read(specializedCost, "Specialization credits", 0) };
        if (settings.SpecializedCost < settings.TrainedCost)
        {
            specializedCost.Focus();
            specializedCost.SelectAll();
            throw new InvalidDataException("Specialization is the total cost, so it must be at least the training cost. For example: 4 to train, 8 total to specialize.");
        }
        return settings;
    }

    private async Task SaveRidingToProject()
    {
        if (busy) return;
        try
        {
            var settings = ReadSettings();
            bool useActive = activeChoice.IsChecked == true;
            if (!useActive && parentFolder == null) throw new InvalidDataException("Choose a parent folder for the new Riding skill project.");
            string folder = useActive ? activeProjectFolder ?? throw new InvalidDataException("Open an editable project or choose a new project.") : Path.Combine(parentFolder!, childName);
            string sourceRoot = Path.TrimEndingDirectorySeparator(sourceDirectory);
            string output = Path.GetFullPath(folder);
            if (output.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase) || output.StartsWith(sourceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a project folder outside the source DAT folder so the source remains read-only.");
            if (!useActive && (Directory.Exists(output) || File.Exists(output))) throw new IOException("The new project folder already exists. Choose another parent folder or reopen this dialog to create a fresh child folder.");
            SetBusy(true);
            status.Text = useActive ? "Saving Riding skill settings to the active project…" : "Creating the Riding skill-table project…";
            await Task.Run(() =>
            {
                if (useActive) RidingSkills.Enable(sourceDirectory, output, settings);
                else RidingSkills.CreateProject(sourceDirectory, output, settings);
            });
            ProjectFolder = output;
            DialogResult = true;
        }
        catch (Exception error) { status.Text = error.GetBaseException().Message; }
        finally { SetBusy(false); }
    }
}
