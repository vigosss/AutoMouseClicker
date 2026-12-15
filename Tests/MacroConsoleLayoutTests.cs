using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Macros;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static Task MacroConsoleLayout()
    {
        var strings = LocalizationService.Current;
        var previous = strings.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.SimplifiedChinese, AppLanguage.English })
            {
                strings.ApplyLanguage(language);
                foreach (var dpi in new[] { 96, 120, 144, 192 })
                foreach (var (width, height) in new[] { (700, 500), (1120, 740) })
                    CheckMacroConsoleLayout(width, height, dpi, $"{language} {width}×{height} at {dpi} DPI");
            }
        }
        finally { strings.ApplyLanguage(previous); }
        return Task.CompletedTask;
    }

    private static void CheckMacroConsoleLayout(int width, int height, int dpi, string scenario)
    {
        using var fixture = new EditorFixture(new MacroProfile { Name = "Console", Actions = [new WaitAction()] });
        var vm = fixture.ViewModel;
        vm.StopGesture = "F8";
        var starts = 0;
        vm.Session.Prepare = _ =>
        {
            starts++;
            throw new InvalidOperationException("Layout controls must never execute a macro.");
        };
        vm.SelectedAction = vm.Actions[0];
        vm.LibraryOpen = false;
        var view = new MacroEditorView { DataContext = vm };
        // Measure the editor inside its actual title bar and frame, including at minimum size.
        var window = new Window
        {
            Style = (Style)Application.Current.FindResource("PixelWindow"),
            Width = width, Height = height, MinWidth = 700, MinHeight = 500, Content = view
        };
        try
        {
            var root = PixelWindowRoot(window);
            PixelLayout(root, width, height, dpi);
            T Find<T>(string name) where T : FrameworkElement => view.FindName(name) as T
                ?? throw new InvalidOperationException($"{scenario}: missing {name}.");
            var editor = Find<Grid>("VisualEditor");
            var actions = Find<ListBox>("ActionListBox");
            var properties = Find<ScrollViewer>("ActionPropertiesScrollViewer");
            var toggle = Find<Button>("ConsoleButton");
            var quickStop = Find<Button>("QuickStopButton");
            var panel = Find<PixelBorder>("ConsolePanel");
            var thumb = Find<Thumb>("ConsoleResizeThumb");
            var run = Find<Button>("ConsoleRunButton");
            var pause = Find<Button>("ConsolePauseButton");
            var stop = Find<Button>("ConsoleStopButton");
            var debug = Find<CheckBox>("ConsoleDebugCheck");
            var step = Find<Button>("ConsoleStepButton");
            var close = Find<Button>("ConsoleCloseButton");
            var log = Find<TextBox>("ConsoleLog");
            var variables = Find<TextBox>("ConsoleVariables");
            FrameworkElement[] controls = [run, pause, stop, debug, step, close, log, variables];

            void Refresh()
            {
                root.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Layout(root, width, height);
            }

            void CheckLayout(bool open, string phase)
            {
                var context = $"{scenario}, {phase}";
                Refresh();
                Check(starts == 0 && !vm.IsRunning && !vm.Session.IsRunning, context + ": unexpected execution.");
                Check(vm.ConsoleOpen == open && PixelParticipates(panel) == open && PixelParticipates(thumb) == open,
                    context + ": console and resize handle must open and collapse together.");
                Check(!PixelParticipates(quickStop), context + ": quick stop should be hidden while idle.");
                Check(PixelParticipates(toggle) && toggle.IsEnabled, context + ": missing console toggle.");
                Check(PixelParticipates(editor) && editor.ActualHeight >= 140 &&
                    PixelParticipates(actions) && actions.ActualHeight >= 18 &&
                    PixelParticipates(properties) && properties.ActualHeight > 0,
                    $"{context}: editor {editor.RenderSize}, actions {actions.RenderSize}, properties {properties.RenderSize}.");
                PixelCheckInside(editor, view, context);
                PixelCheckInside(actions, editor, context);
                PixelCheckInside(properties, editor, context);

                var footer = Descendants<Button>(view).Where(b => PixelParticipates(b) &&
                    !editor.IsAncestorOf(b) && !panel.IsAncestorOf(b)).ToArray();
                Check(footer.Contains(toggle) && footer.Any(b => b.Command == vm.SaveCommand) &&
                    footer.Any(b => b.Command == vm.CancelCommand), context + ": missing footer actions.");
                foreach (var button in footer) PixelCheckInside(button, view, context);
                PixelCheckDisjoint(footer.Cast<FrameworkElement>().Concat([editor, thumb, panel]), view, context);
                foreach (var control in footer.Cast<FrameworkElement>().Concat(controls).Where(PixelParticipates))
                    foreach (var label in Descendants<TextBlock>(control).Where(PixelParticipates))
                        PixelCheckText(label, context, requireFullWidth: true);
                if (!open) return;

                PixelCheckInside(panel, view, context);
                PixelCheckInside(thumb, view, context);
                Check(PixelBounds(thumb, view).Bottom <= PixelBounds(panel, view).Top + .5,
                    context + ": drag handle must sit above the console.");
                foreach (var control in controls)
                {
                    Check(PixelParticipates(control), $"{context}: {control.Name} is hidden.");
                    PixelCheckInside(control, panel, context + " " + control.Name);
                }
                PixelCheckDisjoint(controls, panel, context);
                Check(run.Command == vm.RunCommand && pause.Command == vm.PauseCommand &&
                    stop.Command == vm.StopCommand && step.Command == vm.StepCommand,
                    context + ": console controls must bind to the editor session.");
                Check(run.IsEnabled && !pause.IsEnabled && !step.IsEnabled && !stop.IsEnabled,
                    context + ": incorrect idle controls.");
            }

            void Toggle(Button button, bool open)
            {
                Check(button.Command == vm.ToggleConsoleCommand && button.IsEnabled, scenario + ": invalid console command.");
                vm.ToggleConsoleCommand.Execute(button.CommandParameter);
                CheckLayout(open, button.Name);
            }

            void Drag(double delta)
            {
                thumb.RaiseEvent(new DragDeltaEventArgs(0, delta) { RoutedEvent = Thumb.DragDeltaEvent });
                CheckLayout(true, $"drag {delta}");
            }

            CheckLayout(false, "initial");
            var fullHeight = editor.ActualHeight;
            Toggle(toggle, true);
            if (dpi == 96) PixelSave(root, $"macro-console-{LocalizationService.Current.SelectedLanguage}-{width}.png", dpi);
            Check(editor.ActualHeight < fullHeight, scenario + ": opening must reserve space for the console.");
            var initialDebug = vm.BreakpointsEnabled;
            debug.SetCurrentValue(ToggleButton.IsCheckedProperty, !initialDebug);
            Refresh();
            Check(vm.BreakpointsEnabled != initialDebug, scenario + ": breakpoint checkbox did not update the editor.");

            vm.StopGesture = "Ctrl + Alt + Shift + Num 9";
            Drag(10_000);
            var small = panel.ActualHeight;
            var available = editor.ActualHeight;
            Drag(-10_000);
            Check(panel.ActualHeight > small + 1 && editor.ActualHeight < available - 1,
                $"{scenario}: dragging up must expand the console, got {small} → {panel.ActualHeight}.");
            Toggle(close, false);
            Check(Math.Abs(fullHeight - editor.ActualHeight) < 1, scenario + ": closing must restore the editor area.");
            Toggle(toggle, true);
            Toggle(toggle, false);
            PixelCheckNeverShown(window);
        }
        finally
        {
            view.DataContext = null;
            window.Content = null;
            window.Close();
        }
    }
}
