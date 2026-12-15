using System.IO;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddScheduledExecutionTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("A scheduled macro follows its ID, runs once and can be stopped while preparing", ScheduledMacroLifecycle));
        tests.Add(("Scheduled playback uses independent options and never starts capture or interrupts a session", ScheduledPlaybackLifecycle));
        tests.Add(("Modal editing, a locked desktop and layout changes skip unattended input", ScheduledExecutionBlocked));
        tests.Add(("Scheduled macro and playback results distinguish user stops from failures", ScheduledStopsAndFailures));
        tests.Add(("Recording, clicking and editor sessions exclude competing starts", ExclusiveAutomationSessions));
        tests.Add(("Scheduled macro can play a linked recording and fails closed after deletion", ScheduledTreePlayback));
    }

    private sealed class ScheduledApp : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Ming-Scheduled-");
        private readonly ScreenCaptureService _screenshots;
        private readonly ImageMatchService _matching;
        private readonly MacroExecutor _executor;
        private readonly HotkeyService _hotkeys;
        public FakeInputSender Sender { get; } = new();
        public MainViewModel Vm { get; }
        public bool Editing, Locked;
        public ScheduledTask Macro { get; }
        public ScheduledTask Playback { get; }

        public ScheduledApp(HotkeyService? hotkeys = null, AppSettings? settings = null)
        {
            _hotkeys = hotkeys ?? new HotkeyService();
            var storage = new MacroStorageService(_directory.FullName);
            var macro = new MacroProfile { Name = "Test", Actions = [new KeyPressAction { VirtualKey = 'M' }] };
            storage.Save(macro);
            var recordings = new RecordingStorageService(Path.Combine(_directory.FullName, "recordings.json"));
            var recording = new Recording { Name = "Replay",
                Actions = [PlaybackKey(RecordedActionType.KeyDown), PlaybackKey(RecordedActionType.KeyUp)] };
            recordings.Save(recording);
            Macro = new() { Name = "Test macro", TargetId = macro.Id, Frequency = ScheduleFrequency.Once };
            Playback = new() { Name = "Replay test", TargetId = recording.Id, Target = ScheduleTarget.Recording,
                Playback = new() { SpeedFactor = 3, LoopCount = 2, LoopInterval = 10 } };
            _screenshots = new ScreenCaptureService(Path.Combine(_directory.FullName, "screenshots"));
            _matching = new ImageMatchService(_screenshots);
            _executor = new MacroExecutor(_matching, _screenshots, new MacroInputService(Sender));
            Vm = new MainViewModel(storage, _screenshots, _matching, _executor, _hotkeys,
                new AppSettingsService(), settings ?? new AppSettings(), new AutoClickService(Sender, cursor: () => (10, 10)), recordings,
                new RecordingTestCapture(), CreateTestPlayback(Sender));
            Vm.StartSchedules(() => Editing, () => !Locked);
        }

        public Task<ScheduleResult> Run(ScheduledTask task, int delay = 0) =>
            Vm.Schedules.ExecuteAsync!(task, DateTime.Now.AddMilliseconds(delay), CancellationToken.None);

        public void Dispose()
        {
            Vm.Dispose();
            _executor.Dispose();
            _hotkeys.Dispose();
            _matching.Dispose();
            _screenshots.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private static void CheckScheduleResult(ScheduleResultKind kind, string key, ScheduleResult actual) =>
        Equal(new ScheduleResult(kind, LocalizationService.Current.GetString(key)), actual);

    private static async Task ExclusiveAutomationSessions()
    {
        using var app = new ScheduledApp();
        var vm = app.Vm;
        var page = vm.RecordingPageViewModel;
        vm.AutoClickViewModel.IsEditingOptions = true;
        vm.ToggleExecution();
        Check(!vm.AutoClickViewModel.IsRunning && !vm.StartMacroCommand.CanExecute(null));
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipEditing", await app.Run(app.Macro));
        Check(app.Sender.Batches.Count == 0);
        vm.AutoClickViewModel.IsEditingOptions = false;
        page.Toggle();
        Check(page.IsRecording);
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipRecording", await app.Run(app.Macro));
        vm.AutoClickViewModel.Toggle();
        Check(!vm.AutoClickViewModel.IsRunning && !vm.StartMacroCommand.CanExecute(null));
        vm.ToggleExecution();
        Check(page.IsIdle);
        Equal(0, app.Sender.Batches.Count);

        vm.AutoClickViewModel.Toggle();
        Check(vm.AutoClickViewModel.IsRunning);
        page.Toggle();
        Check(page.IsIdle && !vm.StartMacroCommand.CanExecute(null));
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipBusy", await app.Run(app.Playback));
        vm.ToggleExecution();
        await vm.AutoClickViewModel.StopAsync();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        Check(!vm.AutoClickViewModel.IsRunning);

        MacroProfile? opened = null;
        vm.EditRequested += (_, macro) => opened = macro;
        vm.CreateMacroCommand.Execute(null);
        Check(opened != null && opened == vm.SelectedMacro && opened.Actions.Count == 0);
        using var editor = new EditorFixture(opened!);
        vm.AttachEditor(editor.ViewModel);
        try
        {
            CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipEditing", await app.Run(app.Macro));
            var draft = opened!.DeepClone();
            draft.Actions.Add(new WaitAction { WaitSeconds = 25 });
            var session = editor.ViewModel.Session;
            using var capture = new ScreenCaptureService();
            using var images = new ImageMatchService(capture);
            session.CreateExecutor = () => new MacroExecutor(images, capture, new MacroInputService(app.Sender));
            var run = session.RunAsync(draft, false);
            Check(session.IsRunning);
            vm.AutoClickViewModel.Toggle();
            page.Toggle();
            Check(page.IsIdle && !vm.AutoClickViewModel.IsRunning);
            vm.ToggleExecution();
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(!session.IsRunning && run.IsCanceled);
        }
        finally { vm.DetachEditor(editor.ViewModel); }

        var original = page.Recordings.Single();
        page.SelectedRecording = original;
        page.ConvertToMacroCommand.Execute(null);
        Check(opened != null && opened.Id != app.Macro.TargetId && opened.Actions.Count > 0);
        Check(page.Recordings.Single() == original && vm.Macros.Count == 3);
        vm.LoadMacros();
        Check(vm.Macros.Any(m => m.Id == opened!.Id && m.Actions.Count > 0));
    }

    private static async Task ScheduledTreePlayback()
    {
        using var app = new ScheduledApp();
        var macro = app.Vm.Macros.Single();
        macro.Actions = [new FlowAction { Kind = FlowKind.Playback, RecordingId = app.Playback.TargetId }];
        var result = await app.Run(app.Macro);
        Check(result.Kind == ScheduleResultKind.Completed, result.Detail);
        Equal(2, app.Sender.Batches.Count);
        app.Vm.RecordingPageViewModel.Recordings.Clear();
        result = await app.Run(app.Macro);
        Check(result.Kind == ScheduleResultKind.Failed, result.Detail);
        Equal(2, app.Sender.Batches.Count);
    }

    private static async Task ScheduledMacroLifecycle()
    {
        using var app = new ScheduledApp();
        var vm = app.Vm;
        var cancelled = app.Run(app.Macro, 200);
        vm.ToggleExecution();
        CheckScheduleResult(ScheduleResultKind.Stopped, "StatusStopped", await cancelled);
        Equal(0, app.Sender.Batches.Count);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Schedules.Changed += () =>
        {
            if (vm.Schedules.Tasks.SingleOrDefault() is { Enabled: false, LastResult.Length: > 0 })
                completed.TrySetResult();
        };
        var due = DateTime.Now.AddMilliseconds(500);
        vm.Schedules.Save(app.Macro with { LocalTime = due });
        Check(vm.NextScheduleText.Length > 0);
        vm.Macros[0].Name = "Renamed";
        vm.SelectedMacro = null;
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Check(DateTime.Now >= due);
        Equal(1, vm.CurrentTabIndex);
        Equal(app.Macro.TargetId, vm.SelectedMacro?.Id);
        Equal(LocalizationService.Current.GetString("StatusCompleted"), vm.Schedules.Tasks.Single().LastResult);
        Equal(ScheduleResultKind.Completed, vm.Schedules.Tasks.Single().LastResultKind);
        Equal(string.Empty, vm.NextScheduleText);
        Equal(1, app.Sender.Batches.Count);
        Check(!vm.IsMacroSessionActive);
        vm.LoadMacros();
        Equal(1, vm.Macros.Count);
    }

    private static async Task ScheduledPlaybackLifecycle()
    {
        using var app = new ScheduledApp();
        var vm = app.Vm;
        var page = vm.RecordingPageViewModel;
        page.SpeedFactor = 0.5;
        page.LoopCountText = "bad";
        Check(page.SelectedRecording == null);
        var playback = app.Run(app.Playback);
        Check(page.IsPlaying && !page.IsRecording);
        Equal(2, vm.CurrentTabIndex);
        Equal(3d, page.SpeedFactor);
        Equal(2, page.LoopCount);
        Equal(10, page.LoopInterval);
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipBusy", await app.Run(app.Macro));
        CheckScheduleResult(ScheduleResultKind.Completed, "PlaybackStatusCompleted", await playback);
        Equal(4, app.Sender.Batches.Count);
        Equal("bad", page.LoopCountText);
        Equal(.5, page.SpeedFactor);
        page.Recordings.Clear();
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipInvalid", await app.Run(app.Playback));
        Check(page.IsIdle && !page.IsRecording);
    }

    private static async Task ScheduledExecutionBlocked()
    {
        using var app = new ScheduledApp();
        app.Editing = true;
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipEditing", await app.Run(app.Macro));
        app.Editing = false;
        app.Locked = true;
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipDesktop", await app.Run(app.Playback));
        app.Locked = false;
        var page = app.Vm.RecordingPageViewModel;
        page.Recordings[0].Model.DesktopBounds = new DesktopBounds { Width = 1, Height = 1 };
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipDisplay", await app.Run(app.Playback));
        var pending = app.Run(app.Macro, 120);
        app.Locked = true;
        CheckScheduleResult(ScheduleResultKind.Skipped, "ScheduleSkipDesktop", await pending);
        Equal(0, app.Sender.Batches.Count);
        Check(page.IsIdle && app.Vm.IsNotExecuting);
    }

    private static async Task ScheduledStopsAndFailures()
    {
        using var app = new ScheduledApp();
        var macro = app.Vm.Macros.Single();
        macro.Actions[0] = new WaitAction { WaitSeconds = 5 };
        var run = app.Run(app.Macro);
        Check(app.Vm.IsMacroSessionActive);
        app.Vm.ToggleExecution();
        CheckScheduleResult(ScheduleResultKind.Stopped, "StatusStopped", await run);

        macro.Actions[0] = new KeyPressAction { VirtualKey = 0 };
        var failure = await app.Run(app.Macro);
        Equal(ScheduleResultKind.Failed, failure.Kind);
        Check(failure.Detail.Length > 0);

        var page = app.Vm.RecordingPageViewModel;
        var action = page.Recordings.Single().Model.Actions[0];
        action.DelayBeforeMs = 5000;
        run = app.Run(app.Playback);
        Check(page.IsPlaying);
        app.Vm.ToggleExecution();
        CheckScheduleResult(ScheduleResultKind.Stopped, "PlaybackStatusStopped", await run);

        action.DelayBeforeMs = -1;
        failure = await app.Run(app.Playback);
        Equal(ScheduleResultKind.Failed, failure.Kind);
        Equal(page.ErrorMessage, failure.Detail);
        Check(failure.Detail.Length > 0 && app.Sender.Batches.Count == 0);
    }
}
