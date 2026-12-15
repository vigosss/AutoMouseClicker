using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static Task RecordingActionHints()
    {
        // Keep registration and input local to the fixture, including the fallback path.
        uint availableKey = 0;
        var hotkeys = new HotkeyService((_, _, _, key) => key == availableKey, (_, _) => true);
        var settings = new AppSettings();
        settings.Hotkeys.ToggleExecution = new HotkeyGesture { Modifiers = HotkeyModifierKeys.Control, VirtualKey = 'R' };
        using var app = new ScheduledApp(hotkeys, settings);
        app.Vm.CurrentTabIndex = 2;
        var page = app.Vm.RecordingPageViewModel;
        void CheckAction(bool enabled, string? key = null)
        {
            Equal(enabled, page.PrimaryActionCommand.CanExecute(null));
            if (key == null) Equal(page.StartButtonText, page.PrimaryActionText);
            else Check(page.PrimaryActionText.Contains(key), page.PrimaryActionText);
        }

        CheckAction(true);
        Check(!app.Vm.RegisterHotkey(1));
        CheckAction(true);
        availableKey = HotkeyGesture.F8VirtualKey;
        Check(app.Vm.RegisterHotkey(1));
        CheckAction(true, "F8");
        void PressRegisteredKey() => app.Vm.HandleHotkeyMessage(Win32Api.WM_HOTKEY, hotkeys.CurrentHotkeyId,
            (nint)((hotkeys.CurrentKey << 16) | (uint)hotkeys.CurrentModifiers));
        PressRegisteredKey();
        Check(page.IsRecording);
        CheckAction(true, "F8");
        PressRegisteredKey();
        Check(page.IsIdle);
        availableKey = 'R';
        Check(app.Vm.RegisterHotkey(1));
        CheckAction(true, "Ctrl+R");
        app.Vm.UnregisterHotkey();
        CheckAction(true);
        page.ActiveHotkey = "F8";
        Check(page.BindWindowCommand.CanExecute(null) && !page.UnbindWindowCommand.CanExecute(null));
        var original = InputWindows.Binding with { Dpi = 144 };
        page.SetWindow(original);
        Check(page.UnbindWindowCommand.CanExecute(null));
        Equal(original.ToString(), page.TargetSummary);

        page.SelectedRecording = page.Recordings.Single();
        Check(!page.BindWindowCommand.CanExecute(null) && !page.UnbindWindowCommand.CanExecute(null));
        page.SetWindow(original);
        Check(page.TargetWindow == null, "Desktop recordings must retain desktop coordinates.");
        CheckAction(true, "F8");
        var notified = false;
        page.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(page.PrimaryActionText)) notified = true;
        };
        page.LoopCountText = "0";
        Check(notified, "Invalid options must refresh the displayed action.");
        CheckAction(false);
        page.LoopCountText = "1";
        CheckAction(true, "F8");

        page.AddImported(new Recording { Name = "Empty" });
        page.SelectedRecording = page.Recordings.Last();
        CheckAction(false);
        var client = new Recording
        {
            Name = "Window", Window = original, Actions = CreateRecordingActions(1), Hotkey = HotkeyGesture.Default
        };
        page.AddImported(client);
        page.SelectedRecording = page.Recordings.Last();
        page.ActiveHotkey = null;
        CheckAction(true); // An item shortcut is not the global shortcut.
        Check(page.BindWindowCommand.CanExecute(null) && !page.UnbindWindowCommand.CanExecute(null));
        var replacement = original with { Title = "New orders", Dpi = 96 };
        page.SetWindow(replacement);
        page.SetWindow(null);
        Equal(replacement with { Dpi = original.Dpi }, page.TargetWindow);
        Equal(page.TargetWindow, page.Storage.LoadAll().Single(item => item.Id == client.Id).Window);

        page.ClearSelectionCommand.Execute(null);
        Equal(original, page.TargetWindow);
        page.UnbindWindowCommand.Execute(null);
        Check(page.TargetWindow == null && !page.UnbindWindowCommand.CanExecute(null));
        return Task.CompletedTask;
    }
}
