using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using NodeRow = Ming_AutoClicker.ViewModels.MacroEditorViewModel.NodeRow;
using Placement = Ming_AutoClicker.ViewModels.MacroEditorViewModel.Placement;

namespace Ming_AutoClicker.Views.Macros;

public partial class MacroEditorView
{
    private bool? _narrow;
    private bool _syncing;
    private Point? _dragOrigin;
    private ListBoxItem? _dropItem;
    private readonly string _dragFormat = $"Ming.MacroNodes.{Guid.NewGuid():N}";

    private void ResizeLibrary()
    {
        if (_viewModel == null || ActualWidth <= 0) return;
        bool narrow = ActualWidth < 970;
        if (_narrow == narrow) return;
        _narrow = narrow;
        LibraryReserve.Width = narrow ? 0 : 202;
        _viewModel.LibraryOpen = !narrow;
    }

    private void CloseLibrary(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null) _viewModel.LibraryOpen = false;
    }

    private void OnLibraryItem(object sender, RoutedEventArgs e)
    {
        if (_narrow == true) CloseLibrary(sender, e);
    }

    private void OnEditorUpdated(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MacroEditorViewModel.Rows) or nameof(MacroEditorViewModel.SelectedRow))
            SyncSelectedRow();
        if (e.PropertyName == nameof(MacroEditorViewModel.SelectedAction))
            ActionPropertiesScrollViewer.ScrollToTop();
        if (e.PropertyName == nameof(MacroEditorViewModel.ScriptErrorLine) && _viewModel?.ScriptErrorLine is > 0)
            SelectScriptError(_viewModel.ScriptErrorLine);
    }

    private void SelectScriptError(int line)
    {
        // Source lines are split by actual newlines, not visual soft wrapping.
        var source = ScriptEditor.Text;
        int start = 0;
        for (int i = 1; i < line; ++i)
        {
            start = source.IndexOf('\n', start) + 1;
            if (start == 0) return;
        }
        int end = source.IndexOf('\n', start);
        ScriptEditor.Focus();
        ScriptEditor.Select(start, (end < 0 ? source.Length : end) - start);
        int displayLine = ScriptEditor.GetLineIndexFromCharacterIndex(start);
        if (displayLine >= 0) ScriptEditor.ScrollToLine(displayLine);
    }

    private void SyncSelectedRow()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var selected = _viewModel?.SelectedRow;
            ActionListBox.SelectedItem = selected;
            if (selected != null) ActionListBox.ScrollIntoView(selected);
        }
        finally { _syncing = false; }
    }

    private void NodeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _viewModel == null || e.OriginalSource != ActionListBox) return;
        var selection = ActionListBox.SelectedItems.Cast<NodeRow>().ToArray();
        if (selection.Length == 0) return; // ItemsSource may be refreshing after a move.
        _syncing = true;
        try { _viewModel.SelectRows(selection, e.AddedItems.OfType<NodeRow>().LastOrDefault() ?? selection[^1]); }
        finally { _syncing = false; }
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (_viewModel is not { CanEdit: true, TreePane: true } vm || Keyboard.FocusedElement is TextBoxBase) return;
        ICommand? command = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.C, ModifierKeys.Control) => vm.CopyNodesCommand,
            (Key.V, ModifierKeys.Control) => vm.PasteNodesCommand,
            (Key.Z, ModifierKeys.Control) => vm.UndoCommand,
            (Key.Y, ModifierKeys.Control) => vm.RedoCommand,
            (Key.Delete, ModifierKeys.None) when ActionListBox.IsKeyboardFocusWithin => vm.RemoveActionCommand,
            (Key.F9, ModifierKeys.None) => vm.BreakpointCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true) return;
        e.Handled = true;
        command.Execute(null);
    }

    private ListBoxItem? Container(object source) =>
        source is DependencyObject child ? ItemsControl.ContainerFromElement(ActionListBox, child) as ListBoxItem : null;

    private void BeginNodeDrag(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = Container(e.OriginalSource)?.DataContext is NodeRow { Alternate: false } ?
            e.GetPosition(ActionListBox) : null;
    }

    private void DragNode(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed || _viewModel?.CanEdit != true) return;
        var delta = e.GetPosition(ActionListBox) - origin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragOrigin = null;
        try { DragDrop.DoDragDrop(ActionListBox, new DataObject(_dragFormat, "move"), DragDropEffects.Move); }
        finally { ClearPreview(); }
    }

    private void PreviewNodeDrop(object sender, DragEventArgs e) => HandleDrop(e, preview: true);
    private void DropNode(object sender, DragEventArgs e) => HandleDrop(e, preview: false);
    private void ClearNodeDrop(object sender, DragEventArgs e) => ClearPreview();
    private void ClearPreview()
    {
        if (_dropItem == null) return;
        _dropItem.ClearValue(Control.BorderBrushProperty);
        _dropItem.ClearValue(Control.BorderThicknessProperty);
        _dropItem = null;
    }

    private void HandleDrop(DragEventArgs e, bool preview)
    {
        ClearPreview();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_viewModel == null || !e.Data.GetDataPresent(_dragFormat, false) ||
            Container(e.OriginalSource) is not { DataContext: NodeRow row } item) return;
        var fraction = e.GetPosition(item).Y / Math.Max(1, item.ActualHeight);
        var where = row.Alternate ? Placement.Else : row.Group && fraction is > 0.25 and < 0.75
            ? Placement.Child : fraction < 0.5 ? Placement.Before : Placement.After;
        if (!_viewModel.MoveNodes(row, where, preview)) return;
        e.Effects = DragDropEffects.Move;
        if (!preview) return;
        _dropItem = item;
        item.BorderBrush = (Brush)FindResource("PrimaryLightBrush");
        item.BorderThickness = where switch
        {
            Placement.Before => new Thickness(1, 4, 1, 0),
            Placement.After => new Thickness(1, 0, 1, 4),
            _ => new Thickness(3)
        };
    }

    private void ParameterUpdated(object sender, DataTransferEventArgs e)
    {
        if (BindingOperations.GetBinding(e.TargetObject, e.Property)?.Path.Path is { } field)
            _viewModel?.ParameterEdited(field);
    }

    private void InsertExpression(object sender, RoutedEventArgs e)
    {
        var text = (sender as Button)?.Tag as string ??
            (VariablePicker.SelectedItem as MacroEditorViewModel.VariableChoice)?.Reference;
        if (string.IsNullOrEmpty(text)) { VariablePicker.IsDropDownOpen = true; return; }
        if (ExpressionEditor.Text == "true" || ExpressionEditor.Text == "0") ExpressionEditor.SelectAll();
        int offset = ExpressionEditor.SelectionStart;
        ExpressionEditor.SelectedText = text;
        ExpressionEditor.Focus();
        ExpressionEditor.Select(offset + text.Length, 0);
    }

    private void ChooseWindow(object sender, RoutedEventArgs e) => _viewModel?.ChooseWindow(Window.GetWindow(this));
    private void ChooseFile(object sender, RoutedEventArgs e) => _viewModel?.ChooseFile();
    private async void PickFlowPoint(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null) await _viewModel.PickNodePointAsync((sender as Button)?.Tag as string == "End");
    }

    private double? _consoleHeight;

    private void ResizeConsole(object sender, DragDeltaEventArgs e) =>
        UpdateConsoleHeight(ConsolePanel.Height - e.VerticalChange);

    private void UpdateConsoleHeight(double? draggedHeight = null)
    {
        const double minHeight = 120;
        // Reserve 200 for the editor (including two rows of tools) and 118 for the header, grip and footer.
        var maxHeight = Math.Max(minHeight, ActualHeight - 318);
        var preferred = draggedHeight ?? _consoleHeight ?? Math.Clamp(ActualHeight * .29, 130, 190);
        ConsolePanel.Height = Math.Clamp(preferred, minHeight, maxHeight);
        if (draggedHeight.HasValue) _consoleHeight = ConsolePanel.Height;
    }

    private void ScrollRunLog(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
    private void ShowMore(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private async void PreviewCoordinate(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.MouseClickAction is not { } click) return;
        var canvas = new Canvas { IsHitTestVisible = false };
        var window = new Window
        {
            AllowsTransparency = true, Background = Brushes.Transparent, ShowActivated = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Topmost = true, Content = canvas, IsHitTestVisible = false
        };
        window.SourceInitialized += (_, _) => Win32Api.FitWindowToVirtualScreen(window);
        try
        {
            window.Show();
            var point = canvas.PointFromScreen(new Point(click.X, click.Y));
            var marker = new Ellipse { Width = 28, Height = 28, Stroke = Brushes.Crimson, StrokeThickness = 4 };
            Canvas.SetLeft(marker, point.X - 14);
            Canvas.SetTop(marker, point.Y - 14);
            canvas.Children.Add(marker);
            _viewModel.StatusMessage = LocalizationService.Current.GetString("TreePreviewHint");
            await Task.Delay(1500);
        }
        finally { window.Close(); }
    }
}
