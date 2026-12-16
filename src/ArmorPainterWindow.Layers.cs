using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ACAssetTool;

internal sealed partial class ArmorPainterWindow
{
    private sealed record LayerRow(Guid Id, string Label);
    private sealed record BlendOption(ArmorPaintBlendMode Mode, string Label);
    private readonly ListBox layerList = new() { Height = 134, DisplayMemberPath = nameof(LayerRow.Label) };
    private readonly TextBox layerName = new() { MaxLength = 96, ToolTip = "Layer name" };
    private readonly TextBox layerOpacity = new() { Width = 60, Padding = new(5), MaxLength = 3, ToolTip = "Layer opacity from 0 to 100 percent" };
    private readonly CheckBox layerVisible = new() { Content = "Visible", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
    private readonly ComboBox layerBlend = new() { DisplayMemberPath = nameof(BlendOption.Label), SelectedValuePath = nameof(BlendOption.Mode) };
    private Button undoButton = null!, redoButton = null!;
    private bool refreshingLayers, updatingOpacity;

    private void AddHistoryControls(Panel bar)
    {
        undoButton = Button("Undo", () => Step(false));
        undoButton.ToolTip = "Undo · Ctrl+Z";
        redoButton = Button("Redo", () => Step(true));
        redoButton.ToolTip = "Redo · Ctrl+Y or Ctrl+Shift+Z";
        var depth = new TextBox { Text = UndoLevels.ToString(CultureInfo.InvariantCulture), Width = 62, Padding = new(5), MaxLength = 3,
            ToolTip = "Number of edits to keep, from 1 to 100. Large edits may reach the memory limit first." };
        void SetDepth()
        {
            if (int.TryParse(depth.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                history.Limit = count;
            depth.Text = UndoLevels.ToString(CultureInfo.InvariantCulture);
            RefreshHistory();
        }
        depth.LostKeyboardFocus += (_, _) => SetDepth();
        BindEnter(depth, SetDepth);
        bar.Children.Add(undoButton);
        bar.Children.Add(redoButton);
        bar.Children.Add(ToolLabel("Undo levels"));
        bar.Children.Add(depth);
        RefreshHistory();
    }

    private FrameworkElement BuildLayersPanel()
    {
        var panel = new StackPanel { Margin = new(8) };
        VirtualizingPanel.SetIsVirtualizing(layerList, false);
        var appearance = new DockPanel { Margin = new(0, 0, 0, 6) };
        appearance.Children.Add(ToolLabel("Blend"));
        layerBlend.ItemsSource = Enum.GetValues<ArmorPaintBlendMode>().Select(mode =>
            new BlendOption(mode, mode == ArmorPaintBlendMode.SoftLight ? "Soft light" : mode.ToString())).ToArray();
        appearance.Children.Add(layerBlend);
        panel.Children.Add(appearance);
        layerBlend.SelectionChanged += (_, _) =>
        {
            if (!refreshingLayers && layerBlend.SelectedValue is ArmorPaintBlendMode mode)
                EditLayers(stack => stack.SetLayerBlendMode(mode));
        };
        panel.Children.Add(layerList);
        panel.Children.Add(new TextBlock { Text = "Base texture · locked", Foreground = StudioTheme.Brush("Muted"), Margin = new(3, 5, 0, 5) });
        var actions = new WrapPanel();
        actions.Children.Add(Button("New", () => EditLayers(stack => stack.AddLayer())));
        actions.Children.Add(Button("Duplicate", () => EditLayers(stack => stack.DuplicateLayer())));
        actions.Children.Add(Button("Delete", () => EditLayers(stack => stack.RemoveLayer())));
        actions.Children.Add(Button("Move up", () => EditLayers(stack => stack.MoveLayer(1))));
        actions.Children.Add(Button("Move down", () => EditLayers(stack => stack.MoveLayer(-1))));
        panel.Children.Add(actions);

        var rename = new DockPanel { Margin = new(0, 7, 0, 3) };
        var renameButton = Button("Rename", () => EditLayers(stack => stack.RenameLayer(layerName.Text)));
        DockPanel.SetDock(renameButton, Dock.Right);
        rename.Children.Add(renameButton);
        rename.Children.Add(layerName);
        panel.Children.Add(rename);
        BindEnter(layerName, () => EditLayers(stack => stack.RenameLayer(layerName.Text)));

        var settings = new WrapPanel { Margin = new(1, 3, 0, 0) };
        settings.Children.Add(layerVisible);
        settings.Children.Add(ToolLabel("Opacity %"));
        settings.Children.Add(layerOpacity);
        panel.Children.Add(settings);
        void SetOpacity()
        {
            if (refreshingLayers || updatingOpacity || stroke || active?.Pixels is not { } stack) return;
            updatingOpacity = true;
            try
            {
                if (int.TryParse(layerOpacity.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int percentage))
                {
                    history.Begin(stack);
                    try { stack.SetLayerOpacity(Math.Clamp(percentage, 0, 100) / 100d); }
                    finally { if (history.Commit()) Flush(active, stack.FullArea); }
                    RefreshHistory();
                }
                layerOpacity.Text = (stack.ActiveLayer.Opacity * 100).ToString("0", CultureInfo.InvariantCulture);
            }
            finally { updatingOpacity = false; }
        }
        layerOpacity.LostKeyboardFocus += (_, _) => SetOpacity();
        BindEnter(layerOpacity, SetOpacity);
        layerVisible.Checked += (_, _) => ChangeVisibility(true);
        layerVisible.Unchecked += (_, _) => ChangeVisibility(false);
        layerList.SelectionChanged += (_, _) =>
        {
            if (refreshingLayers || stroke || active?.Pixels is not { } stack || layerList.SelectedItem is not LayerRow row) return;
            stack.ActiveLayerId = row.Id;
            SetLayerFields(stack.ActiveLayer);
        };
        return new Border { BorderBrush = StudioTheme.Brush("Border"), BorderThickness = new(1), Background = StudioTheme.Brush("Panel"), Child = panel };
    }

    private void BindEnter(TextBox input, Action action)
    {
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            try { action(); }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
            e.Handled = true;
        };
    }

    private void ChangeVisibility(bool value)
    {
        if (!refreshingLayers) EditLayers(stack => stack.SetLayerVisible(value));
    }

    private void EditLayers(Action<ArmorPaintLayerStack> change)
    {
        if (stroke || active?.Pixels is not { } stack) return;
        history.Begin(stack);
        try { change(stack); }
        finally
        {
            if (history.Commit()) Flush(active, stack.FullArea);
            RefreshLayers();
        }
    }

    private void RefreshLayers()
    {
        if (active?.Pixels is not { } stack) return;
        var rows = stack.Layers.Reverse().Select(layer => new LayerRow(layer.Id,
            layer.Visible ? layer.Name : layer.Name + " (hidden)")).ToArray();
        refreshingLayers = true;
        try
        {
            layerList.ItemsSource = rows;
            layerList.SelectedItem = rows.First(row => row.Id == stack.ActiveLayerId);
            FillLayerFields(stack.ActiveLayer);
        }
        finally { refreshingLayers = false; }
        RefreshHistory();
    }

    private void SetLayerFields(ArmorPaintLayer layer)
    {
        refreshingLayers = true;
        try { FillLayerFields(layer); }
        finally { refreshingLayers = false; }
    }

    private void FillLayerFields(ArmorPaintLayer layer)
    {
        layerName.Text = layer.Name;
        layerVisible.IsChecked = layer.Visible;
        layerBlend.SelectedValue = layer.BlendMode;
        layerOpacity.Text = (layer.Opacity * 100).ToString("0", CultureInfo.InvariantCulture);
    }

    private bool CanPaint(ArmorPaintLayerStack stack)
    {
        if (stack.ActiveLayer.Visible && stack.ActiveLayer.Opacity > 0) return true;
        status.Text = "Choose a visible layer with opacity above zero.";
        return false;
    }

    private void FinishStroke()
    {
        if (!stroke) return;
        stroke = false;
        lastPointer = null;
        clonePixels = null;
        surfaces.IsEnabled = pendingDecal == null;
        history.Commit();
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        undoButton.IsEnabled = history.UndoCount != 0;
        redoButton.IsEnabled = history.RedoCount != 0;
        undoButton.Content = history.UndoCount == 0 ? "Undo" : $"Undo ({history.UndoCount})";
        redoButton.Content = history.RedoCount == 0 ? "Redo" : $"Redo ({history.RedoCount})";
    }

    private void Step(bool redo)
    {
        if (stroke || pendingDecal != null) return;
        var stack = redo ? history.Redo() : history.Undo();
        if (stack == null) return;
        var target = paintable.Values.First(item => item.Pixels == stack);
        surfaces.SelectedItem = target;
        Flush(target, stack.FullArea);
        RefreshLayers();
    }
}
