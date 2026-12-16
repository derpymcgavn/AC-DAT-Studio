using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ACAssetTool;

/// <summary>Prepares an editable Zefir project and a separately guarded client copy.</summary>
public sealed class MountFlightWindow : Window
{
    public string? ProjectFolder { get; private set; }

    private readonly string sourceDirectory;
    private readonly TextBox projectPath = new() { IsReadOnly = true, MinWidth = 180 };
    private readonly Button chooseProject = new() { Content = "Choose project…", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button enableFlight = new() { Content = "Enable Zefir flight motions", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button createClient = new() { Content = "Create flight client copy…", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button done = new() { Content = "Return to Studio", IsDefault = true, MinWidth = 140 };
    private readonly TextBlock projectStatus = Hint("Choose an editable mount project containing Zefir.");
    private readonly TextBlock clientStatus = Hint("Choose your supported original 11.6096 client, then a NEW output executable. Modified or unsupported inputs are refused.");
    private readonly TextBlock status = Hint("Prepare the project, build separate DAT copies, then use the matching experimental client and ACE server.");
    private readonly ProgressBar progress = new() { Height = 3, IsIndeterminate = true, Visibility = Visibility.Collapsed };
    private bool busy;

    public MountFlightWindow(string sourceDirectory, string? projectFolder = null)
    {
        this.sourceDirectory = Path.GetFullPath(sourceDirectory);
        StudioTheme.Apply(this);
        Title = "AC DAT Studio — Zefir flight preparation";
        Width = 880;
        Height = 860;
        MinWidth = 690;
        MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "Zefir flight preparation", FontSize = 26, FontWeight = FontWeights.SemiBold });
        header.Children.Add(Hint("Prepare matching project motions and a separate supported client copy. Flight is experimental and requires the matching ACE server."));

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        footer.Children.Add(progress);
        footer.Children.Add(new Border { Background = StudioTheme.Brush("PanelRaised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(11), Child = status, Margin = new Thickness(0, 8, 0, 10) });
        done.HorizontalAlignment = HorizontalAlignment.Right;
        done.Click += (_, _) => { if (!busy) DialogResult = ProjectFolder != null; };
        footer.Children.Add(done);

        var form = new StackPanel { Margin = new Thickness(1, 0, 10, 0) };
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var projectForm = Card(form, "1  Prepare the Zefir project", "Enable alternate flight controls for every Zefir body and color present in this project. Other mounts and the normal ground motions are retained.");
        var pathRow = new Grid { Margin = new Thickness(0, 10, 0, 8) };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition());
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(projectPath);
        Grid.SetColumn(chooseProject, 1);
        pathRow.Children.Add(chooseProject);
        projectForm.Children.Add(pathRow);
        enableFlight.Style = StudioTheme.PrimaryButton;
        projectForm.Children.Add(enableFlight);
        projectForm.Children.Add(projectStatus);
        projectForm.Children.Add(Hint("Source DATs are read-only: " + this.sourceDirectory));
        projectForm.Children.Add(Hint("After enabling, use Build DAT copies in Studio. Client and server need the same newly built DAT set and registry."));

        var clientForm = Card(form, "2  Create a separate flight client", "The supported client receives a narrow player-only control patch. Your original executable stays unchanged; the output is a new file.");
        clientForm.Children.Add(createClient);
        clientForm.Children.Add(clientStatus);
        clientForm.Children.Add(Hint("Studio does not distribute, install or launch the proprietary game executable. A client copy alone does not enable flight on an ordinary server."));

        var controls = Card(form, "Use the matching flight setup", "Mount Zefir, then enter @takeoff while on supported outdoor ground.");
        controls.Children.Add(Hint("Forward, backward and turning keep their normal movement controls. While flying, Sidestep Right climbs and Sidestep Left descends. Bind these actions in the client's keyboard options if needed."));
        controls.Children.Add(Hint("Release the climb or descend control to hover. Descend to ground, then enter @land to return to normal movement. Airborne dismount and combat are restricted; forced exits return to the validated launch anchor."));
        controls.Children.Add(Hint("This prepares files for the experimental flight build. It does not establish a successful native-client flight test or resolve the existing owner-event replay limitation."));

        chooseProject.Click += (_, _) => ChooseProject();
        enableFlight.Click += async (_, _) => await EnableProject();
        createClient.Click += async (_, _) => await CreateClientCopy();
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        projectPath.Text = string.IsNullOrWhiteSpace(projectFolder) ? "" : Path.GetFullPath(projectFolder);
        RefreshAvailability();
    }

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 6, 0, 4) };

    private static StackPanel Card(Panel parent, string title, string explanation)
    {
        var content = new StackPanel { Margin = new Thickness(15) };
        content.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = StudioTheme.Brush("Accent"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Hint(explanation));
        parent.Children.Add(new Border { Child = content, Background = StudioTheme.Brush("Panel"), BorderBrush = StudioTheme.Brush("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 12) });
        return content;
    }

    private void ChooseProject()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose an editable mount project containing Zefir" };
        if (dialog.ShowDialog(this) != true) return;
        projectPath.Text = dialog.FolderName;
        RefreshAvailability();
    }

    private void RefreshAvailability()
    {
        bool hasProject = !string.IsNullOrWhiteSpace(projectPath.Text) && File.Exists(Path.Combine(projectPath.Text, "project.json"));
        enableFlight.IsEnabled = !busy && hasProject;
        chooseProject.IsEnabled = !busy;
        done.IsEnabled = !busy;
        createClient.IsEnabled = !busy;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!hasProject) projectStatus.Text = "Choose an editable mount project containing Zefir. Import mount profiles first if needed.";
    }

    private async Task EnableProject()
    {
        if (busy) return;
        string folder = projectPath.Text;
        try
        {
            busy = true;
            RefreshAvailability();
            status.Text = "Validating the project and preparing Zefir flight motions…";
            var result = await Task.Run(() => MountFlightAssets.Enable(sourceDirectory, folder, "zefir"));
            ProjectFolder = Path.GetFullPath(folder);
            projectStatus.Text = result.Changed
                ? $"Prepared {result.TableCount:N0} flight motion tables for {result.SetupCount:N0} Zefir setups."
                : $"Flight motions are already enabled for all {result.SetupCount:N0} Zefir setups. No project changes were needed.";
            status.Text = "Project ready. Return to Studio and Build DAT copies, then use the matching flight client and ACE server.";
        }
        catch (Exception error) { status.Text = error.GetBaseException().Message; }
        finally { busy = false; RefreshAvailability(); }
    }

    private async Task CreateClientCopy()
    {
        if (busy) return;
        var input = new Microsoft.Win32.OpenFileDialog { Title = "Select the supported original 11.6096 client executable", Filter = "Client executable (*.exe)|*.exe", CheckFileExists = true };
        if (input.ShowDialog(this) != true) return;
        var output = new Microsoft.Win32.SaveFileDialog { Title = "Choose a NEW flight client executable", Filter = "Client executable (*.exe)|*.exe", FileName = "acclient-flight.exe", AddExtension = true, DefaultExt = ".exe", OverwritePrompt = false };
        if (output.ShowDialog(this) != true) return;
        try
        {
            busy = true;
            RefreshAvailability();
            status.Text = "Verifying the exact supported client and writing a separate flight copy…";
            var result = await Task.Run(() => MountFlightClientCopy.Create(input.FileName, output.FileName));
            clientStatus.Text = "Created: " + result.OutputExe + "\nVerified SHA-256: " + result.OutputSha256 + "\nAudit: " + result.AuditFile;
            status.Text = "Client copy verified. It was not installed or launched. Use the matching flight-enabled DATs and experimental ACE server.";
        }
        catch (Exception error) { status.Text = error.GetBaseException().Message; }
        finally { busy = false; RefreshAvailability(); }
    }
}

public sealed record MountFlightClientCopyResult(string OutputExe, string OutputSha256, string AuditFile);

/// <summary>Exact supported-image patch; it creates a separate file and never launches it.</summary>
public static class MountFlightClientCopy
{
    public const string SupportedSha256 = "BCA95BBEBED4B9ED1FF09D0DA83144E2FC4208F63AD7ADA5CB47C3CA207CCBA9";
    public const string PatchedSha256 = "D59AC374368BA0DD467A8BC3DB72688718CFF8C217CD17D8950DDCF2ABA49D79";
    public const int SupportedLength = 4841472;
    private const int SizeOffset = 0x248, BranchOffset = 0x11379A, CaveOffset = 0x392CE0;
    private const string CaveHex = "F686AC00000002751EF686A900000004751B508B862C01000085C0740FF6800001000008587406E9970AD8FF58E9B90AD8FF";

    public static MountFlightClientCopyResult Create(string sourceExe, string outputExe)
    {
        sourceExe = Path.GetFullPath(sourceExe);
        outputExe = Path.GetFullPath(outputExe);
        if (sourceExe.Equals(outputExe, StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a different output file. The original executable cannot be replaced.");
        if (!Path.GetExtension(sourceExe).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !Path.GetExtension(outputExe).Equals(".exe", StringComparison.OrdinalIgnoreCase)) throw new IOException("Select an input executable and a new .exe output file.");
        Engine.RejectReparseAncestors(sourceExe);
        Engine.RejectReparseAncestors(outputExe);
        if (!Directory.Exists(Path.GetDirectoryName(outputExe))) throw new DirectoryNotFoundException("Choose an existing output folder.");
        string audit = outputExe + ".flight-copy.json";
        Engine.RejectReparseAncestors(audit);
        if (File.Exists(outputExe) || Directory.Exists(outputExe) || File.Exists(audit) || Directory.Exists(audit)) throw new IOException("The output executable or audit already exists. Choose a NEW output filename.");

        // Keep the source open without write/delete sharing throughout the copy.
        // No temporary raw-property mutation, source write or executable launch occurs.
        using var source = new FileStream(sourceExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length != SupportedLength) throw new InvalidDataException("Unsupported client. This copy tool requires the exact original 11.6096 executable.");
        var original = new byte[SupportedLength];
        source.ReadExactly(original);
        var patched = ApplyPlan(original);
        string token = Guid.NewGuid().ToString("N");
        string pendingExe = outputExe + "." + token + ".pending";
        string pendingAudit = audit + "." + token + ".pending";
        bool committedAudit = false;
        try
        {
            using (var target = new FileStream(pendingExe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                target.Write(patched);
                target.Flush(true);
            }
            if (HashFile(pendingExe) != PatchedSha256) throw new IOException("The written flight copy failed its exact output hash check.");
            source.Position = 0;
            if (Convert.ToHexString(SHA256.HashData(source)) != SupportedSha256) throw new IOException("The original client changed while the new copy was being written.");
            var report = new
            {
                Version = 1, Experimental = true, OriginalUnchanged = true, ClientLaunched = false, Installed = false,
                SourceSha256 = SupportedSha256, OutputSha256 = PatchedSha256, FileLength = SupportedLength,
                Predicate = "OnWalkable || (!Gravity && WeenieObj != null && native IsPlayer)",
                Regions = new[] { new { Offset = SizeOffset, Length = 4 }, new { Offset = BranchOffset, Length = 9 }, new { Offset = CaveOffset, Length = 50 } },
                ChecksumNote = "The original GUI PE checksum is retained; exact output SHA-256 is verified.",
                Limits = "Requires matching flight DATs and experimental server. A verified copy is not a native-client flight test. The owner-event replay limitation remains unresolved."
            };
            using (var reportFile = new FileStream(pendingAudit, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(reportFile, report, new JsonSerializerOptions { WriteIndented = true });
                reportFile.Flush(true);
            }
            File.Move(pendingAudit, audit, false);
            committedAudit = true;
            File.Move(pendingExe, outputExe, false);
            return new(outputExe, PatchedSha256, audit);
        }
        catch
        {
            if (committedAudit) File.Delete(audit);
            throw;
        }
        finally
        {
            if (File.Exists(pendingExe)) File.Delete(pendingExe);
            if (File.Exists(pendingAudit)) File.Delete(pendingAudit);
        }
    }

    internal static byte[] ApplyPlan(byte[] original)
    {
        if (original.Length != SupportedLength || Convert.ToHexString(SHA256.HashData(original)) != SupportedSha256)
            throw new InvalidDataException("Unsupported or modified client. Only the exact original 11.6096 executable is accepted.");
        Guard(original, SizeOffset, Convert.FromHexString("E01C3900"));
        Guard(original, BranchOffset, Convert.FromHexString("F686AC000000027428"));
        Guard(original, CaveOffset, new byte[50]);
        var patched = (byte[])original.Clone();
        Convert.FromHexString("121D3900").CopyTo(patched, SizeOffset);
        Convert.FromHexString("E941F5270090909090").CopyTo(patched, BranchOffset);
        Convert.FromHexString(CaveHex).CopyTo(patched, CaveOffset);
        if (Convert.ToHexString(SHA256.HashData(patched)) != PatchedSha256) throw new InvalidDataException("The client patch plan failed its exact output hash check.");
        return patched;
    }

    private static void Guard(byte[] source, int offset, byte[] expected)
    {
        if (!source.AsSpan(offset, expected.Length).SequenceEqual(expected)) throw new InvalidDataException("A supported client patch region no longer matches its original bytes.");
    }

    private static string HashFile(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
