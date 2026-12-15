using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Views.Schedules;

public partial class ScheduleEditorWindow : Window
{
    private readonly IEnumerable<MacroProfile> _macros;
    private readonly IEnumerable<RecordingItemViewModel> _recordings;
    private readonly ScheduledTask _draft;
    private bool _hasValidationError;
    private static LocalizationService Strings => LocalizationService.Current;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    internal Action<ScheduledTask>? SaveTask { get; init; }

    public ScheduleEditorWindow(IEnumerable<MacroProfile> macros, IEnumerable<RecordingItemViewModel> recordings,
        ScheduledTask? task = null, ScheduleService? service = null)
    {
        _macros = macros;
        _recordings = recordings;
        var now = DateTime.Now;
        _draft = task ?? new ScheduledTask
        {
            Name = Strings.Format("ScheduleEditorDefaultName", now.ToString("HHmmssff", Invariant)),
            Frequency = ScheduleFrequency.Once,
            LocalTime = now.Date.AddHours(now.Hour).AddMinutes(now.Minute + 5)
        };
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Title = Strings.GetString(task == null ? "ScheduleEditorCreate" : "ScheduleEditorEdit");
        NameInput.Text = _draft.Name;
        (_draft.Target == ScheduleTarget.Macro ? MacroChoice : RecordingChoice).IsChecked = true;
        (_draft.Enabled ? EnabledChoice : DisabledChoice).IsChecked = true;
        TimePicker.Value = _draft.LocalTime;
        PopulateWeekdays(_draft.GetWeekdays());
        var frequency = _draft.Frequency switch
        {
            ScheduleFrequency.Hourly => HourlyChoice,
            ScheduleFrequency.Daily => DailyChoice,
            ScheduleFrequency.Weekly => WeeklyChoice,
            _ => OnceChoice
        };
        frequency.IsChecked = true;
        var playback = _draft.Playback;
        SpeedInput.Value = playback.SpeedFactor;
        LoopInput.Text = Math.Max(1, playback.LoopCount).ToString(Invariant);
        InfiniteChoice.IsChecked = playback.LoopCount == -1;
        IntervalInput.Text = playback.LoopInterval.ToString(Invariant);
        PlaybackSettings.IsExpanded = playback.SpeedFactor != 1 || playback.LoopCount != 1 || playback.LoopInterval != 0;
        if (service != null)
        {
            void RefreshSkipNotice()
            {
                if (_hasValidationError) return;
                ValidationText.Visibility = !service.AllDisabled && service.Tasks.Any(t => t.Enabled && t.Id != _draft.Id)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            service.Changed += RefreshSkipNotice;
            Closed += (_, _) => service.Changed -= RefreshSkipNotice;
            RefreshSkipNotice();
        }
        Loaded += (_, _) => { NameInput.Focus(); NameInput.SelectAll(); };
    }

    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private void OnTargetChanged(object sender, RoutedEventArgs e)
    {
        bool macro = sender == MacroChoice;
        TargetBox.ItemsSource = macro
            ? _macros.Select(item => new Choice(item.Id, item.Name)).ToArray()
            : _recordings.Select(item => new Choice(item.Id, item.Name)).ToArray();
        TargetBox.SelectedValue = macro == (_draft.Target == ScheduleTarget.Macro) ? _draft.TargetId : null;
        PlaybackSettings.Visibility = macro ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PopulateWeekdays(DayOfWeek[] selected)
    {
        var format = CultureInfo.CurrentUICulture.DateTimeFormat;
        for (int index = 0; index < 7; index++)
        {
            var day = (DayOfWeek)((index + 1) % 7);
            var button = new ToggleButton
            {
                Tag = day,
                Content = Strings.EffectiveLanguage == AppLanguage.SimplifiedChinese
                    ? format.GetShortestDayName(day) : format.GetAbbreviatedDayName(day),
                ToolTip = format.GetDayName(day),
                Style = (Style)FindResource("WeekdayButton"),
                Margin = new Thickness(index == 0 ? 0 : 3, 0, index == 6 ? 0 : 3, 0),
                IsChecked = selected.Contains(day)
            };
            AutomationProperties.SetName(button, format.GetDayName(day));
            WeekdaysPanel.Children.Add(button);
        }
    }

    private void OnFrequencyChanged(object sender, RoutedEventArgs e)
    {
        TimePicker.Frequency = sender == HourlyChoice ? ScheduleFrequency.Hourly
            : sender == DailyChoice ? ScheduleFrequency.Daily
            : sender == WeeklyChoice ? ScheduleFrequency.Weekly : ScheduleFrequency.Once;
        WeekdaysPanel.Visibility = sender == WeeklyChoice ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInfiniteChanged(object sender, RoutedEventArgs e) => LoopInput.IsEnabled = InfiniteChoice.IsChecked != true;

    private static bool Number(TextBox field, int min, int max, out int number) =>
        int.TryParse(field.Text.Trim(), NumberStyles.None, Invariant, out number) && number >= min && number <= max;

    public bool TryGetTask(out ScheduledTask task, out string error)
    {
        task = _draft;
        var name = NameInput.Text.Trim();
        error = Strings.GetString("ScheduleEditorNameRequired");
        if (name.Length == 0) return false;
        error = Strings.GetString("ScheduleEditorSelect");
        if (TargetBox.SelectedItem is not Choice choice) return false;

        var frequency = TimePicker.Frequency;
        var time = TimePicker.Value;
        DayOfWeek[]? weekdays = null;
        if (frequency == ScheduleFrequency.Weekly)
        {
            weekdays = WeekdaysPanel.Children.OfType<ToggleButton>()
                .Where(button => button.IsChecked == true).Select(button => (DayOfWeek)button.Tag).ToArray();
            error = Strings.GetString("ScheduleEditorChooseDay");
            if (weekdays.Length == 0) return false;
            // Older versions derive the weekday solely from the date.
            var today = DateTime.Today;
            time = today.AddDays((int)weekdays[0] - (int)today.DayOfWeek) + time.TimeOfDay;
        }
        else if (frequency == ScheduleFrequency.Hourly) time = time.AddHours(-time.Hour);
        bool enabled = EnabledChoice.IsChecked == true;
        error = Strings.GetString("ScheduleEditorExpired");
        if (enabled && frequency == ScheduleFrequency.Once && time <= DateTime.Now) return false;

        var target = MacroChoice.IsChecked == true ? ScheduleTarget.Macro : ScheduleTarget.Recording;
        var playback = new PlaybackOptions();
        if (target == ScheduleTarget.Recording)
        {
            int loops = -1;
            error = Strings.GetString("PlaybackInvalidLoopCount");
            if (InfiniteChoice.IsChecked != true && !Number(LoopInput, 1, int.MaxValue, out loops)) return false;
            error = Strings.GetString("PlaybackInvalidInterval");
            if (!Number(IntervalInput, 0, int.MaxValue, out int interval)) return false;
            playback.SpeedFactor = Math.Round(SpeedInput.Value, 1);
            playback.LoopCount = loops;
            playback.LoopInterval = interval;
        }
        error = string.Empty;
        bool sameTarget = target == _draft.Target && choice.Id == _draft.TargetId;
        task = _draft with
        {
            Name = name, Target = target, TargetId = choice.Id, Frequency = frequency,
            LocalTime = time, Weekdays = weekdays, Enabled = enabled, Playback = playback,
            LastResult = sameTarget ? _draft.LastResult : string.Empty,
            LastResultKind = sameTarget ? _draft.LastResultKind : ScheduleResultKind.None
        };
        return true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (TryGetTask(out var task, out var error))
        {
            try
            {
                SaveTask?.Invoke(task);
                DialogResult = true;
                return;
            }
            catch (Exception ex) { error = Strings.Format("ScheduleListSaveFailed", ex.Message); }
        }
        else if (error == Strings.GetString("PlaybackInvalidLoopCount") || error == Strings.GetString("PlaybackInvalidInterval"))
        {
            PlaybackSettings.IsExpanded = true;
        }
        _hasValidationError = true;
        ValidationText.Visibility = Visibility.Visible;
        ValidationText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        ValidationText.Text = error;
    }
}
