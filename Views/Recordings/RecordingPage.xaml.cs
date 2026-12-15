using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Views.Recordings;

public partial class RecordingPage : UserControl
{
    public RecordingPage()
    {
        InitializeComponent();
        TrackControlPress(StartButton);
    }

    private void TrackControlPress(Button button)
    {
        RecordingButtonPress? press = null;
        void SetPress(uint key) => button.CommandParameter =
            DataContext is RecordingPageViewModel { State: RecordingState.Recording } && press?.VirtualKey == key
                ? press : null;
        void ClearPress(object sender, RoutedEventArgs e) => button.CommandParameter = null;

        // ButtonBase executes the command on mouse release, Space release or Enter press.
        button.PreviewMouseLeftButtonDown += (_, e) => press = new(e.Timestamp);
        button.PreviewMouseLeftButtonUp += (_, _) => SetPress(0);
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Space or Key.Return)) return;
            var key = (uint)KeyInterop.VirtualKeyFromKey(e.Key);
            if (!e.IsRepeat) press = new(e.Timestamp, key);
            if (e.Key == Key.Return) SetPress(key);
        };
        button.PreviewKeyUp += (_, e) =>
        {
            if (e.Key == Key.Space) SetPress((uint)KeyInterop.VirtualKeyFromKey(e.Key));
        };
        button.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(ClearPress), true);
        button.AddHandler(KeyDownEvent, new KeyEventHandler(ClearPress), true);
        button.AddHandler(KeyUpEvent, new KeyEventHandler(ClearPress), true);
        button.LostKeyboardFocus += (_, _) => press = null;
    }

    private void OnItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        if (button.DataContext is RecordingItemViewModel item && item.SelectCommand.CanExecute(null))
            item.SelectCommand.Execute(null);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
