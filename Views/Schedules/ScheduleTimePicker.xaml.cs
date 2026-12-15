using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Views.Schedules;

public partial class ScheduleTimePicker : UserControl
{
    private enum Part { Year, Month, Day, Hour, Minute, Second, Millisecond }

    // Each column renders only the selected value and its six neighbours, even for milliseconds.
    private sealed class Wheel(Part part, int minimum, int maximum, int digits)
    {
        public Part Part { get; } = part;
        public int Maximum { get; set; } = maximum;
        public int Center { get; set; }
        public StackPanel Panel { get; } = new();
        public TextBox Input { get; } = new() { MaxLength = digits, Name = part + "Input" };
        public List<(Button Button, int Offset)> Options { get; } = new();
        public string Format(int number) => number.ToString("D" + digits, CultureInfo.InvariantCulture);
        public bool Valid(out int number) =>
            int.TryParse(Input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number >= minimum && number <= Maximum;

        public int Offset(int distance)
        {
            int count = Maximum - minimum + 1;
            return minimum + ((Center - minimum + distance) % count + count) % count;
        }

        public void Render()
        {
            foreach (var (button, offset) in Options) button.Content = Format(Offset(offset));
        }
    }

    private readonly Wheel[] _wheels =
    [
        new(Part.Year, 1, 9999, 4), new(Part.Month, 1, 12, 2), new(Part.Day, 1, 31, 2),
        new(Part.Hour, 0, 23, 2), new(Part.Minute, 0, 59, 2), new(Part.Second, 0, 59, 2),
        new(Part.Millisecond, 0, 999, 3)
    ];
    private DateTime _value;
    private ScheduleFrequency _frequency = ScheduleFrequency.Once;
    private Window? _owner;
    private bool _loading;

    public ScheduleTimePicker()
    {
        InitializeComponent();
        foreach (var wheel in _wheels) BuildColumn(wheel);
        Value = DateTime.Now;
    }

    public DateTime Value
    {
        get => _value;
        set
        {
            _value = new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, value.Millisecond);
            Refresh();
        }
    }

    public ScheduleFrequency Frequency
    {
        get => _frequency;
        set
        {
            _frequency = value;
            Refresh();
        }
    }

    private void Refresh()
    {
        var first = Frequency switch
        {
            ScheduleFrequency.Once => Part.Year,
            ScheduleFrequency.Hourly => Part.Minute,
            _ => Part.Hour
        };
        foreach (var wheel in _wheels)
        {
            bool visible = wheel.Part >= first;
            wheel.Panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Wheels.ColumnDefinitions[(int)wheel.Part].Width = visible
                ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        PickerButton.Content = Frequency switch
        {
            ScheduleFrequency.Once => Value.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            ScheduleFrequency.Hourly => LocalizationService.Current.Format("ScheduleListHourly",
                Value.Minute, Value.Second, Value.Millisecond),
            _ => Value.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)
        };
        LoadDraft(Value);
    }

