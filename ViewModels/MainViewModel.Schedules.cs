using System.Collections.Specialized;
using System.IO;
using System.Windows;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels;

public partial class MainViewModel
{
    private bool _schedulesStarted;
    private Func<bool>? _isEditing;
    private Func<bool> _desktopAvailable = Win32Api.IsInputDesktopAvailable;
    private CancellationTokenSource? _schedulePreparation;
    private TaskCompletionSource<MacroExecutionEventArgs>? _scheduledMacroResult;

    public ScheduleService Schedules { get; }

    public string NextScheduleText
    {
        get
        {
            if (Schedules.AllDisabled) return ScheduleText("ScheduleAllPaused");
            var next = Schedules.Tasks.Where(task => task.Enabled && HasTarget(task))
                .Select(Schedules.NextRun).Min();
            if (next is not DateTime time) return string.Empty;
            var format = time.Millisecond == 0 ? "MM-dd HH:mm:ss" : "MM-dd HH:mm:ss.fff";
            return LocalizationService.Current.Format("ScheduleNextTime", time.ToString(format));
        }
    }

    private static string ScheduleText(string key) => LocalizationService.Current.GetString(key);

    private bool HasTarget(ScheduledTask task) => task.Target == ScheduleTarget.Macro
        ? Macros.Any(m => m.Id == task.TargetId)
        : RecordingPageViewModel.Recordings.Any(r => r.Id == task.TargetId);

    private ScheduleService CreateSchedules()
    {
        var service = new ScheduleService(Path.Combine(_storageService.DataDirectory, "Schedules", "tasks.json"))
        {
            ExecuteAsync = ExecuteScheduledAsync,
            ConflictResult = () => ScheduleText("ScheduleSkipConflict"),
            ExpiredResult = () => ScheduleText("ScheduleSkipMissed")
        };
        service.Changed += OnSchedulesChanged;
        service.Error += OnScheduleError;
        Macros.CollectionChanged += OnScheduleTargetsChanged;
        RecordingPageViewModel.Recordings.CollectionChanged += OnScheduleTargetsChanged;
        return service;
    }

    // Start after the window, hotkeys and both target libraries are ready.
    public void StartSchedules(Func<bool> isEditing, Func<bool>? desktopAvailable = null)
    {
        _isEditing = isEditing;
        _desktopAvailable = desktopAvailable ?? Win32Api.IsInputDesktopAvailable;
        _schedulesStarted = true;
        Schedules.Start();
    }

    private void OnSchedulesChanged() => OnPropertyChanged(nameof(NextScheduleText));
    private void OnScheduleTargetsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnSchedulesChanged();
    private void OnScheduleError(string error) =>
        StatusMessage = LocalizationService.Current.Format("ScheduleStorageError", error);

    private void DisposeSchedules()
    {
        _schedulesStarted = false;
        _isEditing = null;
        Schedules.Changed -= OnSchedulesChanged;
        Schedules.Error -= OnScheduleError;
        Macros.CollectionChanged -= OnScheduleTargetsChanged;
        RecordingPageViewModel.Recordings.CollectionChanged -= OnScheduleTargetsChanged;
        Schedules.Dispose();
        _schedulePreparation?.Cancel();
        _scheduledMacroResult?.TrySetCanceled();
    }

    private static ScheduleResult Skipped(string reason) => new(ScheduleResultKind.Skipped, ScheduleText(reason));
    private static ScheduleResult ScheduleFailure(string error) =>
        new(ScheduleResultKind.Failed, LocalizationService.Current.Format("ScheduleRunError", error));

    private ScheduleResult? ScheduleBlockReason()
    {
        if (RecordingPageViewModel.IsRecording) return Skipped("ScheduleSkipRecording");
        if (_exitPending || IsAnyAutomationActive || _targetSwitchGate.CurrentCount == 0)
            return Skipped("ScheduleSkipBusy");
        if (_editorSession != null || AutoClickViewModel.IsEditingOptions || _isEditing?.Invoke() == true)
            return Skipped("ScheduleSkipEditing");
        if (!_desktopAvailable()) return Skipped("ScheduleSkipDesktop");
        return null;
    }

    private static async Task WaitForTriggerAsync(DateTime due, CancellationToken cancellation)
    {
        // The service only calls us during the short preparation window. A backwards
        // clock jump must not hold the application in preparation indefinitely.
        while (due - DateTime.Now is var remaining && remaining > TimeSpan.Zero)
        {
            if (remaining > TimeSpan.FromSeconds(1)) break;
            await Task.Delay(Math.Max(1, (int)remaining.TotalMilliseconds), cancellation);
        }
        cancellation.ThrowIfCancellationRequested();
    }

