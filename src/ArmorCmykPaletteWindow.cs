using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ACAssetTool;

internal readonly record struct ArmorCmykColor(double Cyan, double Magenta, double Yellow, double Black)
{
    public Color ToRgb()
    {
        double light = 1 - Black / 100;
        byte Channel(double ink) => (byte)Math.Round(255 * light * (1 - ink / 100), MidpointRounding.AwayFromZero);
        return Color.FromRgb(Channel(Cyan), Channel(Magenta), Channel(Yellow));
    }

    public static ArmorCmykColor FromRgb(Color color)
    {
        double light = Math.Max(color.R, Math.Max(color.G, color.B)) / 255d;
        return light == 0
            ? new(0, 0, 0, 100)
            : new(
                (1 - color.R / (255 * light)) * 100,
                (1 - color.G / (255 * light)) * 100,
                (1 - color.B / (255 * light)) * 100,
                (1 - light) * 100);
    }
}

internal sealed class ArmorCmykPaletteWindow : Window
{
    private static readonly string[] ChannelNames = ["Cyan", "Magenta", "Yellow", "Black"];
    private static readonly (string Name, ArmorCmykColor Color)[] Presets =
    [
        ("White", new(0, 0, 0, 0)), ("Gray", new(0, 0, 0, 50)), ("Black", new(0, 0, 0, 100)),
        ("Cyan", new(100, 0, 0, 0)), ("Magenta", new(0, 100, 0, 0)), ("Yellow", new(0, 0, 100, 0)),
        ("Red", new(0, 100, 100, 0)), ("Green", new(100, 0, 100, 0)), ("Blue", new(100, 100, 0, 0)),
        ("Orange", new(0, 49, 100, 0)), ("Violet", new(40, 80, 0, 8)), ("Umber", new(0, 35, 60, 62))
    ];

