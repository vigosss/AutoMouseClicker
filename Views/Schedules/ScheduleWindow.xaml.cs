using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.Shared;

namespace Ming_AutoClicker.Views.Schedules;

public partial class ScheduleWindow : Window
{
    private readonly ObservableCollection<MacroProfile> _macros;
    private readonly ObservableCollection<RecordingItemViewModel> _recordings;
    private readonly ScheduleService _service;
    private static LocalizationService Strings => LocalizationService.Current;
    public bool IsEditing { get; private set; }

    public ScheduleWindow(MainViewModel owner, ScheduleService service)
        : this(owner.Macros, owner.RecordingPageViewModel.Recordings, service) { }

    public ScheduleWindow(ObservableCollection<MacroProfile> macros,
        ObservableCollection<RecordingItemViewModel> recordings, ScheduleService service)
    {
        _macros = macros;
        _recordings = recordings;
        _service = service;
        InitializeComponent();
        _service.Changed += Refresh;
        _macros.CollectionChanged += TargetsChanged;
        _recordings.CollectionChanged += TargetsChanged;
        Strings.LanguageChanged += OnLanguageChanged;
        Refresh();
    }

    protected override void OnClosed(EventArgs e)
    {
        _service.Changed -= Refresh;
        _macros.CollectionChanged -= TargetsChanged;
        _recordings.CollectionChanged -= TargetsChanged;
        Strings.LanguageChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Refresh();
    private void TargetsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private sealed record Row(ScheduledTask Task, string Kind, object Target, bool HasTarget,
        string Frequency, string TimeText, string State, string ResultText, Brush ResultBrush)
    {
        public bool IsEnabled => HasTarget && Task.Enabled;
        public bool ShowDetails => Task.LastResultKind is ScheduleResultKind.Skipped or ScheduleResultKind.Failed
            && !string.IsNullOrWhiteSpace(Detail);

        public string Detail
        {
            get
            {
                // The saved message can already begin with the same heading as the tooltip.
                var message = Task.LastResult ?? string.Empty;
                if (ResultText.Length == 0 || !message.StartsWith(ResultText, StringComparison.Ordinal))
                    return message;
                var remainder = message[ResultText.Length..].TrimStart();
                if (remainder.Length == 0) return string.Empty;
                return remainder[0] is '，' or '：' or ':' or '—' ? remainder[1..].TrimStart() : message;
            }
        }
    }

    private static string WeeklyTime(ScheduledTask task)
    {
        var days = task.GetWeekdays();
        var format = CultureInfo.CurrentUICulture.DateTimeFormat;
        var names = days.Select(format.GetAbbreviatedDayName).ToArray();
        bool consecutive = days.Length > 2 && days.Skip(1).Select((day, i) =>
            (int)day == ((int)days[i] + 1) % 7).All(match => match);
        var labels = consecutive ? $"{names[0]}–{names[^1]}" :
            string.Join(Strings.EffectiveLanguage == AppLanguage.SimplifiedChinese ? "、" : ", ", names);
        return task.LocalTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + labels;
    }

    private Row ToRow(ScheduledTask task)
    {
        var macro = task.Target == ScheduleTarget.Macro;
        // Bind Target.Name directly so a recording renamed while this window is open updates in place.
        object? target = macro ? _macros.FirstOrDefault(m => m.Id == task.TargetId)
                               : _recordings.FirstOrDefault(r => r.Id == task.TargetId);
        var time = task.LocalTime;
        var timeText = task.Frequency switch
        {
            ScheduleFrequency.Hourly => Strings.Format("ScheduleListHourly", time.Minute, time.Second, time.Millisecond),
            ScheduleFrequency.Daily => time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            ScheduleFrequency.Weekly => WeeklyTime(task),
            _ => time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
        };
        var state = target == null ? "ScheduleListMissing" : task.Enabled ? "ScheduleEditorEnabled" : "ScheduleEditorDisabled";
        var (label, brush) = task.LastResultKind switch
        {
            ScheduleResultKind.Completed => ("StatusCompleted", "SuccessBrush"),
            ScheduleResultKind.Stopped => ("StatusStopped", "TextSecondaryBrush"),
            ScheduleResultKind.Skipped => ("ScheduleResultSkipped", "WarningBrush"),
            ScheduleResultKind.Failed => ("ScheduleResultFailed", "DangerBrush"),
            _ => (null, "TextSecondaryBrush")
        };
        return new(task, Strings.GetString(macro ? "ScheduleEditorMacro" : "ScheduleEditorRecording"),
            target ?? new { Name = Strings.GetString("ScheduleListMissing") }, target != null,
            Strings.GetString($"ScheduleEditor{task.Frequency}"), timeText, Strings.GetString(state),
            label == null || target == null ? string.Empty : Strings.GetString(label), (Brush)FindResource(brush));
    }

    private void Refresh()
    {
        var selected = (TaskGrid.SelectedItem as Row)?.Task.Id;
        DisableAll.IsChecked = _service.AllDisabled;
        var rows = _service.Tasks.Select(ToRow).ToList();
        TaskGrid.ItemsSource = rows;
        TaskGrid.SelectedItem = rows.FirstOrDefault(r => r.Task.Id == selected);
        EmptyNotice.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDisableAll(object sender, RoutedEventArgs e) =>
        TryChange(() => _service.SetAllDisabled(DisableAll.IsChecked == true));

    private void OnToggleTask(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: Row row }) return;
        var task = row.Task;
        if (!task.Enabled && task.Frequency == ScheduleFrequency.Once && task.LocalTime <= DateTime.Now)
        {
            Edit(task with { Enabled = true });
            Refresh();
            return;
        }
        TryChange(() => _service.Save(task with { Enabled = !task.Enabled }));
    }

    private void OnCreate(object sender, RoutedEventArgs e) => Edit(null);
    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row }) Edit(row.Task);
    }

    private void Edit(ScheduledTask? task)
    {
        IsEditing = true;
        try
        {
            new ScheduleEditorWindow(_macros, _recordings, task, _service) { Owner = this, SaveTask = SaveEditedTask }
                .ShowDialog();
        }
        finally { IsEditing = false; }
    }

    private void SaveEditedTask(ScheduledTask draft)
    {
        // The scheduler may have skipped an occurrence while the editor was open.
        var latest = _service.Tasks.FirstOrDefault(t => t.Id == draft.Id);
        if (latest != null && latest.Target == draft.Target && latest.TargetId == draft.TargetId)
            draft = draft with { LastResult = latest.LastResult, LastResultKind = latest.LastResultKind };
        _service.Save(draft);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row }) return;
        var dialog = new DialogWindow(Strings.Format("ScheduleListDeletePrompt", row.Task.Name),
            Title, DialogType.Question, DialogButtons.YesNo) { Owner = this };
        IsEditing = true;
        try
        {
            dialog.ShowDialog();
            if (dialog.DialogResultValue == true) TryChange(() => _service.Delete(row.Task.Id));
        }
        finally { IsEditing = false; }
    }

    private void TryChange(Action change)
    {
        try { change(); }
        catch (Exception ex)
        {
            Refresh();
            Dialog.ShowError(Strings.Format("ScheduleListSaveFailed", ex.Message), Title);
        }
    }
}
