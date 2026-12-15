using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Schedules;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddScheduleTimePickerTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Schedule wheels accept typed, clicked and scrolled values only on confirmation", ScheduleWheelInput));
        tests.Add(("Schedule picker renders seven rows per active column in both languages", ScheduleWheelLayout));
    }

    // Construct routed key events without creating an HWND or sending real input.
    private sealed class PickerInputSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static void SendPickerKey(TextBox input, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, new PickerInputSource(), 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        input.RaiseEvent(args);
        Check(args.Handled, $"The picker must consume {key} before the parent task dialog.");
    }

    private static Task ScheduleWheelInput()
    {
        var initial = new DateTime(2028, 1, 31, 23, 45, 59, 995);
        var picker = new ScheduleTimePicker { Value = initial };
        Equal(ClickMode.Release, ((ToggleButton)picker.FindName("PickerButton")).ClickMode);
        Check(!((Popup)picker.FindName("PickerPopup")).StaysOpen);
        TextBox Field(string field) => (TextBox)picker.FindName(field + "Input");
        var apply = (Button)picker.FindName("ApplyButton");
        var panel = (FrameworkElement)picker.FindName("PickerPanel");
        PixelLayout(panel, 400, 284, 96);
        Field("Month").Text = "2";
        Equal("29", Field("Day").Text);
        Field("Year").Text = "2029";
        Equal("28", Field("Day").Text);
        Field("Hour").Text = "24";
        Check(!apply.IsEnabled);
        Field("Hour").Text = "00";
        Field("Minute").Text = "60";
        Check(!apply.IsEnabled);
        Field("Minute").Text = "03";
        var millisecond = Field("Millisecond");
        millisecond.Text = "abc";
        Check(!apply.IsEnabled);
        millisecond.Text = "999";
        Check(apply.IsEnabled);
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 10, -Mouse.MouseWheelDeltaForOneLine)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent
        };
        millisecond.RaiseEvent(wheel);
        Check(wheel.Handled);
        Equal("000", millisecond.Text);
        var seconds = (StackPanel)Field("Second").Parent;
        seconds.Children.OfType<Button>().Single(b => Equals(b.Content, "01"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Equal("01", Field("Second").Text);
        Equal(initial, picker.Value);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var selected = new DateTime(2029, 2, 28, 0, 3, 1, 0);
        Equal(selected, picker.Value);
        ((Button)picker.FindName("NowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Equal(selected, picker.Value);
        SendPickerKey(millisecond, Key.Escape);
        Equal(selected, picker.Value);
        picker.Value = selected;
        millisecond.Text = "105";
        SendPickerKey(millisecond, Key.Enter);
        Equal(selected.AddMilliseconds(105), picker.Value);
        Check(!((Popup)picker.FindName("PickerPopup")).IsOpen);
        return Task.CompletedTask;
    }

    // Opt-in desktop test. Only route events inside the test window, without sending system input.
    private static async Task SchedulePopupDismissal()
    {
        var editor = new ScheduleEditorWindow([], []);
        var picker = (ScheduleTimePicker)editor.FindName("TimePicker");
        var button = (ToggleButton)picker.FindName("PickerButton");
        var popup = (Popup)picker.FindName("PickerPopup");
        var field = (TextBox)picker.FindName("MillisecondInput");
        var original = new DateTime(2032, 2, 29, 12, 34, 56, 123);
        picker.Value = original;
        int closes = 0;
        popup.Closed += (_, _) => closes++;

        static void MouseDown(UIElement target) =>
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            });

        async Task Open()
        {
            button.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(popup.IsOpen && popup.Child.IsVisible);
            var source = PresentationSource.FromVisual(popup.Child);
            Check(source != null && source != PresentationSource.FromVisual(editor));
            Equal("123", field.Text);
            MouseDown(field);
            field.Text = "999";
            Check(popup.IsOpen);
        }

        async Task CheckDismissal(int count)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(editor.IsVisible && !popup.IsOpen && button.IsChecked == false);
            Equal(count, closes);
            Equal(original, picker.Value);
            Equal("123", field.Text);
        }

        try
        {
            editor.Show();
            editor.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UIElement[] outside = [editor, (TextBox)editor.FindName("NameInput"), button];
            for (int i = 0; i < outside.Length; i++)
            {
                await Open();
                MouseDown(outside[i]);
                await CheckDismissal(i + 1);
            }
            await Open();
            SendPickerKey(field, Key.Escape);
            await CheckDismissal(4);

            await Open();
            var other = new Window { Owner = editor, Width = 160, Height = 80, ShowInTaskbar = false };
            try
            {
                other.Show();
                other.Activate();
                await CheckDismissal(5);
            }
            finally { other.Close(); }

            await Open();
            SendPickerKey(field, Key.Enter);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Equal(original.AddMilliseconds(876), picker.Value);
            Check(!popup.IsOpen && button.IsChecked == false && editor.IsVisible);
        }
        finally { editor.Close(); }
    }

    private static Task ScheduleWheelLayout()
    {
        var language = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var locale in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            {
                LocalizationService.Current.ApplyLanguage(locale);
                var picker = new ScheduleTimePicker { Value = new DateTime(2028, 2, 29, 14, 59, 30, 7) };
                var panel = (FrameworkElement)picker.FindName("PickerPanel");
                var wheels = (Grid)picker.FindName("Wheels");
                foreach (var frequency in Enum.GetValues<ScheduleFrequency>())
                {
                    picker.Frequency = frequency;
                    var columns = wheels.Children.OfType<StackPanel>().Where(c => c.Visibility == Visibility.Visible).ToArray();
                    Equal(frequency == ScheduleFrequency.Once ? 7 : frequency == ScheduleFrequency.Hourly ? 3 : 4, columns.Length);
                    foreach (var dpi in new[] { 96, 120, 144 })
                    {
                        PixelLayout(panel, 400, 284, dpi);
                        Check(Math.Abs(columns.Sum(c => c.ActualWidth) - wheels.ActualWidth) < 1,
                            "Visible time fields must share the full width of the popup.");
                        foreach (var column in columns)
                        {
                            Equal(6, column.Children.OfType<Button>().Count());
                            Equal(1, column.Children.OfType<TextBox>().Count());
                            foreach (var child in column.Children.OfType<FrameworkElement>())
                                PixelCheckInside(child, panel, "schedule wheel " + frequency);
                        }
                        PixelCheckInside((Button)picker.FindName("ApplyButton"), panel, "schedule time confirmation");
                        PixelCheckInside((Button)picker.FindName("NowButton"), panel, "current time");
                        Check(PresentationSource.FromVisual(panel) == null);
                    }
                }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(language); }
        return Task.CompletedTask;
    }
}
