using System.Diagnostics;
using System.IO;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddReleaseLifecycleTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Exit preparation waits for real playback key and mouse releases", ExitWaitsForInputCleanup));
        tests.Add(("Exiting during a macro click waits for button release", ExitWaitsForMacroButtonRelease));
        tests.Add(("Exit cleanup timeout allows recovery and a later exit attempt", ExitCleanupTimeoutRecovery));
        tests.Add(("Incomplete macro loads preserve screenshots during save and disposal", IncompleteMacroLoadPreservesScreenshots));
        tests.Add(("Main window command selects a jump target and stops the paused chain once", StopJumpFromMainViewModel));
        tests.Add(("Macro primary action cancels preparation and resets after completion or failure", MacroPrimaryActionLifecycle));
    }

    private static async Task ExitWaitsForInputCleanup()
    {
        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowRelease = new ManualResetEventSlim();
        var sender = new FakeInputSender
        {
            OnSend = (_, inputs) =>
            {
                var input = inputs.Single();
                if (input.type == Win32Api.INPUT_MOUSE && (input.U.mi.dwFlags & Win32Api.MOUSEEVENTF_LEFTDOWN) != 0)
                    pressed.TrySetResult();
                if (input.type == Win32Api.INPUT_KEYBOARD && (input.U.ki.dwFlags & Win32Api.KEYEVENTF_KEYUP) != 0)
                {
                    releasing.TrySetResult();
                    Check(allowRelease.Wait(TimeSpan.FromSeconds(5)), "Test cleanup gate timed out");
                }
                return (uint)inputs.Length;
            }
        };
        using var fixture = new RecordingPageFixture(CreateTestPlayback(sender));
        var vm = fixture.ViewModel;
        var item = vm.Recordings[0];
        item.Model.Actions = new()
        {
            PlaybackKey(RecordedActionType.KeyDown),
            new() { Type = RecordedActionType.MouseDown, Button = RecordedMouseButton.Left, X = 10, Y = 10 },
            PlaybackKey(RecordedActionType.KeyDown, 0x42, 60_000)
        };
        item.Refresh();
        vm.SelectedRecording = item;
        var playback = vm.StartPlaybackAsync();
        Task? preparation = null;
        try
        {
            await pressed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            preparation = vm.PrepareForExitAsync(TimeSpan.FromSeconds(3));
            await releasing.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Check(!preparation.IsCompleted, "Shutdown must wait until input releases finish");
            Check(!vm.StartCommand.CanExecute(null) && !vm.StartPlaybackCommand.CanExecute(null));
            vm.StartCommand.Execute(null);
            vm.Toggle();
            allowRelease.Set();
            await preparation;
            await playback;
            var inputs = sender.Batches.SelectMany(batch => batch).ToArray();
            Equal(4, inputs.Length);
            Equal(1, inputs.Count(input => input.type == Win32Api.INPUT_KEYBOARD &&
                (input.U.ki.dwFlags & Win32Api.KEYEVENTF_KEYUP) != 0));
            Equal(1, inputs.Count(input => input.type == Win32Api.INPUT_MOUSE &&
                (input.U.mi.dwFlags & Win32Api.MOUSEEVENTF_LEFTUP) != 0));
            Check(!vm.StartCommand.CanExecute(null), "Successful preparation must prevent a new session before shutdown");
            vm.CancelExitPreparation();
            Check(vm.StartCommand.CanExecute(null), "A failed update must be able to cancel successful exit preparation");
        }
        finally
        {
            allowRelease.Set();
            vm.StopCommand.Execute(null);
            if (preparation != null) try { await preparation; } catch { }
            await playback.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    private static async Task ExitWaitsForMacroButtonRelease()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-ExitMacro-");
        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowRelease = new ManualResetEventSlim();
        var sender = new FakeInputSender
        {
            OnSend = (_, inputs) =>
            {
                if (inputs[0].U.mi.dwFlags == Win32Api.MOUSEEVENTF_LEFTDOWN) pressed.TrySetResult();
                if (inputs[0].U.mi.dwFlags == Win32Api.MOUSEEVENTF_LEFTUP)
                {
                    releasing.TrySetResult();
                    Check(allowRelease.Wait(TimeSpan.FromSeconds(5)), "Button release timed out");
                }
                return (uint)inputs.Length;
            }
        };
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            storage.Save(new MacroProfile { Actions = [new MouseClickAction { HoldDurationMs = 60_000 }, new KeyPressAction()] });
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            using var matching = new ImageMatchService(screenshots);
            using var executor = new MacroExecutor(matching, screenshots, new MacroInputService(sender));
            using var hotkeys = new HotkeyService();
            using var vm = new MainViewModel(storage, screenshots, matching, executor, hotkeys,
                new AppSettingsService(), new AppSettings(), new AutoClickService(),
                new RecordingStorageService(Path.Combine(directory.FullName, "recordings.json")), new GlobalHookService(), CreateTestPlayback(sender));
            vm.CurrentTabIndex = 1;
            vm.StartMacroCommand.Execute(null);
            try
            {
                await pressed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var exit = vm.PrepareForExitAsync(TimeSpan.FromSeconds(4));
                await releasing.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Check(!exit.IsCompleted, "The process must stay alive while releasing the button");
                Check(vm.IsMacroStopping && vm.IsMacroSessionActive);
                Check(!vm.MacroPrimaryActionCommand.CanExecute(null));
                vm.MacroPrimaryActionCommand.Execute(null);
                vm.ToggleExecution();
                Equal(2, sender.Batches.Count);
                allowRelease.Set();
                await exit;
                Equal(2, sender.Batches.Count);
                Check(!vm.StartMacroCommand.CanExecute(null));
                vm.CancelExitPreparation();
                Check(vm.StartMacroCommand.CanExecute(null));
            }
            finally
            {
                allowRelease.Set();
                executor.Stop();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task ExitCleanupTimeoutRecovery()
    {
        using var fixture = new RecordingPageFixture();
        var vm = fixture.ViewModel;
        vm.SelectedRecording = vm.Recordings[0];
        vm.StartCommand.Execute(null);
        var run = fixture.Playback.Runs.Single();
        var clock = Stopwatch.StartNew();
        await Throws<TimeoutException>(() => vm.PrepareForExitAsync(TimeSpan.FromMilliseconds(50)));
        Check(clock.Elapsed < TimeSpan.FromSeconds(2), "Exit must not wait indefinitely for cleanup");
        Check(fixture.Playback.StopRequested && vm.IsStopping);
        vm.Toggle();
        Equal(1, fixture.Playback.Runs.Count);
        run.Finish(PlaybackOutcome.Stopped);
        await WaitRecordingIdle(vm);
        Check(vm.StartCommand.CanExecute(null), "A timeout must release the exit gate after cleanup finishes");

        vm.StartCommand.Execute(null);
        var retry = vm.PrepareForExitAsync(TimeSpan.FromSeconds(2));
        Check(!retry.IsCompleted);
        fixture.Playback.Runs.Last().Finish(PlaybackOutcome.Stopped);
        await retry;
        await DrainRecordingDispatcher();
        Check(!vm.StartCommand.CanExecute(null));
        vm.CancelExitPreparation();
        Check(vm.StartCommand.CanExecute(null));
    }

    private static async Task StopJumpFromMainViewModel()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-JumpTests-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            using var matching = new ImageMatchService(screenshots);
            var sender = new FakeInputSender();
            using var executor = new MacroExecutor(matching, screenshots, new MacroInputService(sender));
            using var hotkeys = new HotkeyService();
            var target = new MacroProfile { Name = "B", Actions = { new WaitAction { WaitSeconds = 0 }, new KeyPressAction() } };
            var source = new MacroProfile { Name = "A" };
            source.Actions.Add(new ExecuteMacroAction { TargetMacroId = target.Id, Mode = MacroTransferMode.Jump });
            source.Actions.Add(new KeyPressAction());
            storage.Save(source);
            storage.Save(target);
            using var vm = new MainViewModel(storage, screenshots, matching, executor, hotkeys,
                new AppSettingsService(), new AppSettings(), new AutoClickService(),
                new RecordingStorageService(Path.Combine(directory.FullName, "recordings.json")), new GlobalHookService(), CreateTestPlayback(sender));
            vm.CurrentTabIndex = 1;
            vm.SelectedMacro = vm.Macros.Single(m => m.Id == source.Id);
            var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = new TaskCompletionSource<MacroExecutionEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completions = 0;
            executor.ActionExecuted += (_, step) =>
            {
                if (step.RootMacroId == target.Id && step.Action is WaitAction)
                {
                    // Pause at the step boundary, before the worker can advance to B's key press.
                    executor.Pause();
                    paused.TrySetResult();
                }
            };
            executor.ExecutionCompleted += (_, result) =>
            {
                Interlocked.Increment(ref completions);
                completed.TrySetResult(result);
            };

            Check(vm.MacroPrimaryActionCommand.CanExecute(null));
            vm.MacroPrimaryActionCommand.Execute(null);
            try
            {
                await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Equal(target.Id, vm.SelectedMacro?.Id);
                Equal(MacroExecutionState.Paused, executor.State);
                Check(vm.IsExecuting && !vm.StartMacroCommand.CanExecute(null));
                Check(vm.MacroPrimaryActionCommand.CanExecute(null) && vm.IsMacroSessionActive);
                Equal(0, Volatile.Read(ref completions));
                vm.ToggleExecution();
                Check(vm.IsMacroStopping && !vm.MacroPrimaryActionCommand.CanExecute(null));
                vm.MacroPrimaryActionCommand.Execute(null);
                var result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(!result.Success && !vm.IsExecuting);
                Equal(target.Id, result.RootMacroId);
                Equal(target.Id, vm.SelectedMacro?.Id);
                Equal(MacroExecutionState.Stopped, executor.State);
                Equal(1, Volatile.Read(ref completions));
                Equal(0, sender.Batches.Count);
                Check(vm.StartMacroCommand.CanExecute(null));
                Check(vm.MacroPrimaryActionCommand.CanExecute(null) && !vm.IsMacroSessionActive);
            }
            finally
            {
                if (executor.IsRunning)
                {
                    executor.Stop();
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class MacroTestHotkeys : HotkeyService
    {
        public void Press(string? target = null) => OnHotkeyPressed(new HotkeyEventArgs { Target = target });
    }

    private static async Task MacroPrimaryActionLifecycle()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-MacroPrimary-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            using var matching = new ImageMatchService(screenshots);
            var failInput = false;
            var sender = new FakeInputSender { OnSend = (_, inputs) => failInput ? 0u : (uint)inputs.Length };
            using var executor = new MacroExecutor(matching, screenshots, new MacroInputService(sender));
            using var hotkeys = new MacroTestHotkeys();
            using var vm = new MainViewModel(storage, screenshots, matching, executor, hotkeys,
                new AppSettingsService(), new AppSettings(), new AutoClickService(),
                new RecordingStorageService(Path.Combine(directory.FullName, "recordings.json")), new GlobalHookService(), CreateTestPlayback(sender));
            var command = vm.MacroPrimaryActionCommand;
            vm.CurrentTabIndex = 1;
            Check(!command.CanExecute(null));
            vm.SelectedMacro = new MacroProfile();
            Check(!command.CanExecute(null));
            var item = new MacroProfile { Actions = [new KeyPressAction()] };
            vm.Macros.Add(item);
            vm.SelectedMacro = item;
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(vm.IsMacroSessionActive) && !vm.IsMacroSessionActive)
                    idle.TrySetResult();
            };
            var strings = LocalizationService.Current;
            Equal(strings.GetString("HotkeyDisabled"), vm.ActiveHotkeyDescription);
            Equal(strings.GetString("HotkeyMacroHintDisabled"), vm.MacroHotkeyHintText);
            command.Execute(null);
            Check(vm.IsMacroSessionActive && !vm.IsExecuting && command.CanExecute(null));
            Equal(strings.GetString("HotkeyMacroStopHintDisabled"), vm.MacroHotkeyHintText);
            vm.SelectedMacro = null;
            Equal(item, vm.SelectedMacro);
            command.Execute(null);
            Check(vm.IsMacroStopping && !command.CanExecute(null));
            Equal(strings.GetString("StatusSafeStopping"), vm.MacroHotkeyHintText);
            command.Execute(null);
            vm.ToggleExecution();
            await idle.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Equal(0, sender.Batches.Count);
            Check(!vm.IsMacroStopping && command.CanExecute(null));
            idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var macroHotkey = $"macro:{item.Id}";
            hotkeys.Press(macroHotkey);
            Check(vm.IsMacroSessionActive && !vm.IsExecuting);
            hotkeys.Press(macroHotkey);
            Check(vm.IsMacroStopping);
            hotkeys.Press(macroHotkey);
            await idle.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Equal(0, sender.Batches.Count);
            foreach (var failure in new[] { false, true })
            {
                failInput = failure;
                idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
                hotkeys.Press();
                await idle.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Equal(failure ? MacroExecutionState.Stopped : MacroExecutionState.Completed, executor.State);
                Equal(strings.GetString("HotkeyMacroHintDisabled"), vm.MacroHotkeyHintText);
                Check(command.CanExecute(null));
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Task IncompleteMacroLoadPreservesScreenshots()
    {
        // Every writable path is beneath a fresh temporary directory. No window,
        // hook registration, screen capture or real input is started by this test.
        var directory = Path.Combine(Path.GetTempPath(), "MingAutoClicker-ReleaseTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var storage = new MacroStorageService(directory);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory, "screenshots"));
            using var matching = new ImageMatchService(screenshots);
            var sender = new FakeInputSender();
            using var executor = new MacroExecutor(matching, screenshots, new MacroInputService(sender));
            using var hotkeys = new HotkeyService();
            var healthy = new MacroProfile { Name = "Healthy" };
            healthy.Actions.Add(new FindImageAction { ImagePath = "healthy.png" });
            storage.Save(healthy);
            var damaged = new MacroProfile { Name = "Damaged" };
            damaged.Actions.Add(new FindImageAction { ImagePath = "damaged.png" });
            var damagedPath = storage.Save(damaged);
            var originalJson = File.ReadAllText(damagedPath);
            File.WriteAllText(damagedPath, "{\"Name\":\"Damaged\",\"Actions\":[");
            var healthyImage = Path.Combine(directory, "screenshots", "healthy.png");
            var damagedImage = Path.Combine(directory, "screenshots", "damaged.png");
            var orphanImage = Path.Combine(directory, "screenshots", "orphan.png");
            foreach (var path in new[] { healthyImage, damagedImage, orphanImage }) File.WriteAllBytes(path, new byte[] { 1 });

            MainViewModel CreateViewModel() => new(storage, screenshots, matching, executor, hotkeys,
                new AppSettingsService(), new AppSettings(), new AutoClickService(),
                new RecordingStorageService(Path.Combine(directory, "recordings.json")), new GlobalHookService(), CreateTestPlayback(sender));
            using (var vm = CreateViewModel())
            {
                Equal(1, vm.Macros.Count);
                Check(!storage.LastLoadCompleted);
                vm.SaveAll();
                Check(File.Exists(damagedImage) && File.Exists(orphanImage), "An incomplete list cannot prove an image is unused");
            }
            Check(File.Exists(healthyImage) && File.Exists(damagedImage) && File.Exists(orphanImage),
                "Disposal must preserve templates belonging to an unreadable macro");

            File.WriteAllText(damagedPath, originalJson);
            using (var recovered = CreateViewModel())
            {
                Equal(2, recovered.Macros.Count);
                Check(storage.LastLoadCompleted);
                recovered.SaveAll();
                Check(File.Exists(healthyImage) && File.Exists(damagedImage));
                Check(!File.Exists(orphanImage), "A complete reload should restore ordinary orphan cleanup");
            }
            Equal(0, sender.Batches.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
        return Task.CompletedTask;
    }
}