    private readonly Slider[] sliders = new Slider[4];
    private readonly TextBox[] values = new TextBox[4];
    private readonly Border[] gradients = new Border[4];
    private readonly TextBox hex = new() { MaxLength = 7, Width = 108, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border updated = new();
    private readonly TextBlock validation = new()
    {
        Foreground = new SolidColorBrush(Color.FromRgb(255, 171, 162)),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button accept = new() { Content = "Use color", IsDefault = true, Style = StudioTheme.PrimaryButton };
    private ArmorCmykColor mix;
    private bool refreshing;

    internal static ArmorCmykColor? Pick(Window owner, Color initial, ArmorCmykColor? previousMix = null)
    {
        var window = new ArmorCmykPaletteWindow(initial, previousMix)
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        return window.ShowDialog() == true ? window.mix : null;
    }

    private ArmorCmykPaletteWindow(Color initial, ArmorCmykColor? previousMix)
    {
        var original = Color.FromRgb(initial.R, initial.G, initial.B);
        mix = previousMix is { } previous && previous.ToRgb() == original
            ? previous
            : ArmorCmykColor.FromRgb(original);

        Title = "CMYK brush color";
        Width = 510;
        MinWidth = 410;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StudioTheme.Apply(this);

        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        accept.MinWidth = 100;
        accept.Click += (_, _) => DialogResult = true;
        DockPanel.SetDock(accept, Dock.Right);
        footer.Children.Add(accept);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 78, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        footer.Children.Add(validation);

        var body = new StackPanel();
        root.Children.Add(body);
        var preview = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 12) };
        preview.Children.Add(PreviewCard("Current brush", new Border { Background = new SolidColorBrush(original) }));
        preview.Children.Add(PreviewCard("RGB preview", updated));
        body.Children.Add(preview);
        for (int channel = 0; channel < ChannelNames.Length; channel++)
            body.Children.Add(BuildChannel(channel));

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 14) };
        hexRow.Children.Add(new TextBlock { Text = "RGB hex", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) });
        AutomationProperties.SetName(hex, "RGB hexadecimal color");
        hex.TextChanged += (_, _) =>
        {
            if (refreshing) return;
            if (!TryParseHex(hex.Text, out var color))
            {
                SetValidation("Enter a six-digit RGB color.");
                return;
            }
            // Keep the exact CMYK recipe when typing an equivalent RGB spelling.
            if (mix.ToRgb() != color) mix = ArmorCmykColor.FromRgb(color);
            Refresh(edited: hex);
        };
        hex.LostKeyboardFocus += (_, _) =>
        {
            if (TryParseHex(hex.Text, out _)) Refresh();
        };
        hexRow.Children.Add(hex);
        body.Children.Add(hexRow);

        body.Children.Add(new TextBlock { Text = "Swatches", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var palette = new UniformGrid { Columns = 12 };
        foreach (var preset in Presets)
        {
            var button = new Button
            {
                Background = new SolidColorBrush(preset.Color.ToRgb()), MinHeight = 30,
                Padding = new Thickness(0), Margin = new Thickness(0, 0, 5, 0), ToolTip = preset.Name
            };
            AutomationProperties.SetName(button, preset.Name);
            button.Click += (_, _) => { mix = preset.Color; Refresh(); };
            palette.Children.Add(button);
        }
        body.Children.Add(palette);
        Refresh();
    }

    private static FrameworkElement PreviewCard(string label, Border swatch)
    {
        swatch.Height = 55;
        swatch.CornerRadius = new CornerRadius(5);
        swatch.BorderBrush = StudioTheme.Brush("Border");
        swatch.BorderThickness = new Thickness(1);
        var card = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        card.Children.Add(new TextBlock { Text = label, Foreground = StudioTheme.Brush("Muted"), Margin = new Thickness(0, 0, 0, 4) });
        card.Children.Add(swatch);
        return card;
    }

    private FrameworkElement BuildChannel(int channel)
    {
        string name = ChannelNames[channel];
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(73) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(63) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });

        sliders[channel] = new Slider
        {
            Minimum = 0, Maximum = 100, TickFrequency = .1, SmallChange = 1, LargeChange = 10,
            IsMoveToPointEnabled = true, Margin = new Thickness(0, 0, 0, 3)
        };
        AutomationProperties.SetName(sliders[channel], $"{name} slider");
        sliders[channel].ValueChanged += (_, _) =>
        {
            if (!refreshing) SetChannel(channel, sliders[channel].Value, edited: null);
        };
        var track = new StackPanel { Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(sliders[channel]);
        gradients[channel] = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, -4, 4, 0), IsHitTestVisible = false };
        track.Children.Add(gradients[channel]);
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);

        var number = new TextBox
        {
            MaxLength = 7, Padding = new Thickness(6, 7, 6, 7),
            HorizontalContentAlignment = HorizontalAlignment.Right
        };
        values[channel] = number;
        AutomationProperties.SetName(number, $"{name} percentage");
        number.TextChanged += (_, _) =>
        {
            if (refreshing) return;
            if (!double.TryParse(number.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
                !double.IsFinite(value) || value is < 0 or > 100)
            {
                SetValidation($"{name} must be between 0 and 100%.");
                return;
            }
            SetChannel(channel, value, number);
        };
        Grid.SetColumn(number, 2);
        grid.Children.Add(number);
        var percent = new TextBlock { Text = "%", Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = StudioTheme.Brush("Muted") };
        Grid.SetColumn(percent, 3);
        grid.Children.Add(percent);
        return grid;
    }

    private void SetChannel(int index, double value, TextBox? edited)
    {
        mix = WithChannel(mix, index, value);
        Refresh(edited);
    }

    private void Refresh(TextBox? edited = null)
    {
        refreshing = true;
        try
        {
            double[] ink = [mix.Cyan, mix.Magenta, mix.Yellow, mix.Black];
            for (int i = 0; i < ink.Length; i++)
            {
                sliders[i].Value = ink[i];
                if (values[i] != edited) values[i].Text = ink[i].ToString("0.##", CultureInfo.CurrentCulture);
                gradients[i].Background = new LinearGradientBrush(WithChannel(mix, i, 0).ToRgb(), WithChannel(mix, i, 100).ToRgb(), 0);
            }
            var rgb = mix.ToRgb();
            updated.Background = new SolidColorBrush(rgb);
            if (hex != edited) hex.Text = FormattedHex(rgb);
            SetValidation("");
        }
        finally
        {
            refreshing = false;
        }
    }

    private void SetValidation(string message)
    {
        validation.Text = message;
        accept.IsEnabled = message.Length == 0;
    }

    private static ArmorCmykColor WithChannel(ArmorCmykColor value, int index, double amount) => index switch
    {
        0 => value with { Cyan = amount },
        1 => value with { Magenta = amount },
        2 => value with { Yellow = amount },
        3 => value with { Black = amount },
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static string FormattedHex(Color rgb) => $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";

    internal static bool TryParseHex(string text, out Color color)
    {
        var digits = text.AsSpan().Trim();
        if (digits.StartsWith("#")) digits = digits[1..];
        if (digits.Length == 6 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        color = default;
        return false;
    }
}
