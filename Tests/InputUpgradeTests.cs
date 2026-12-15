using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.AutoClick;
using Drawing = System.Drawing;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddInputUpgradeTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Click deadlines deduct send time, skip missed periods and accept 1 ms", ClickDeadlines));
        tests.Add(("Click holds release on cancellation and partial or failed injection", ClickCancellation));
        tests.Add(("Client coordinates survive movement and DPI, failed posts never fall back", BackgroundWindowClicks));
        tests.Add(("Window recordings verify focus and desktop recordings reject changed layouts", WindowRecordingInput));
        tests.Add(("Synthetic hook input excludes unrelated windows, injected clicks, hotkeys and pause controls", RecordingCaptureInput));
        tests.Add(("Recording conversion preserves timing, disabled input and scan codes without changing source", ConvertRecording));
        tests.Add(("Standalone recording import validates input and never inherits shortcuts or overwrites unreadable data", RecordingImportGuard));
        tests.Add(("Flow input cleans up drag, modifiers and Unicode input on failure", FlowInputCleanup));
        tests.Add(("Click settings validate errors and switch languages", ClickSettingsUi));
        tests.Add(("Click options validate drafts, switch interval modes and apply only on confirmation", ClickOptionsDraft));
        tests.Add(("Only an explicit background test sends one click at the unsaved position", ClickOptionsTestButton));
        tests.Add(("Closing a background test stops the hold before releasing the window", ClickOptionsCancelTest));
        tests.Add(("Click hotkeys and fallback controls start, stop and respect the open dialog", ClickStartModes));
        tests.Add(("Click timing reports process CPU, actual interval and cancellation latency with fake input", ClickTimingSample));
    }

    private sealed class InputClock : IClickClock
    {
        public double Milliseconds { get; set; }
        public List<(double Deadline, bool Precise)> Waits { get; } = [];
        public void WaitUntil(double deadlineMs, bool highPrecision, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Waits.Add((deadlineMs, highPrecision));
            Milliseconds = Math.Max(deadlineMs, Milliseconds);
        }
    }

    // Diagnostic samples only. OS scheduling and machine load are not deterministic assertions.
    private static async Task ClickTimingSample()
    {
        using var process = Process.GetCurrentProcess();
        foreach (var precise in new[] { false, true })
        {
            using var service = new AutoClickService(new FakeInputSender());
            var cpu = process.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            Check(service.Start(new AutoClickOptions { IntervalMs = 1, HighPrecision = precise }));
            await Task.Delay(500);
            var stop = Stopwatch.StartNew();
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
            stop.Stop();
            wall.Stop();
            var cpuTime = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            Console.WriteLine($"Fake click (1 ms, precision={precise}) · {service.ClickCount} clicks · " +
                $"mean {service.AverageIntervalMs:F3} ms · process CPU {cpuTime:F2} ms / {wall.Elapsed.TotalMilliseconds:F1} ms " +
                $"({100 * cpuTime / wall.Elapsed.TotalMilliseconds / Environment.ProcessorCount:F2}% of {Environment.ProcessorCount} CPUs) · " +
                $"stop {stop.Elapsed.TotalMilliseconds:F3} ms");
            Check(!service.IsRunning && service.Failure == null);
        }
    }

    private static async Task ClickDeadlines()
    {
        foreach (var precise in new[] { false, true })
        {
            var clock = new InputClock();
            var starts = new List<double>();
            var sender = new FakeInputSender
            {
                OnSend = (i, inputs) =>
                {
                    starts.Add(clock.Milliseconds);
                    clock.Milliseconds += i == 1 ? 35 : 3;
                    return (uint)inputs.Length;
                }
            };
            using var service = new AutoClickService(sender, clock);
            Check(!service.Start(new AutoClickOptions { HoldMs = -1 }));
            Check(!service.Start(new AutoClickOptions { IntervalMs = 0 }));
            Check(!service.Start(new AutoClickOptions { RandomInterval = true, MinimumMs = 4, MaximumMs = 3 }));
            Check(!service.Start(new AutoClickOptions { Background = true }));
            Check(service.Start(new AutoClickOptions
            {
                FixedPosition = true, X = -55, Y = 12, Button = "middle", IntervalMs = 1,
                Count = 4, RandomInterval = true, MinimumMs = 10, MaximumMs = 10, HighPrecision = precise
            }));
            await service.Completion;
            Equal(null, service.Failure);
            Sequence(new double[] { 0, 10, 45, 55 }, starts);
            Check(clock.Waits.All(w => w.Precise == precise));
            Equal(4, service.ClickCount);
            Check(sender.Positions.All(p => p is (-55, 12)));
            Check(sender.Batches.All(b => b.Length == 2 &&
                b[0].U.mi.dwFlags == Win32Api.MOUSEEVENTF_MIDDLEDOWN && b[1].U.mi.dwFlags == Win32Api.MOUSEEVENTF_MIDDLEUP &&
                b.All(input => input.U.mi.dwExtraInfo == Win32Api.InputMarker)));
        }

        var first = new InputClock();
        var follow = new FakeInputSender();
        using var jitter = new AutoClickService(follow, first, () => follow.Positions.LastOrDefault((25, 17)));
        Check(jitter.Start(new AutoClickOptions { IntervalMs = 1, Count = 100, OffsetX = 3, OffsetY = 2 }));
        await jitter.Completion;
        Equal(99d, first.Milliseconds);
        Equal(100, follow.Positions.Count);
        Check(follow.Positions.All(position => Math.Abs(position.X - 25) <= 3 && Math.Abs(position.Y - 17) <= 2));
    }

    private static async Task ClickCancellation()
    {
        var down = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new FakeInputSender { OnSend = (_, _) => { down.TrySetResult(); return 1; } };
        using var service = new AutoClickService(sender);
        Check(service.Start(new AutoClickOptions { HoldMs = 60_000, Button = "right" }));
        await down.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(!service.Start("left", 1));
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Sequence(new[] { Win32Api.MOUSEEVENTF_RIGHTDOWN, Win32Api.MOUSEEVENTF_RIGHTUP },
            sender.Batches.Select(b => b.Single().U.mi.dwFlags));
        Check(!service.IsRunning && service.Failure == null);
        for (var i = 0; i < 5; i++)
        {
            Check(service.Start(new AutoClickOptions { StartDelayMs = 30_000 }));
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(!service.IsRunning);
        }
        Equal(2, sender.Batches.Count);
        foreach (var throws in new[] { false, true })
        {
            var fault = new FakeInputSender { OnSend = (n, _) => n == 0 && throws ? throw new InvalidOperationException() : 1u };
            using var partial = new AutoClickService(fault, new InputClock());
            Check(partial.Start(new AutoClickOptions { Count = 1 }));
            await partial.Completion;
            Check(partial.Failure is InvalidOperationException);
            Equal(0, partial.ClickCount);
            Equal(Win32Api.MOUSEEVENTF_LEFTUP, fault.Batches[1].Single().U.mi.dwFlags);
        }
    }

    private sealed class InputWindows : IWindowInputPlatform
    {
        public static readonly WindowBinding Binding = new() { Title = "Orders", ProcessName = "test", ClassName = "Grid" };
        public Drawing.Rectangle Bounds = new(-900, -20, 400, 300);
        public double Dpi = 96;
        public bool Focused = true, Visible = true, Duplicate, FailPost;
        public TaskCompletionSource Pressed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(int Message, int Flags, int Point)> Sent { get; } = [];
        public IReadOnlyList<ImageWindowInfo> GetWindows()
        {
            var info = new ImageWindowInfo { Title = Binding.Title, ProcessName = Binding.ProcessName, ClassName = Binding.ClassName, Handle = 10 };
            return Duplicate ? [info, info] : [info];
        }
        public bool TryGetClient(nint handle, out Drawing.Rectangle bounds, out double dpi)
        {
            bounds = Bounds;
            dpi = Dpi;
            return Visible && handle == 10;
        }
        public bool IsForeground(nint handle) => Focused;
        public bool IsAtPoint(nint handle, Drawing.Point screen) => Bounds.Contains(screen);
        public MessagePoint ChildAt(nint handle, Drawing.Point screen) => new(11, screen.X - Bounds.X, screen.Y - Bounds.Y);
        public bool Post(nint root, nint target, int message, int flags, int coordinates)
        {
            Check(root == 10 && target == 11);
            Sent.Add((message, flags, coordinates));
            if (message == 0x201) Pressed.TrySetResult();
            return !FailPost;
        }
    }

    private static async Task BackgroundWindowClicks()
    {
        var platform = new InputWindows { Focused = false };
        var target = new WindowTarget(InputWindows.Binding, platform);
        Equal(new Drawing.Point(50, 40), target.ClientPoint(-850, 20));
        await target.ClickAsync(50, 40, RecordedMouseButton.Left, 0, default);
        Sequence(new[] { (0x200, 0, 50 | (40 << 16)), (0x201, 1, 50 | (40 << 16)), (0x202, 0, 50 | (40 << 16)) }, platform.Sent);
        platform.Bounds = new Drawing.Rectangle(10, 20, 600, 450);
        platform.Dpi = 144;
        using var cts = new CancellationTokenSource();
        var hold = target.ClickAsync(50, 40, RecordedMouseButton.Middle, 5000, cts.Token);
        cts.Cancel();
        await Throws<OperationCanceledException>(() => hold);
        Equal((0x208, 0, 75 | (60 << 16)), platform.Sent.Last());
        await Throws<InvalidOperationException>(() => target.ClickAsync(-1, 4, RecordedMouseButton.Left, 0, default));
        Equal(6, platform.Sent.Count);
        platform.FailPost = true;
        var sender = new FakeInputSender();
        using var service = new AutoClickService(sender, new InputClock(), windows: platform);
        var options = new AutoClickOptions { Window = InputWindows.Binding, FixedPosition = true, Background = true, Count = 1 };
        Check(service.Start(options));
        await service.Completion;
        Check(service.Failure != null);
        platform.Duplicate = true;
        Check(service.Start(options));
        await service.Completion;
        Check(service.Failure != null);
        platform.Duplicate = false;
        platform.Visible = false;
        await Throws<InvalidOperationException>(() => target.ClickAsync(12, 40, RecordedMouseButton.Right, 0, default));
        Equal(7, platform.Sent.Count);
        Equal(0, sender.Batches.Count);
        Equal(0, sender.Positions.Count);

        platform.Visible = true;
        platform.FailPost = false;
        platform.Sent.Clear();
        using var vm = new AutoClickViewModel(service);
        var saved = vm.Options;
        var draft = options with { Count = 25, X = 10, Y = 8, OffsetX = 3, OffsetY = 2 };
        var confirmation = await vm.TestBackgroundClickAsync(draft);
        Equal(saved, vm.Options);
        Check(!vm.IsRunning && vm.ClickCount == 1);
        Equal(3, platform.Sent.Count);
        Check(platform.Sent.All(s => s.Point == (15 | (12 << 16))));
        Equal(LocalizationService.Current.Format("InputTestSent", InputWindows.Binding.Title), vm.StatusText);
        Equal(confirmation, vm.StatusText);
        Equal(0, sender.Batches.Count);
    }

    private static Task RecordingCaptureInput()
    {
        var platform = new InputWindows();
        using var capture = new GlobalHookService(platform) { IsControlKey = key => key == 0x77 };
        capture.SetWindow(InputWindows.Binding);
        var data = new Win32Api.MSLLHOOKSTRUCT { pt = new() { X = -875, Y = 5 }, time = 42 };
        capture.CaptureMouse(Win32Api.WM_MOUSEMOVE, data);
        data.dwExtraInfo = Win32Api.InputMarker;
        capture.CaptureMouse(Win32Api.WM_RBUTTONDOWN, data);
        data.dwExtraInfo = 0;
        capture.CaptureKey(Win32Api.WM_KEYDOWN, new() { vkCode = 0x77 });
        capture.CaptureKey(Win32Api.WM_KEYUP, new() { vkCode = 0xA3 });
        capture.CaptureKey(Win32Api.WM_SYSKEYUP, new() { vkCode = 0xA4 });
        capture.CaptureKey(Win32Api.WM_KEYDOWN, new() { vkCode = 0x41, flags = 0x10 });
        platform.Focused = false;
        capture.CaptureKey(Win32Api.WM_KEYDOWN, new() { vkCode = 0x42 });
        capture.CaptureMouse(Win32Api.WM_LBUTTONDOWN, data);
        platform.Focused = true;
        capture.CaptureKey(Win32Api.WM_KEYDOWN, new() { vkCode = 0xA3, flags = 1, scanCode = 0x1D });
        capture.CaptureKey(Win32Api.WM_KEYUP, new() { vkCode = 0xA3, flags = 1, scanCode = 0x1D });
        data.time = 54;
        capture.CaptureMouse(Win32Api.WM_LBUTTONDOWN, data);
        capture.CaptureMouse(Win32Api.WM_LBUTTONUP, data);
        capture.PauseAtControl(54, 0);
        var saved = capture.StopRecording();
        Equal(3, saved.Count);
        Check(saved[2] is { Type: RecordedActionType.KeyUp, VirtualKey: 0xA3 });
        Check(saved[0] is { Type: RecordedActionType.MouseMove, X: 25, Y: 25, DelayBeforeTicks: >= 0 });
        Check(saved[1] is { Type: RecordedActionType.KeyDown, IsExtendedKey: true, VirtualKey: 0xA3, ScanCode: 0x1D });
        return Task.CompletedTask;
    }

    private static async Task WindowRecordingInput()
    {
        var platform = new InputWindows();
        var target = new WindowTarget(InputWindows.Binding, platform);
        Check(target.TryCapture(new(-890, -10), out var point));
        Equal(new Drawing.Point(10, 10), point);
        Check(!target.TryCapture(new(-910, -10), out _));
        var recording = new Recording
        {
            Window = InputWindows.Binding,
            Actions = [
                new() { Type = RecordedActionType.MouseDown, X = 10, Y = 10, Button = RecordedMouseButton.Left },
                PlaybackKey(RecordedActionType.KeyDown)]
        };
        var sender = new FakeInputSender();
        using var playback = new PlaybackService(sender,
            () => new DesktopBounds { X = -1000, Y = -100, Width = 2000, Height = 1000 }, platform);
        await Throws<InvalidOperationException>(() => playback.StartPlaybackAsync(recording, new PlaybackOptions(),
            p => { if (p.CompletedActions == 1) platform.Focused = false; }));
        Equal(2, sender.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, sender.Batches[1].Single().U.mi.dwFlags);
        Check(!target.AcceptsKeyboard);
        recording.Window = null;
        recording.DesktopBounds = new DesktopBounds { X = -1000, Y = -100, Width = 2000, Height = 1000, MonitorLayout = "changed" };
        await Throws<InvalidOperationException>(() => playback.StartPlaybackAsync(recording, new PlaybackOptions { RejectDisplayChanges = true }));
        Equal(2, sender.Batches.Count);
    }

    private static Task ConvertRecording()
    {
        var original = new Recording
        {
            Name = "Invoice", Hotkey = new HotkeyGesture(), Window = InputWindows.Binding,
            Actions = [
                new() { Type = RecordedActionType.MouseMove, DelayBeforeMs = 5, DelayBeforeTicks = 55_000, IsEnabled = false },
                new() { Type = RecordedActionType.MouseDown, Button = RecordedMouseButton.Middle, X = 12, Y = 8 },
                new() { Type = RecordedActionType.MouseWheel, WheelDelta = -60, X = 12, Y = 8 },
                new() { Type = RecordedActionType.KeyDown, VirtualKey = 0xA3, ScanCode = 0x1d, IsExtendedKey = true }]
        };
        var copy = JsonSerializer.Deserialize<Recording>(JsonSerializer.Serialize(original))!;
        var macro = RecordingMacroConverter.Convert(copy);
        Equal(5, macro.Actions.Count);
        Check(macro.Id != original.Id && macro.Hotkey == null);
        Equal(.0055d, ((WaitAction)macro.Actions[0]).WaitSeconds);
        Check(!macro.Actions[1].Enabled);
        Equal(RecordedMouseButton.Middle, ((FlowAction)macro.Actions[2]).Button);
        Equal(-60, ((FlowAction)macro.Actions[3]).WheelDelta);
        Check(macro.Actions[4] is FlowAction { Kind: FlowKind.KeyDown, ScanCode: 0x1d, IsExtendedKey: true });
        Check(macro.Actions.OfType<FlowAction>().All(node => node.Window == original.Window));
        ((FlowAction)macro.Actions[2]).X = 42;
        Equal(12, copy.Actions[1].X);
        copy.Actions[0].DelayBeforeMs = 0;
        Equal(0d, copy.Actions[0].PreciseDelayMs);
        using var fixture = new RecordingPageFixture();
        var vm = fixture.ViewModel;
        vm.AddImported(original);
        vm.SelectedRecording = vm.Recordings.Last();
        MacroProfile? converted = null;
        vm.ConvertToMacroRequested += m => converted = m;
        vm.ConvertToMacroCommand.Execute(null);
        Check(converted != null && vm.Recordings.Count == 3 && vm.SelectedRecording.Model.Id == original.Id);
        return Task.CompletedTask;
    }

    private static async Task RecordingImportGuard()
    {
        using var fixture = new RecordingPageFixture();
        var storage = fixture.ViewModel.Storage;
        var sample = new Recording
        {
            Name = "Capture", Window = InputWindows.Binding, Hotkey = new HotkeyGesture(),
            Actions = [new RecordedAction { X = 23, Y = 30, DelayBeforeMs = 1, DelayBeforeTicks = 15_500 }]
        };
        storage.Save(sample);
        var directory = Directory.CreateTempSubdirectory("Ming-RecordTransfer-");
        var source = Path.Combine(directory.FullName, "transfer.json");
        var library = Path.Combine(directory.FullName, "library.json");
        try
        {
            storage.ExportToFile(sample.Id, source);
            var target = new RecordingStorageService(library);
            var copy = target.ImportFromFile(source);
            Check(copy.Id != sample.Id && copy.Hotkey == null && copy.Window == sample.Window);
            Equal(1.55d, target.LoadAll().Single().Actions[0].PreciseDelayMs);
            var before = File.ReadAllText(library);
            var valid = File.ReadAllText(source);
            sample.Actions[0].X = -1;
            File.WriteAllText(source, JsonSerializer.Serialize(new RecordingStore { Recordings = [sample] }));
            await Throws<InvalidDataException>(() => Task.FromResult(target.ImportFromFile(source)));
            Equal(before, File.ReadAllText(library));
            File.WriteAllText(source, valid);
            File.WriteAllText(library, "{");
            await Throws<JsonException>(() => Task.FromResult(target.ImportFromFile(source)));
            Equal("{", File.ReadAllText(library));
        }
        finally
        {
            File.Delete(source);
            File.Delete(library);
            directory.Delete();
        }
    }

    private static async Task FlowInputCleanup()
    {
        var sender = new FakeInputSender();
        var flow = new FlowInput(sender);
        await flow.ExecuteAsync(new FlowAction { Kind = FlowKind.KeyDown, VirtualKey = 0xA3, ScanCode = 0x1d, IsExtendedKey = true }, default);
        using var stop = new CancellationTokenSource();
        var drag = flow.ExecuteAsync(new FlowAction { Kind = FlowKind.Drag, X = -80, Y = 30, EndX = -20, EndY = 44, IntervalMs = 5000 }, stop.Token);
        stop.Cancel();
        await Throws<OperationCanceledException>(() => drag);
        flow.ReleaseAll();
        flow.ReleaseAll();
        Equal(4, sender.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, sender.Batches[2].Single().U.mi.dwFlags);
        var key = sender.Batches[3].Single();
        Check(IsKeyUp(key) && key.U.ki.wScan == 0x1d && (key.U.ki.dwFlags & Win32Api.KEYEVENTF_EXTENDEDKEY) != 0);
        await flow.ExecuteAsync(new FlowAction { Kind = FlowKind.InputText, Text = "你😀" }, default);
        Sequence("你😀", sender.Batches.Skip(4).Select(b => b.Single()).Where(i => !IsKeyUp(i)).Select(i => (char)i.U.ki.wScan));
        var fault = new FakeInputSender { OnSend = (index, _) => index == 2 ? 0u : 1u };
        var badFlow = new FlowInput(fault);
        foreach (uint vk in new uint[] { 0x41, 0x42 })
            await badFlow.ExecuteAsync(new FlowAction { Kind = FlowKind.KeyDown, VirtualKey = vk }, default);
        await Throws<AggregateException>(() => { badFlow.ReleaseAll(); return Task.CompletedTask; });
        Equal(4, fault.Batches.Count);
        badFlow.ReleaseAll();
        Equal(5, fault.Batches.Count);
        var platform = new InputWindows();
        var scoped = new FlowInput(sender, platform);
        await scoped.ExecuteAsync(new FlowAction { Kind = FlowKind.Wheel, Window = InputWindows.Binding, WheelDelta = 120, X = 8, Y = 13 }, default);
        Equal((-892, -7), sender.Positions.Last());
        platform.Visible = false;
        await Throws<InvalidOperationException>(() => scoped.ExecuteAsync(
            new FlowAction { Kind = FlowKind.MouseDown, Window = InputWindows.Binding }, default));
        Equal((-892, -7), sender.Positions.Last());
    }

    private static async Task ClickOptionsDraft()
    {
        var sender = new FakeInputSender();
        using var vm = new AutoClickViewModel(new AutoClickService(sender, new InputClock()));
        var saved = vm.Options;
        var dialog = new AutoClickOptionsWindow(saved, vm);
        try
        {
            Check(dialog.TestClickButton.Visibility == System.Windows.Visibility.Collapsed);
            foreach (var invalid in new[] { "", "0", "60001", "-5", "1.5" })
            {
                dialog.IntervalInput.Text = invalid;
                Equal("—", dialog.RateLabel.Text);
                await Throws<ArgumentException>(() => Task.FromResult(dialog.ReadOptions()));
            }
            dialog.IntervalInput.Text = "1";
            Equal(1, dialog.ReadOptions().IntervalMs);
            dialog.IntervalInput.Text = "60000";
            Equal(60_000, dialog.ReadOptions().IntervalMs);
            dialog.IntervalInput.Text = "125";
            Equal(LocalizationService.Current.Format("InputRate", 8d), dialog.RateLabel.Text);
            dialog.RandomInterval.IsChecked = true;
            dialog.MinimumInput.Text = "200";
            dialog.MaximumInput.Text = "100";
            await Throws<ArgumentException>(() => Task.FromResult(dialog.ReadOptions()));
            dialog.MinimumInput.Text = "50";
            Equal(LocalizationService.Current.Format("InputRateRange", 10d, 20d), dialog.RateLabel.Text);
            var draft = dialog.ReadOptions();
            Equal(saved, vm.Options);
            Equal(125, draft.IntervalMs);
            dialog.RandomInterval.IsChecked = false;
            Equal(125, dialog.ReadOptions().IntervalMs);
            dialog.IntervalInput.Text = "";
            dialog.RandomInterval.IsChecked = true;
            Equal(saved.IntervalMs, dialog.ReadOptions().IntervalMs);
            vm.ApplyOptions(draft);
            Equal("50–100 ms", vm.IntervalSummary);
            Equal(LocalizationService.Current.Format("InputRateValueRange", 10d, 20d), vm.RateSummary);
            Equal(LocalizationService.Current.GetString("InputUnlimited"), vm.CountSummary);
        }
        finally { dialog.Close(); }
        Check(sender.Batches.Count == 0 && !vm.IsRunning);
    }

    private static async Task ClickOptionsTestButton()
    {
        var platform = new InputWindows { Focused = false };
        var sender = new FakeInputSender();
        using var vm = new AutoClickViewModel(new AutoClickService(sender, new InputClock(), windows: platform));
        vm.SelectedButton = "right";
        var saved = vm.Options;
        var dialog = new AutoClickOptionsWindow(saved with { Window = InputWindows.Binding, FixedPosition = true }, vm);
        try
        {
            dialog.PositionX.Text = "55";
            dialog.PositionY.Text = "35";
            dialog.CountInput.Text = "500";
            dialog.RandomPosition.IsChecked = true;
            dialog.RadiusX.Text = dialog.RadiusY.Text = "10";
            await dialog.RunTestAsync();
            Check(platform.Sent.Count == 0);
            dialog.BackgroundMode.IsChecked = true;
            vm.CanStartSession = () => false;
            await dialog.RunTestAsync();
            Check(platform.Sent.Count == 0 && dialog.ErrorLabel.Text.Length > 0);
            vm.CanStartSession = () => true;
            dialog.PositionX.Text = "500";
            await dialog.RunTestAsync();
            Check(!vm.IsRunning);
            Check(platform.Sent.Count == 0 && dialog.ErrorLabel.Text.Length > 0);
            dialog.PositionX.Text = "55";
            platform.Visible = false;
            await dialog.RunTestAsync();
            Check(!vm.IsRunning);
            Check(platform.Sent.Count == 0 && dialog.ErrorLabel.Text.Length > 0);
            platform.Visible = true;
            await dialog.RunTestAsync();
            Check(!vm.IsRunning && vm.ClickCount == 1);
            Equal(LocalizationService.Current.Format("InputTestSent", InputWindows.Binding.Title), dialog.TestResultLabel.Text);
            Sequence(new[] { 0x200, 0x204, 0x205 }, platform.Sent.Select(m => m.Message));
            Check(platform.Sent.All(m => m.Point == (55 | (35 << 16))));
            Equal(500, dialog.ReadOptions().Count);
            Equal(10, dialog.ReadOptions().OffsetX);
            Check(sender.Batches.Count == 0 && sender.Positions.Count == 0);
        }
        finally { dialog.Close(); }
        Equal(saved, vm.Options);
    }

    private static async Task ClickOptionsCancelTest()
    {
        var platform = new InputWindows();
        using var vm = new AutoClickViewModel(new AutoClickService(new FakeInputSender(), windows: platform));
        var draft = vm.Options with { FixedPosition = true, Background = true, Window = InputWindows.Binding, HoldMs = 10_000 };
        var dialog = new AutoClickOptionsWindow(draft, vm);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        var test = dialog.RunTestAsync();
        await platform.Pressed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(vm.IsRunning && !dialog.SettingsPanel.IsEnabled && !dialog.SaveButton.IsEnabled);
        dialog.Close();
        await Task.WhenAll(test, closed.Task).WaitAsync(TimeSpan.FromSeconds(3));
        Sequence(new[] { 0x200, 0x201, 0x202 }, platform.Sent.Select(m => m.Message));
        Check(!vm.IsRunning && !vm.Options.Background);
    }

    private static async Task ClickStartModes()
    {
        var sender = new FakeInputSender();
        var clock = new InputClock();
        using var service = new AutoClickService(sender, clock);
        using var vm = new AutoClickViewModel(service);
        vm.ApplyOptions(vm.Options with { Count = 1 });
        vm.IsEditingOptions = true;
        Check(!vm.ToggleCommand.CanExecute(null));
        vm.Toggle();
        Check(!vm.IsRunning);
        vm.IsEditingOptions = false;
        vm.ToggleCommand.Execute(null);
        await service.Completion;
        await DrainRecordingDispatcher();
        Equal(1500d, clock.Waits.Single().Deadline);
        vm.ActiveHotkey = "Ctrl+F9";
        vm.Toggle();
        await service.Completion;
        await DrainRecordingDispatcher();
        Equal(1, clock.Waits.Count);
        Equal(2, sender.Batches.Count);
        Check(vm.HotkeyHintText.Contains("Ctrl+F9") && vm.HasActiveHotkey);
        vm.ActiveHotkey = null;
        Check(!vm.HasActiveHotkey && vm.HotkeyHintText.Length == 0);

        // Keep one fake hold active so the footer can be checked in both states.
        var target = new InputWindows();
        using var activeService = new AutoClickService(sender, windows: target);
        using var active = new AutoClickViewModel(activeService);
        active.ApplyOptions(new()
        {
            Background = true, FixedPosition = true, Window = InputWindows.Binding, HoldMs = 10_000
        });
        var view = new AutoClickView { DataContext = active };
        PixelLayout(view, 644, 282, 96);
        var fallback = (Button)view.FindName("ToggleClickButton");
        var card = (Button)view.FindName("InputOptionsButton");
        var hint = (TextBlock)view.FindName("AutoClickHotkeyHint");
        Check(PixelParticipates(fallback) && fallback.IsEnabled && !PixelParticipates(hint));
        fallback.Command.Execute(null);
        await target.Pressed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        PixelLayout(view, 644, 282, 96);
        Check(!card.IsEnabled && fallback.IsEnabled && active.IsRunning);
        Equal(LocalizationService.Current.GetString("InputStop"), fallback.Content);
        active.ActiveHotkey = "F8";
        PixelLayout(view, 644, 282, 96);
        Check(PixelParticipates(hint) && !PixelParticipates(fallback) && hint.Text.Contains("F8"));
        Equal(active.HotkeyHintText, hint.Text);
        active.ActiveHotkey = null;
        PixelLayout(view, 644, 282, 96);
        Check(PixelParticipates(fallback) && !PixelParticipates(hint));
        fallback.Command.Execute(null);
        await activeService.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        await DrainRecordingDispatcher();
        PixelLayout(view, 644, 282, 96);
        Check(card.IsEnabled && !active.IsRunning);
        Equal(LocalizationService.Current.GetString("InputStart"), fallback.Content);
        Equal(0x202, target.Sent.Last().Message);
    }

    private static Task ClickSettingsUi()
    {
        using var service = new AutoClickService(new FakeInputSender(), new InputClock());
        using var vm = new AutoClickViewModel(service);
        vm.ApplyOptions(vm.Options with { IntervalMs = 1 });
        Equal(1, vm.Options.IntervalMs);
        vm.ApplyOptions(vm.Options with { IntervalMs = -1 });
        Equal(1, vm.Options.IntervalMs);
        Equal(LocalizationService.Current.GetString("InputTimingInvalid"), vm.StatusText);
        Check(!service.IsRunning);
        vm.ApplyOptions(vm.Options with { IntervalMs = 100 });
        vm.CanStartSession = () => false;
        Check(!vm.ToggleCommand.CanExecute(null));
        vm.Toggle();
        Check(!service.IsRunning);
        var old = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var lang in new[] { AppLanguage.SimplifiedChinese, AppLanguage.English })
            {
                LocalizationService.Current.ApplyLanguage(lang);
                var dialog = new AutoClickOptionsWindow(vm.Options);
                var text = (TextBox)dialog.FindName("CountInput");
                Equal("0", text.Text);
                Equal(LocalizationService.Current.GetString("InputOptions"), dialog.Title);
                Check(dialog.Title != "InputOptions" && vm.Summary.Contains("10"));
                dialog.Close();
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(old); }
        return Task.CompletedTask;
    }
}
