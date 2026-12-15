using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.Macros;
using Placement = Ming_AutoClicker.ViewModels.MacroEditorViewModel.Placement;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddTreeEditorTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Tree moves, branches, subtree copy and undo preserve identity", TreeEditing));
        tests.Add(("Editor draft recovery is explicit and script copies are independent", TreeRecovery));
        tests.Add(("Editor library, parameters, scopes and error location work in both languages", TreeControlBindings));
        tests.Add(("More menu uses the editor theme, icons and script and example commands", MacroMoreMenu));
        tests.Add(("Editor console resizes and collapses in both languages and at all supported scales", MacroConsoleLayout));
        tests.Add(("Tree debugger pauses before input, steps once and cancels cleanly", TreeDebugSession));
        tests.Add(("Invalid numeric fields block execution even after changing nodes", TreeNumberDrafts));
    }

    private static Task TreeEditing()
    {
        using var fixture = new EditorFixture();
        var vm = fixture.ViewModel;
        Sequence(new[] { "Click", "Wait", "Keyboard", "FindImage", "Playback" }, vm.ActionLibrary.Take(5).Select(x => x.Key));
        vm.AddLibraryCommand.Execute("If");
        var yes = (FlowAction)vm.SelectedAction!;
        vm.InsertAt = Placement.Child;
        vm.AddLibraryCommand.Execute("Loop");
        var loop = (FlowAction)vm.SelectedAction!;
        vm.InsertAt = Placement.Child;
        vm.AddWaitActionCommand.Execute(null);
        var wait = vm.SelectedAction!;
        Equal(loop.Children.Single(), wait);
        vm.SelectedAction = yes;
        vm.InsertAt = Placement.Else;
        vm.AddLibraryCommand.Execute("Stop");
        Equal(FlowKind.Stop, ((FlowAction)yes.ElseChildren.Single()).Kind);
        vm.SelectedAction = yes;
        Check(!vm.MoveNodes(vm.Rows.Single(r => r.Node == wait), Placement.After));
        var group = vm.SelectedRow!;
        vm.ToggleGroupCommand.Execute(group);
        Equal(1, vm.Rows.Count);
        vm.ToggleGroupCommand.Execute(vm.SelectedRow);
        Equal(5, vm.Rows.Count);
        vm.SelectRows([vm.SelectedRow!, vm.Rows[1]], vm.SelectedRow!);
        vm.CopyNodesCommand.Execute(null);
        vm.PasteNodesCommand.Execute(null);
        Equal(2, vm.Actions.Count);
        Equal(8, MacroTree.Flatten(vm.Actions).Select(n => n.Id).Distinct().Count());
        var clone = vm.SelectedAction!;
        Check(!ReferenceEquals(clone.Children.Single(), loop));
        vm.ToggleEnabledCommand.Execute(null);
        Check(!clone.Enabled);
        vm.UndoCommand.Execute(null);
        Check(vm.Actions[1].Enabled);
        vm.RedoCommand.Execute(null);
        Check(!vm.Actions[1].Enabled);
        vm.UndoCommand.Execute(null);
        var alternate = vm.Rows.First(r => r.Alternate);
        vm.SelectedAction = vm.Actions[1].Children.Single();
        Check(vm.MoveNodes(alternate, Placement.Else, preview: true));
        Equal(1, vm.Actions[0].ElseChildren.Count);
        Check(vm.MoveNodes(alternate, Placement.Else));
        Equal(2, vm.Actions[0].ElseChildren.Count);
        Equal(0, vm.Actions[1].Children.Count);
        Equal(wait.Id, vm.Actions[0].Children.Single().Children.Single().Id);
        vm.DiscardDraftCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        return Task.CompletedTask;
    }

    private static Task TreeRecovery()
    {
        var original = new MacroProfile { Name = "Tree draft", Hotkey = new HotkeyGesture() };
        using (var first = new EditorFixture(original.DeepClone()))
        {
            first.ViewModel.ExampleCommand.Execute("Simple");
            first.ViewModel.ActionNote = "Restore this";
        }
        using var current = new EditorFixture(original.DeepClone());
        var vm = current.ViewModel;
        Check(vm.HasDraft);
        Check(MacroEditorViewModel.TryGetDrafts(current.Storage, out var drafts));
        Check(drafts.Any(d => d.Id == original.Id && d.Actions.Count == 3));
        Equal(0, vm.Actions.Count);
        vm.RestoreDraftCommand.Execute(null);
        Check(!vm.HasDraft, vm.StatusMessage);
        Equal(3, vm.Actions.Count);
        Equal("Restore this", vm.Actions[2].Note);
        vm.ShowScriptPreview();
        Check(vm.IsPreview && !vm.IsScript && vm.ScriptText.Contains("action(1)"));
        MacroProfile? copy = null;
        vm.ScriptCopyRequested += script => copy = script;
        vm.SaveScriptCommand.Execute(null);
        Check(copy?.Script == vm.ScriptText && copy!.Id != original.Id && copy.Hotkey == null);
        using var second = new EditorFixture(copy!);
        second.ViewModel.ScriptText = "log('test')";
        copy!.Actions[0].Note = "Changed";
        Check(vm.Macro.Script == null && vm.Actions[0].Note == "" && !vm.Session.IsRunning);
        vm.ClosePreviewCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        second.ViewModel.CancelCommand.Execute(null);
        using var reopened = new EditorFixture(original);
        Check(!reopened.ViewModel.HasDraft);
        return Task.CompletedTask;
    }

    private static async Task TreeDebugSession()
    {
        var click = new MouseClickAction { X = -100, Y = 75, Breakpoint = true };
        var marker = new FlowAction { Kind = FlowKind.Log, Text = "continued" };
        var profile = new MacroProfile
        {
            Name = "Debug",
            Actions = [new FlowAction { Kind = FlowKind.SetVariable, Name = "count", Expression = "6 * 7" }, click, marker]
        };
        using var fixture = new EditorFixture(profile);
        using var capture = new ScreenCaptureService();
        using var images = new ImageMatchService(capture);
        var vm = fixture.ViewModel;
        var sender = new FakeInputSender();
        vm.Session.Prepare = macro => MacroExecutionPlan.TryCreate(macro, [macro], [], _ => "", out var plan, out var error)
            ? plan : throw new InvalidOperationException(error);
        vm.Session.CreateExecutor = () => new MacroExecutor(images, capture, new MacroInputService(sender));
        vm.StopGesture = "F8";
        var console = new MacroEditorView { DataContext = vm };
        Layout(console, 1120, 680);
        var pause = (Button)console.FindName("ConsolePauseButton");
        var quickStop = (Button)console.FindName("QuickStopButton");
        var strings = LocalizationService.Current;
        async Task Until(Func<bool> ready)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!ready() && !limit.IsCancellationRequested) await Task.Delay(20);
            Check(ready(), vm.StatusMessage + " " + vm.RunLog);
        }
        Check(!vm.ConsoleOpen && !vm.BreakpointsEnabled && !vm.QuickStopVisible);
        vm.ToggleConsoleCommand.Execute(null);
        Check(vm.ConsoleOpen && !vm.IsRunning && !vm.StepCommand.CanExecute(null));
        vm.BreakpointsEnabled = true;
        vm.RunCommand.Execute(null);
        await Until(() => vm.IsPaused && vm.SelectedAction == click);
        Check(vm.VariableWatch.Contains("42"), vm.VariableWatch);
        Check(vm.RunLog.Contains(strings.Format("TreeRunStarted", vm.Macro.Name)) &&
            vm.RunLog.Contains(strings.Format("TreeBreakpointHit", click.GetDescription())), vm.RunLog);
        Check(System.Text.RegularExpressions.Regex.IsMatch(vm.RunLog, @"^\[\d\d:\d\d:\d\d\] "));
        Check(!vm.RunCommand.CanExecute(null) && vm.PauseCommand.CanExecute(null) && vm.StepCommand.CanExecute(null));
        vm.BreakpointsEnabled = false;
        Check(vm.BreakpointsEnabled && !vm.QuickStopVisible);
        var step = (Button)console.FindName("ConsoleStepButton");
        await Until(() => Equals(pause.Content, strings.GetString("TreeContinue")) && step.IsEnabled);
        Layout(console, 700, 456);
        vm.StopGesture = "Ctrl + Alt + Shift + Num 9";
        await Task.Yield();
        Layout(console, 700, 456);
        var panel = (FrameworkElement)console.FindName("ConsolePanel");
        var log = (TextBox)console.FindName("ConsoleLog");
        PixelCheckInside(log, panel, "Paused console with a long stop hotkey");
        PixelCheckDisjoint([step, log], panel, "Paused console with a long stop hotkey");
        vm.StopGesture = "F8";
        Layout(console, 1120, 680);
        PixelSave(console, "macro-console-breakpoint.png", 96);
        Equal(0, sender.Batches.Count);
        vm.StepCommand.Execute(null);
        await Until(() => vm.IsPaused && vm.SelectedAction == marker);
        Check(vm.RunLog.Contains(strings.Format("TreeStepPaused", marker.GetDescription())), vm.RunLog);
        Equal(1, sender.Batches.Count);
        Equal((-100, 75), sender.Positions.Single());
        vm.PauseCommand.Execute(null);
        await Until(() => !vm.IsRunning);
        Check(vm.RunLog.Contains("continued"), vm.RunLog);
        vm.RunCommand.Execute(null);
        await Until(() => vm.IsPaused && vm.SelectedAction == click && vm.VariableWatch.Contains("42"));
        vm.ToggleConsoleCommand.Execute(null);
        await Until(() => PixelParticipates(quickStop) && quickStop.IsEnabled);
        Check(vm.QuickStopVisible && vm.IsPaused && quickStop.Command == vm.StopCommand);
        Check(quickStop.Content.ToString()!.Contains("F8"));
        quickStop.Command.Execute(null);
        await Until(() => !vm.IsRunning);
        Check(!vm.ConsoleOpen && !vm.QuickStopVisible && vm.RunLog.Contains(strings.GetString("TreeStopped")), vm.RunLog);
        Equal(1, sender.Batches.Count);
        var stoppedLog = vm.RunLog;
        vm.ToggleConsoleCommand.Execute(null);
        Equal(stoppedLog, vm.RunLog);
        vm.BreakpointsEnabled = false;
        vm.RunCommand.Execute(null);
        await Until(() => !vm.IsRunning);
        Check(vm.RunLog.Contains("continued") && !vm.RunLog.Contains(strings.GetString("TreeStopped")), vm.RunLog);
        Equal(2, sender.Batches.Count);
        console.DataContext = null;

        using var waiting = new EditorFixture(new MacroProfile { Name = "Manual", Actions = [new WaitAction { WaitSeconds = 5 }] });
        var manual = waiting.ViewModel;
        manual.Session.Prepare = vm.Session.Prepare;
        manual.Session.CreateExecutor = vm.Session.CreateExecutor;
        manual.RunCommand.Execute(null);
        Check(manual.IsRunning && !manual.StepCommand.CanExecute(null));
        manual.PauseCommand.Execute(null);
        Check(manual.IsPaused && manual.StepCommand.CanExecute(null));
        manual.PauseCommand.Execute(null);
        Check(!manual.IsPaused && !manual.StepCommand.CanExecute(null));
        manual.StopCommand.Execute(null);
        await Until(() => !manual.IsRunning);
        Check(manual.RunLog.Contains(strings.GetString("TreePaused")) &&
              manual.RunLog.Contains(strings.GetString("TreeResumed")), manual.RunLog);

        using var script = new EditorFixture(new MacroProfile { Name = "Error", Script = "log('first')\nerror('halt')" });
        var editor = script.ViewModel;
        editor.Session.Prepare = vm.Session.Prepare;
        editor.Session.CreateExecutor = vm.Session.CreateExecutor;
        var view = new MacroEditorView { DataContext = editor };
        Layout(view, 700, 500);
        editor.RunCommand.Execute(null);
        await Until(() => !editor.IsRunning);
        Check(editor.ScriptErrorLine == 2, editor.StatusMessage);
        Check(((TextBox)view.FindName("ScriptEditor")).SelectedText.StartsWith("error("));
        view.DataContext = null;
    }

    private static Task TreeNumberDrafts()
    {
        using var fixture = new EditorFixture();
        var vm = fixture.ViewModel;
        vm.AddLibraryCommand.Execute("Loop");
        var loop = vm.SelectedAction!;
        vm.NodeCount = "invalid";
        vm.AddWaitActionCommand.Execute(null);
        int saves = 0;
        vm.SaveCompleted += (_, _) => saves++;
        vm.SaveCommand.Execute(null);
        Check(vm.SelectedAction == loop && saves == 0);
        Equal("invalid", vm.NodeCount);
        vm.RunCommand.Execute(null);
        Check(vm.ConsoleOpen && !vm.IsRunning && vm.RunLog.Contains(vm.StatusMessage));
        Check(vm.RunLog.Contains(LocalizationService.Current.GetString("TreeNumberError")), vm.RunLog);
        vm.NodeCount = "0";
        vm.SaveCommand.Execute(null);
        Equal(1, saves);
        Equal(0, ((FlowAction)loop).Count);
        return Task.CompletedTask;
    }

    private static Task TreeControlBindings()
    {
        var strings = LocalizationService.Current;
        var language = strings.SelectedLanguage;
        try
        {
            foreach (var option in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            {
                strings.ApplyLanguage(option);
                using var fixture = new EditorFixture();
                var vm = fixture.ViewModel;
                vm.Recordings = [new Recording { Name = strings.GetString("TreeSaveReport") }];
                var view = new MacroEditorView { DataContext = vm };
                Layout(view, 700, 500);
                Check(!vm.LibraryOpen);
                ((Button)view.FindName("AddActionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(vm.LibraryOpen);
                var search = (TextBox)view.FindName("LibrarySearch");
                search.SetCurrentValue(TextBox.TextProperty, "FileLoop");
                Equal("FileLoop", vm.ActionLibrary.Single().Key);
                search.SetCurrentValue(TextBox.TextProperty, "");
                Check(vm.ActionLibrary.All(item => !item.Label.StartsWith("NodeKind", StringComparison.Ordinal)));
                vm.ExampleCommand.Execute("Report");
                var branch = vm.Actions[1];
                var image = (FindImageAction)vm.Actions[0];
                Equal(3, image.Attempts);
                Equal(1000, image.RetryIntervalMs);
                Equal("SaveResult", image.Operation);
                Layout(view, 1120, 740);
                var playback = (ComboBox)view.FindName("PlaybackSelector");
                vm.SelectedAction = branch.Children[1];
                Layout(view, 1120, 740);
                Check(Descendants<TextBlock>(playback).Any(t => t.Text == vm.Recordings.Single().Name));
                vm.SelectedAction = branch;
                Layout(view, 1120, 740);
                Check(vm.Variables.Any(v => v.Reference == "result.found"));
                var insertion = (ComboBox)view.FindName("InsertCombo");
                Check(Descendants<TextBlock>(insertion).Any(t => t.Text == strings.GetString("TreeAfter")));
                var expression = (TextBox)view.FindName("ExpressionEditor");
                Equal("result.found", expression.Text);
                expression.SetCurrentValue(TextBox.TextProperty, "result.found and result.count == 1");
                Equal(expression.Text, ((FlowAction)branch).Expression);
                var click = branch.Children[0];
                vm.SelectedAction = click;
                Check(vm.AvailablePositionVariables.Contains("result.position"));
                vm.BreakpointCommand.Execute(null);
                Check(click.Breakpoint);
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Render(view, $"tree-editor-{option}.png", 1120, 740);
                vm.SelectedAction = image;
                vm.RemoveActionCommand.Execute(null);
                vm.SaveCommand.Execute(null);
                Check(ReferenceEquals(branch, vm.SelectedAction), vm.StatusMessage);
                Check(vm.StatusMessage.Contains("result"), vm.StatusMessage);
                vm.CancelCommand.Execute(null);
                view.DataContext = null;
            }
        }
        finally { strings.ApplyLanguage(language); }
        return Task.CompletedTask;
    }
}