    private void BuildColumn(Wheel wheel)
    {
        var labelKey = wheel.Part switch
        {
            Part.Year or Part.Month or Part.Day => $"SchedulePicker{wheel.Part}",
            Part.Millisecond => "ScheduleEditorMs",
            _ => $"ScheduleEditor{wheel.Part}"
        };
        var header = new TextBlock
        {
            Text = LocalizationService.Current.GetString(labelKey), Height = 24, Padding = new Thickness(0, 4, 0, 0),
            TextAlignment = TextAlignment.Center, Foreground = (Brush)FindResource("PrimaryBrush"),
            Background = (Brush)FindResource("CardBrush")
        };
        wheel.Panel.Children.Add(header);
        var input = wheel.Input;
        AutomationProperties.SetName(input, header.Text);
        RegisterName(input.Name, input);
        input.Style = (Style)FindResource("WheelInput");
        input.TextChanged += (_, _) => OnTyped(wheel);
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        input.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // The first field is already focused on opening. Keep its selection for direct replacement.
            if (input.IsKeyboardFocusWithin && input.SelectionLength != input.Text.Length) return;
            input.Focus();
            input.SelectAll();
            e.Handled = true;
        };
        input.LostKeyboardFocus += (_, _) =>
        {
            if (wheel.Valid(out int number)) input.Text = wheel.Format(number);
        };
        for (int offset = -3; offset <= 3; offset++)
        {
            if (offset == 0)
            {
                wheel.Panel.Children.Add(input);
                continue;
            }
            int step = offset;
            var button = new Button { Style = (Style)FindResource("WheelOption") };
            button.Click += (_, _) => Step(wheel, step);
            wheel.Options.Add((button, step));
            wheel.Panel.Children.Add(button);
        }
        wheel.Panel.PreviewMouseWheel += (_, e) =>
        {
            Step(wheel, -Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta / Mouse.MouseWheelDeltaForOneLine)));
            e.Handled = true;
        };
        Wheels.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(wheel.Panel, (int)wheel.Part);
        Wheels.Children.Add(wheel.Panel);
    }

    private void LoadDraft(DateTime time)
    {
        _loading = true;
        int[] parts = [time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second, time.Millisecond];
        _wheels[(int)Part.Day].Maximum = DateTime.DaysInMonth(time.Year, time.Month);
        foreach (var wheel in _wheels)
        {
            wheel.Center = parts[(int)wheel.Part];
            wheel.Input.Text = wheel.Format(wheel.Center);
            wheel.Render();
        }
        _loading = false;
        ValidateDraft();
    }

    private void OnTyped(Wheel wheel)
    {
        if (_loading) return;
        if (wheel.Valid(out int value))
        {
            wheel.Center = value;
            wheel.Render();
            // A partially typed year must not change February 29 to February 28.
            if (wheel.Part == Part.Month || wheel.Part == Part.Year && wheel.Input.Text.Length == wheel.Input.MaxLength)
                UpdateDayLimit();
        }
        ValidateDraft();
    }

    private void UpdateDayLimit()
    {
        var day = _wheels[(int)Part.Day];
        if (!_wheels[(int)Part.Year].Valid(out int year) || !_wheels[(int)Part.Month].Valid(out int month)) return;
        var wasValid = day.Valid(out int previous);
        day.Maximum = DateTime.DaysInMonth(year, month);
        if (wasValid && previous > day.Maximum) day.Input.Text = day.Format(day.Maximum);
        if (day.Valid(out int number)) day.Center = number;
        day.Render();
    }

    private bool ValidateDraft()
    {
        bool valid = true;
        foreach (var wheel in _wheels)
        {
            bool correct = wheel.Valid(out _);
            wheel.Input.Background = (Brush)FindResource(correct ? "PrimaryDarkBrush" : "DangerBrush");
            valid &= correct;
        }
        InvalidNotice.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        ApplyButton.IsEnabled = valid;
        return valid;
    }

    private static void Step(Wheel wheel, int distance)
    {
        wheel.Input.Text = wheel.Format(wheel.Offset(distance));
        wheel.Input.Focus();
        wheel.Input.SelectAll();
    }

    private void OnOpened(object sender, EventArgs e)
    {
        _owner = Window.GetWindow(this);
        if (_owner != null)
        {
            _owner.Deactivated += OnOwnerDeactivated;
            _owner.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OnOwnerMouseDown), handledEventsToo: true);
        }
        LoadDraft(Value);
        _wheels.First(w => w.Panel.Visibility == Visibility.Visible).Input.Focus();
    }

    private void OnOwnerDeactivated(object? sender, EventArgs e) => PickerButton.IsChecked = false;

    private void OnOwnerMouseDown(object sender, MouseButtonEventArgs e)
    {
        // If a child control took capture, the next click can reach the editor directly.
        // The popup has its own presentation source, even when events reach its owner.
        if (!PickerPopup.IsOpen || e.OriginalSource is not DependencyObject target ||
            PresentationSource.FromDependencyObject(target) != PresentationSource.FromVisual(this)) return;

        e.Handled = true;
        PickerButton.IsChecked = false;
    }

    private void OnClosed(object sender, EventArgs e)
    {
        if (_owner != null)
        {
            _owner.Deactivated -= OnOwnerDeactivated;
            _owner.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OnOwnerMouseDown));
            _owner = null;
        }
        // Only Apply changes Value. Outside clicks and focus changes leave the original time intact.
        PickerButton.IsChecked = false;
        LoadDraft(Value);
    }

    private void OnNow(object sender, RoutedEventArgs e) => LoadDraft(DateTime.Now);

    private void OnApply(object sender, RoutedEventArgs e)
    {
        UpdateDayLimit();
        if (!ValidateDraft()) return;
        int Read(Part part) => _wheels[(int)part].Center;
        Value = new DateTime(Read(Part.Year), Read(Part.Month), Read(Part.Day),
            Read(Part.Hour), Read(Part.Minute), Read(Part.Second), Read(Part.Millisecond));
        PickerButton.IsChecked = false;
        PickerButton.Focus();
    }

    private void OnButtonKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.F4 or Key.Enter)) return;
        e.Handled = true;
        PickerButton.IsChecked = true;
    }

    private void OnPanelKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PickerButton.IsChecked = false;
            PickerButton.Focus();
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnApply(sender, e);
            return;
        }
        var index = Array.FindIndex(_wheels, w => w.Input == e.OriginalSource);
        if (index < 0 || e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Up:
            case Key.Down:
                Step(_wheels[index], e.Key == Key.Up ? -1 : 1);
                break;
            case Key.Left:
            case Key.Right:
                int next = index + (e.Key == Key.Left ? -1 : 1);
                if (next < 0 || next >= _wheels.Length || _wheels[next].Panel.Visibility != Visibility.Visible) return;
                _wheels[next].Input.Focus();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