    private async Task<ScheduleResult> ExecuteScheduledAsync(ScheduledTask task, DateTime due, CancellationToken token)
    {
        // A manual run has priority. Never use SwitchToTargetAsync here: it stops the current session.
        if (_schedulePreparation != null || ScheduleBlockReason() != null)
            await WaitForTriggerAsync(due, token);
        if (_schedulePreparation != null) return Skipped("ScheduleSkipBusy");
        if (ScheduleBlockReason() is { } blocked) return blocked;

        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _schedulePreparation = preparation;
        var window = Application.Current?.MainWindow;
        WindowState? previousState = null;
        try
        {
            var macro = task.Target == ScheduleTarget.Macro
                ? Macros.FirstOrDefault(m => m.Id == task.TargetId) : null;
            var item = task.Target == ScheduleTarget.Recording
                ? RecordingPageViewModel.Recordings.FirstOrDefault(r => r.Id == task.TargetId) : null;
            if (macro == null && item == null) return Skipped("ScheduleSkipInvalid");
            MacroExecutionPlan? plan = null;
            if (macro != null && !MacroExecutionPlan.TryCreate(macro, Macros, _hotkeyService.GetRegisteredHotkeys(),
                    GetHotkeyTargetDescription, out plan, out var error, SavedRecordings))
                return ScheduleFailure(error);
            var recording = item?.Model.DeepClone();
            if (recording?.ActionCount == 0) return Skipped("ScheduleSkipInvalid");
            if (recording != null && RecordingPageViewModel.DisplayChanged(recording))
                return Skipped("ScheduleSkipDisplay");

            // Hide the application and its owned task list before the target time.
            // Do not activate or restore a window that was already in the tray.
            if (window is { IsVisible: true } && window.WindowState != WindowState.Minimized)
            {
                previousState = window.WindowState;
                window.WindowState = WindowState.Minimized;
                await Task.Delay(200, preparation.Token);
            }
            await WaitForTriggerAsync(due, preparation.Token);
            var late = DateTime.Now - due;
            if (late < TimeSpan.Zero || late > TimeSpan.FromSeconds(1)) return Skipped("ScheduleSkipMissed");
            if (ScheduleBlockReason() is { } reason) return reason;
            if (window is { IsVisible: true } && window.WindowState != WindowState.Minimized)
                return Skipped("ScheduleSkipBusy");
            _schedulePreparation = null;

            if (macro != null && plan != null)
            {
                if (!Macros.Contains(macro)) return Skipped("ScheduleSkipInvalid");
                CurrentTabIndex = 1;
                SelectedMacro = macro;
                return await RunScheduledMacroAsync(macro, plan);
            }

            var page = RecordingPageViewModel;
            if (item == null || recording == null || !page.Recordings.Contains(item))
                return Skipped("ScheduleSkipInvalid");
            if (RecordingPageViewModel.DisplayChanged(recording)) return Skipped("ScheduleSkipDisplay");
            CurrentTabIndex = 2;
            page.SelectedRecording = item;
            await page.PlayScheduledAsync(recording, task.Playback);
            return page.LastResult switch
            {
                RecordingSessionResult.Completed => new(ScheduleResultKind.Completed, page.StatusLabel),
                RecordingSessionResult.Stopped => new(ScheduleResultKind.Stopped, page.StatusLabel),
                _ => new(ScheduleResultKind.Failed, page.ErrorMessage ?? page.StatusLabel)
            };
        }
        catch (OperationCanceledException) { return new(ScheduleResultKind.Stopped, ScheduleText("StatusStopped")); }
        catch (Exception ex) { return ScheduleFailure(ex.Message); }
        finally
        {
            if (ReferenceEquals(_schedulePreparation, preparation)) _schedulePreparation = null;
            if (!_exitPending && previousState.HasValue &&
                window is { IsVisible: true, WindowState: WindowState.Minimized } && !IsAnyAutomationActive)
                window.WindowState = previousState.Value;
        }
    }

    private async Task<ScheduleResult> RunScheduledMacroAsync(MacroProfile macro, MacroExecutionPlan plan)
    {
        var result = new TaskCompletionSource<MacroExecutionEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        _scheduledMacroResult = result;
        _runningMacro = macro;
        SetMacroPhase(MacroPhase.Preparing);
        var started = false;
        try
        {
            started = LaunchMacro(macro, plan);
            if (!started) return new(ScheduleResultKind.Failed, ScheduleText("StatusStartFailed"));
            var outcome = await result.Task;
            if (outcome.WasCancelled) return new(ScheduleResultKind.Stopped, ScheduleText("StatusStopped"));
            return outcome.Success ? new(ScheduleResultKind.Completed, ScheduleText("StatusCompleted"))
                : ScheduleFailure(outcome.Message);
        }
        finally
        {
            if (!started) FinishMacroSession();
            if (ReferenceEquals(_scheduledMacroResult, result)) _scheduledMacroResult = null;
        }
    }
}
