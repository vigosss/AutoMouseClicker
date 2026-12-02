using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Macros;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static async Task ClickHoldInput()
    {
        foreach (var right in new[] { false, true })
        {
            var clock = Stopwatch.StartNew();
            var sentAt = new List<TimeSpan>();
            var sender = new FakeInputSender
            {
                OnSend = (_, inputs) =>
                {
                    sentAt.Add(clock.Elapsed);
                    return (uint)inputs.Length;
                }
            };
            await new MacroInputService(sender).ClickAsync(-80, 20, right, default, 80);
            Equal(2, sender.Batches.Count);
            var down = sender.Batches[0].Single().U.mi;
            var up = sender.Batches[1].Single().U.mi;
            Equal(right ? Win32Api.MOUSEEVENTF_RIGHTDOWN : Win32Api.MOUSEEVENTF_LEFTDOWN, down.dwFlags);
            Equal(right ? Win32Api.MOUSEEVENTF_RIGHTUP : Win32Api.MOUSEEVENTF_LEFTUP, up.dwFlags);
            Equal(Win32Api.InputMarker, down.dwExtraInfo);
            Equal(Win32Api.InputMarker, up.dwExtraInfo);
            Check((sentAt[1] - sentAt[0]).TotalMilliseconds >= 60, "Button up arrived before the hold elapsed");
        }

        var interrupted = new FakeInputSender();
        using var stop = new CancellationTokenSource();
        var held = new MacroInputService(interrupted).ClickAsync(1, 2, false, stop.Token, 60_000);
        Equal(1, interrupted.Batches.Count);
        stop.Cancel();
        await Throws<OperationCanceledException>(() => held);
        Equal(2, interrupted.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, interrupted.Batches[1].Single().U.mi.dwFlags);

        var failed = new FakeInputSender { OnSend = (i, _) => i == 1 ? 0u : 1u };
        await Throws<InvalidOperationException>(() => new MacroInputService(failed).ClickAsync(0, 0, true, default, 1));
        Equal(3, failed.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_RIGHTUP, failed.Batches[2].Single().U.mi.dwFlags);

        using var cancelOnDown = new CancellationTokenSource();
        var interruptedRelease = new FakeInputSender
        {
            OnSend = (index, _) =>
            {
                if (index == 0) cancelOnDown.Cancel();
                return index == 1 ? 0u : 1u;
            }
        };
        await Throws<InvalidOperationException>(() =>
            new MacroInputService(interruptedRelease).ClickAsync(1, 2, false, cancelOnDown.Token, 60_000));
        Equal(3, interruptedRelease.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, interruptedRelease.Batches[2].Single().U.mi.dwFlags);

        var invalid = new FakeInputSender();
        foreach (var duration in new[] { -1, MacroActionValidator.MaximumClickHoldMs + 1 })
            await Throws<ArgumentOutOfRangeException>(() => new MacroInputService(invalid).ClickAsync(1, 2, false, default, duration));
        Equal(0, invalid.Positions.Count);
        Equal(0, invalid.Batches.Count);
    }

    private static async Task ClickHoldMacro()
    {
        using var image = new ImageExecutionFixture();
        image.Action.Operation = "RightClick";
        image.Action.HoldDurationMs = 5;
        Check((await image.Run(image.Action)).Success);
        Equal(2, image.Sender.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_RIGHTUP, image.Sender.Batches[1].Single().U.mi.dwFlags);

        using var color = new ColorMacroFixture(_ => 1);
        var matched = ColorStep(ColorOperation.Click);
        matched.HoldDurationMs = 5;
        var variable = ClickColorVariable();
        variable.HoldDurationMs = 5;
        var fixedPoint = new MouseClickAction { X = 9, Y = 12, Operation = "RightClick", HoldDurationMs = 5 };
        var result = await color.Run(new() { Actions = [matched, ColorStep(), variable, fixedPoint] });
        Check(result.Success);
        Equal(6, color.Sender.Batches.Count);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, color.Sender.Batches[1].Single().U.mi.dwFlags);
        Equal(Win32Api.MOUSEEVENTF_LEFTUP, color.Sender.Batches[3].Single().U.mi.dwFlags);
        Equal(Win32Api.MOUSEEVENTF_RIGHTUP, color.Sender.Batches[5].Single().U.mi.dwFlags);
        Check(color.Sender.Positions.SequenceEqual([(-89, 21), (-89, 21), (9, 12)]));
    }

    private static Task ClickHoldEditor()
    {
        const string legacy = """
            {"Actions":[{"Type":"MouseClick"},{"Type":"FindImage","ImagePath":"button.png"},{"Type":"FindColor"}]}
            """;
        var options = JsonOptions();
        var macro = JsonSerializer.Deserialize<MacroProfile>(legacy, options)!;
        using var fixture = new EditorFixture(macro);
        var vm = fixture.ViewModel;
        var view = new MacroEditorView { DataContext = vm };
        var panel = (StackPanel)view.FindName("ClickHoldPanel");
        var box = (TextBox)view.FindName("ClickHoldBox");
        int saved = 0;
        vm.SaveCompleted += (_, _) => saved++;
        foreach (var action in vm.Actions.Cast<ClickableMacroAction>())
        {
            Equal(0, action.HoldDurationMs);
            var invalid = (ClickableMacroAction)action.Clone();
            invalid.HoldDurationMs = MacroActionValidator.MaximumClickHoldMs + 1;
            Check(!MacroActionValidator.TryValidate(invalid, out _));
            vm.SelectedAction = action;
            Layout(view, 700, 500);
            Equal(Visibility.Visible, panel.Visibility);
            box.SetCurrentValue(TextBox.TextProperty, "80");
            box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Equal(80, action.HoldDurationMs);
        }
        vm.SelectedAction = vm.Actions[1];
        vm.ClickHoldText = "1.5";
        vm.SelectedAction = vm.Actions[0];
        vm.SaveCommand.Execute(null);
        Equal(0, saved);
        Equal(vm.Actions[1], vm.SelectedAction);
        vm.Operation = "MoveTo";
        Layout(view, 700, 500);
        Equal(Visibility.Collapsed, panel.Visibility);
        vm.SaveCommand.Execute(null);
        Equal(1, saved);
        vm.Operation = "Click";
        vm.ClickHoldText = "80";
        vm.SelectedAction = vm.Actions[2];
        vm.ColorOperationValue = ColorOperation.MoveTo;
        Layout(view, 700, 500);
        Equal(Visibility.Collapsed, panel.Visibility);
        vm.SaveCommand.Execute(null);
        Equal(2, saved);
        view.DataContext = null;

        var copy = JsonSerializer.Deserialize<MacroProfile>(JsonSerializer.Serialize(vm.Macro.DeepClone(), options), options)!;
        Check(copy.Actions.Cast<ClickableMacroAction>().All(action => action.HoldDurationMs == 80));
        return Task.CompletedTask;
    }
}
