using System.IO;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddScriptRuntimeTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Report finds on retry, verifies the live target and plays the recording once", () => ReportScenario(2)));
        tests.Add(("Report exhausts retries and takes Else with no input", () => ReportScenario(0)));
        tests.Add(("Report blocks a changed target and ambiguous matches", async () =>
        {
            await ReportScenario(-1);
            await ReportScenario(-2);
        }));
        tests.Add(("Generated and saved scripts run nested branches, blocks and Break identically", TreeScriptParity));
        tests.Add(("Scripts expose explicit commands, file iteration and elapsed milliseconds", ScriptCommands));
        tests.Add(("Script syntax errors precede input and point to the failing node", ScriptPreflight));
        tests.Add(("Pure computation and embedded playback stop and release held keys", StopScriptAndPlayback));
        tests.Add(("Macro waits keep sub-millisecond recording delays", ConvertedRecordingTiming));
        tests.Add(("Script calls respect hotkeys and diagnose invalid arguments by line", ScriptArgumentChecks));
        tests.Add(("Saved colors from a locked frame require live verification after unlock", LockedColorClick));
    }

    private static async Task LockedColorClick()
    {
        using var desktop = ImageBackground();
        desktop[6, 7] = new Emgu.CV.Structure.Bgr(0, 10, 200);
        var frames = new ImageTestFrameSource(desktop, n =>
        {
            if (n > 1) desktop.SetValue(new Emgu.CV.Structure.Bgr(200, 200, 200));
        });
        var sender = new FakeInputSender();
        using var fixture = new ImageMatchFixture(frames);
        using var capture = new ScreenCaptureService();
        using var executor = new MacroExecutor(fixture.Matcher, capture, new MacroInputService(sender), new ColorSearchService(frames));
        var macro = new MacroProfile { Actions = [
            new FlowAction { Kind = FlowKind.LockScreen },
            new FindColorAction { TargetColor = "#C80A00", Tolerance = 0, Operation = ColorOperation.SavePosition, VariableName = "point" },
            new FlowAction { Kind = FlowKind.UnlockScreen },
            new MouseClickAction { PositionSource = ClickPositionSource.Variable, VariableName = "point" }
        ] };
        var completed = Completion(executor);
        Check(executor.Start(CheckedMacroPlan(macro)));
        var result = await completed.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!result.Success && result.Action is MouseClickAction && frames.Captures == 2, result.Message);
        Check(sender.Batches.Count == 0 && sender.Positions.Count == 0);
    }

    private static async Task ConvertedRecordingTiming()
    {
        var rec = TestKeyRecording(1);
        rec.Actions[1].DelayBeforeTicks = 6250;
        var macro = RecordingMacroConverter.Convert(rec);
        var sender = new FakeInputSender();
        var clock = new InputClock();
        using var capture = new ScreenCaptureService();
        using var matcher = new ImageMatchService(capture);
        using var executor = new MacroExecutor(matcher, capture, new MacroInputService(sender)) { WaitClock = clock };
        var completed = Completion(executor);
        Check(executor.Start(CheckedMacroPlan(macro)));
        var result = await completed.WaitAsync(TimeSpan.FromSeconds(5));
        Check(result.Success, result.Message);
        Equal(0.625, clock.Waits.Single().Deadline);
        Equal(2, sender.Batches.Count);
    }

    private static async Task ScriptArgumentChecks()
    {
        var sender = new FakeInputSender();
        var keys = new[] { new RegisteredHotkey(null, new HotkeyGesture { VirtualKey = 0x75, Modifiers = HotkeyModifierKeys.None }) };
        var macro = new MacroProfile { Actions = [new FlowAction { Kind = FlowKind.KeyDown, VirtualKey = 0x75 }] };
        Check(!MacroExecutionPlan.TryCreate(macro, [macro], keys, _ => "F6", out _, out _));
        foreach (var command in new[] { "key(115+2)", "click(1,2,'bad')", "move(nil,5)", "wait(3600001)" })
        {
            var script = new MacroProfile { Script = "log('ready')\n" + command };
            using var capture = new ScreenCaptureService();
            using var matcher = new ImageMatchService(capture);
            using var executor = new MacroExecutor(matcher, capture, new MacroInputService(sender));
            var completed = Completion(executor);
            Check(MacroExecutionPlan.TryCreate(script, [script], keys, _ => "F6", out var plan, out var error), error);
            Check(executor.Start(plan!));
            var result = await completed.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!result.Success && result.Message.Contains("macro:(2"), result.Message);
        }
        Check(sender.Batches.Count == 0 && sender.Positions.Count == 0);
    }

    private static async Task ReportScenario(int matchOn)
    {
        using var template = ImagePattern();
        using var desktop = ImageBackground();
        using var empty = ImageBackground();
        var frames = new ImageTestFrameSource(desktop, n =>
        {
            if (n == matchOn || (n == 1 && matchOn < 0)) ImagePaste(desktop, template, 90, 70);
            if (n == 1 && matchOn == -2) ImagePaste(desktop, template, 10, 10);
            if (n == 2 && matchOn == -1) empty.CopyTo(desktop);
        });
        using var fixture = new ImageMatchFixture(frames);
        using var capture = new ScreenCaptureService();
        var sender = new FakeInputSender();
        using var executor = new MacroExecutor(fixture.Matcher, capture, new MacroInputService(sender));
        var find = fixture.Action(template);
        find.Operation = "SaveResult";
        find.VariableName = "result";
        find.Attempts = 3;
        find.Note = "导出";
        find.RetryIntervalMs = 1;
        var recording = TestKeyRecording(0);
        var profile = new MacroProfile
        {
            Name = "导出报表",
            Actions = [find, new FlowAction
            {
                Kind = FlowKind.If, Expression = "result.found",
                Children =
                [
                    new MouseClickAction { PositionSource = ClickPositionSource.Variable, VariableName = "result.position" },
                    new FlowAction { Kind = FlowKind.Playback, RecordingId = recording.Id, Name = recording.Name }
                ],
                ElseChildren = [new FlowAction { Kind = FlowKind.Stop }]
            }]
        };
        Check(MacroExecutionPlan.TryCreate(profile, [profile], [], _ => "", out var plan, out var error, [recording]), error);
        var completed = Completion(executor);
        Check(executor.Start(plan!));
        var result = await completed.WaitAsync(TimeSpan.FromSeconds(12));
        Equal(matchOn >= 0, result.Success);
        if (matchOn > 0)
        {
            // Two attempts plus live checks for ambiguity and final target appearance.
            Equal(4, frames.Captures);
            Equal((120, 94), sender.Positions.Single());
            Equal(2, sender.Batches.SelectMany(batch => batch).Count(e => e.U.ki.wVk == 65));
        }
        else
        {
            if (matchOn == 0)
            {
                Equal(3, frames.Captures);
                Check(result.Message.Contains("3") && result.Message.Contains("导出"), result.Message);
                Check(result.Action is FlowAction { Kind: FlowKind.Stop });
            }
            Check(sender.Positions.Count == 0 && sender.Batches.Count == 0, result.Message);
        }
    }

    private static Recording TestKeyRecording(int delay) => new()
    {
        Name = "保存报表",
        DesktopBounds = PlaybackService.DesktopSnapshot(),
        Actions = [
            new RecordedAction { Type = RecordedActionType.KeyDown, VirtualKey = 65 },
            new RecordedAction { Type = RecordedActionType.KeyUp, VirtualKey = 65, DelayBeforeMs = delay }
        ]
    };

    private static async Task<MacroExecutionEventArgs> RunScriptProfile(MacroProfile macro, FakeInputSender sender)
    {
        using var capture = new ScreenCaptureService();
        using var matcher = new ImageMatchService(capture);
        using var executor = new MacroExecutor(matcher, capture, new MacroInputService(sender));
        var completed = Completion(executor);
        Check(executor.Start(CheckedMacroPlan(macro)));
        return await completed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task TreeScriptParity()
    {
        var macro = new MacroProfile
        {
            Actions = [
                new FlowAction { Kind = FlowKind.SetVariable, Name = "n", Expression = "0" },
                new FlowAction { Kind = FlowKind.DefineBlock, Name = "保存", Children = [
                    new FlowAction { Kind = FlowKind.Script, Text = "move(n, n+10)" }
                ] },
                new FlowAction { Kind = FlowKind.Loop, Count = 3, Children = [
                    new FlowAction { Kind = FlowKind.Loop, Count = 0, Children = [
                        new FlowAction { Kind = FlowKind.SetVariable, Name = "n", Expression = "n+1" },
                        new FlowAction { Kind = FlowKind.Break },
                        new FlowAction { Kind = FlowKind.Script, Text = "error('past break')" }
                    ] },
                    new FlowAction { Kind = FlowKind.If, Expression = "n > 1 and n < 4", Children = [
                        new FlowAction { Kind = FlowKind.CallBlock, Name = "保存" }
                    ], ElseChildren = [new FlowAction { Kind = FlowKind.MouseMove, X = 5, Y = 7 }] }
                ] },
                new FlowAction { Enabled = false, Kind = FlowKind.Script, Text = "error('disabled')" }
            ]
        };
        foreach (var script in new[] { null, MacroDebugSession.Generate(macro) })
        {
            macro.Script = script;
            var sender = new FakeInputSender();
            var result = await RunScriptProfile(macro, sender);
            Check(result.Success, result.Message);
            Check(sender.Positions.SequenceEqual([(5, 7), (2, 12), (3, 13)]), string.Join(", ", sender.Positions));
        }
    }

    private static async Task ScriptCommands()
    {
        var sender = new FakeInputSender();
        var result = await RunScriptProfile(new MacroProfile
        {
            Script = """
                assert(os == nil and io == nil and require == nil and package == nil and load == nil and dofile == nil)
                for i = 1, 3 do move(i,i+1) end
                wait(1)
                click(10,12,"right")
                log("done")
                """
        }, sender);
        Check(result.Success, result.Message);
        Check(sender.Positions.SequenceEqual([(1, 2), (2, 3), (3, 4), (10, 12)]));
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(file, ["甲", "乙"]);
            var macro = new MacroProfile { Actions = [
                new FlowAction { Kind = FlowKind.StartTimer, Name = "timer" },
                new FlowAction { Kind = FlowKind.SetVariable, Name = "text", Expression = "''" },
                new FlowAction { Kind = FlowKind.FileLoop, Name = "line", Text = file,
                    Children = [new FlowAction { Kind = FlowKind.SetVariable, Name = "text", Expression = "text .. line" }] },
                new FlowAction { Kind = FlowKind.Elapsed, Name = "elapsed", Text = "timer" },
                new FlowAction { Kind = FlowKind.Script, Text = "assert(text == '甲乙' and elapsed >= 0)" }
            ] };
            result = await RunScriptProfile(macro, sender);
            Check(result.Success, result.Message);
        }
        finally { File.Delete(file); }
    }

    private static async Task ScriptPreflight()
    {
        var sender = new FakeInputSender();
        var invalid = new FlowAction { Kind = FlowKind.Script, Text = "local x = )" };
        var macro = new MacroProfile { Actions = [new MouseClickAction(), invalid] };
        var result = await RunScriptProfile(macro, sender);
        Check(!result.Success && result.Action?.Id == invalid.Id, result.Message);
        Check(sender.Batches.Count == 0 && sender.Positions.Count == 0);
    }

    private static async Task StopScriptAndPlayback()
    {
        foreach (bool playback in new[] { false, true })
        {
            var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sender = new FakeInputSender { OnSend = (_, batch) => { sent.TrySetResult(); return (uint)batch.Length; } };
            var recording = TestKeyRecording(30_000);
            using var capture = new ScreenCaptureService();
            using var matcher = new ImageMatchService(capture);
            using var executor = new MacroExecutor(matcher, capture, new MacroInputService(sender));
            var macro = new MacroProfile { Actions = playback ? [
                new FlowAction { Kind = FlowKind.Playback, RecordingId = recording.Id },
                new MouseClickAction()
            ] : [
                new FlowAction { Kind = FlowKind.KeyDown, VirtualKey = 65 },
                new FlowAction { Kind = FlowKind.Script, Text = "while true do end" }
            ] };
            Check(MacroExecutionPlan.TryCreate(macro, [macro], [], _ => "", out var plan, out var error, [recording]), error);
            var completed = Completion(executor);
            Check(executor.Start(plan!));
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(50);
            Check(executor.IsRunning);
            await executor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check((await completed).WasCancelled);
            Equal(2, sender.Batches.Count);
            Check(IsKeyUp(sender.Batches.Last().Single()) && sender.Positions.Count == 0);
        }
    }
}
