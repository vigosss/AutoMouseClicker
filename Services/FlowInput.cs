using System.Diagnostics;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Input ownership lasts for one macro run, across its child nodes and called macros.</summary>
internal sealed class FlowInput(IMacroInputSender sender, IWindowInputPlatform? windows = null)
{
    private const uint Unicode = 0x0004;
    private readonly record struct Control(uint Type, uint Code, uint Flags = 0);
    private readonly Dictionary<Control, Win32Api.INPUT> _pending = new();
    private readonly Dictionary<WindowBinding, WindowTarget> _targets = new();

    public async Task ExecuteAsync(FlowAction action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!MacroActionValidator.TryValidate(action, out var error))
            throw new ArgumentException(error, nameof(action));
        var target = action.Window == null ? null : Target(action.Window);
        switch (action.Kind)
        {
            case FlowKind.BackgroundClick:
                await target!.ClickAsync(action.X, action.Y, action.Button, action.IntervalMs, token).ConfigureAwait(false);
                break;
            case FlowKind.MouseMove:
                Move(target, action.X, action.Y, token);
                break;
            case FlowKind.MouseDown:
            case FlowKind.MouseUp:
                Move(target, action.X, action.Y, token);
                Button(action.Button, action.Kind == FlowKind.MouseUp);
                break;
            case FlowKind.Wheel:
                Move(target, action.X, action.Y, token);
                Send(Mouse(Win32Api.MOUSEEVENTF_WHEEL, unchecked((uint)action.WheelDelta)));
                break;
            case FlowKind.Drag:
                Move(target, action.X, action.Y, token);
                Button(action.Button, false);
                try { await DragAsync(action, target, token).ConfigureAwait(false); }
                finally { Button(action.Button, true); }
                break;
            case FlowKind.KeyDown:
            case FlowKind.KeyUp:
                target?.CheckForeground();
                var key = new Control(Win32Api.INPUT_KEYBOARD, action.VirtualKey, action.IsExtendedKey ? 1u : 0u);
                var flags = (action.ScanCode == 0 ? 0u : Win32Api.KEYEVENTF_SCANCODE)
                    | (action.IsExtendedKey ? Win32Api.KEYEVENTF_EXTENDEDKEY : 0u);
                var input = Key(action.ScanCode == 0 ? action.VirtualKey : 0, action.ScanCode, flags);
                if (action.Kind == FlowKind.KeyDown) Press(key, input, KeyUp(input));
                else Release(key, KeyUp(input));
                break;
            case FlowKind.InputText:
                await TextAsync(action, target, token).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        token.ThrowIfCancellationRequested();
    }

    private WindowTarget Target(WindowBinding binding)
    {
        if (!_targets.TryGetValue(binding, out var target))
            _targets.Add(binding, target = new WindowTarget(binding, windows));
        return target;
    }

    private void Move(WindowTarget? target, int x, int y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var client = (X: x, Y: y);
        if (target != null)
        {
            var point = target.ForegroundPoint(x, y);
            (x, y) = (point.X, point.Y);
        }
        if (!sender.SetCursorPosition(x, y))
            throw new InvalidOperationException(LocalizationService.Current.Format("MacroInputMoveFailed", x, y));
        target?.RecheckForeground(client.X, client.Y, x, y);
        token.ThrowIfCancellationRequested();
    }

    private async Task DragAsync(FlowAction action, WindowTarget? target, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < action.IntervalMs)
        {
            var remaining = action.IntervalMs - clock.ElapsedMilliseconds;
            await Task.Delay((int)Math.Clamp(remaining, 1, 12), token).ConfigureAwait(false);
            var fraction = clock.Elapsed.TotalMilliseconds / action.IntervalMs;
            if (fraction >= 1) break;
            var x = (int)Math.Round(action.X + (action.EndX - (double)action.X) * fraction);
            var y = (int)Math.Round(action.Y + (action.EndY - (double)action.Y) * fraction);
            Move(target, x, y, token);
        }
        Move(target, action.EndX, action.EndY, token);
    }

    private async Task TextAsync(FlowAction action, WindowTarget? target, CancellationToken token)
    {
        var first = true;
        foreach (var rune in action.Text.EnumerateRunes())
        {
            if (!first && action.IntervalMs > 0)
                await Task.Delay(action.IntervalMs, token).ConfigureAwait(false);
            first = false;
            token.ThrowIfCancellationRequested();
            target?.CheckForeground();
            // KEYEVENTF_UNICODE consumes UTF-16 units. Never delay between surrogate halves.
            foreach (var unit in rune.ToString())
            {
                var control = new Control(Win32Api.INPUT_KEYBOARD, unit, Unicode);
                var input = Key(0, unit, Unicode);
                Press(control, input, KeyUp(input));
                Release(control, KeyUp(input));
            }
        }
    }

    private void Button(RecordedMouseButton button, bool release)
    {
        var (down, up) = button switch
        {
            RecordedMouseButton.Left => (Win32Api.MOUSEEVENTF_LEFTDOWN, Win32Api.MOUSEEVENTF_LEFTUP),
            RecordedMouseButton.Right => (Win32Api.MOUSEEVENTF_RIGHTDOWN, Win32Api.MOUSEEVENTF_RIGHTUP),
            RecordedMouseButton.Middle => (Win32Api.MOUSEEVENTF_MIDDLEDOWN, Win32Api.MOUSEEVENTF_MIDDLEUP),
            _ => throw new ArgumentOutOfRangeException(nameof(button))
        };
        var control = new Control(Win32Api.INPUT_MOUSE, down);
        if (release) Release(control, Mouse(up));
        else Press(control, Mouse(down), Mouse(up));
    }

    private void Press(Control control, Win32Api.INPUT input, Win32Api.INPUT release)
    {
        // Track before sending. If a sender throws we cannot know whether the press reached Windows.
        var added = _pending.TryAdd(control, release);
        if (sender.SendInputs([input]) == 1) return;
        if (added) _pending.Remove(control);
        throw InputFailure();
    }

    private void Release(Control control, Win32Api.INPUT fallback)
    {
        Send(_pending.GetValueOrDefault(control, fallback));
        _pending.Remove(control);
    }

    public void ReleaseAll()
    {
        List<Exception> failures = [];
        foreach (var (key, input) in _pending.Reverse().ToArray())
        {
            try { Release(key, input); }
            catch (Exception ex) { failures.Add(ex); }
        }
        _targets.Clear();
        if (failures.Count > 0)
            throw new AggregateException(LocalizationService.Current.GetString("InputReleaseFailed"), failures);
    }

    private void Send(Win32Api.INPUT input)
    {
        if (sender.SendInputs([input]) != 1) throw InputFailure();
    }

    private static InvalidOperationException InputFailure() =>
        new(LocalizationService.Current.GetString("InputSendFailed"));

    private static Win32Api.INPUT Mouse(uint flags, uint data = 0) => new()
    {
        type = Win32Api.INPUT_MOUSE,
        U = new Win32Api.InputUnion
        {
            mi = new Win32Api.MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = Win32Api.InputMarker }
        }
    };

    private static Win32Api.INPUT Key(uint vk, uint scan, uint flags) => new()
    {
        type = Win32Api.INPUT_KEYBOARD,
        U = new Win32Api.InputUnion
        {
            ki = new Win32Api.KEYBDINPUT
            {
                wVk = (ushort)vk, wScan = (ushort)scan, dwFlags = flags, dwExtraInfo = Win32Api.InputMarker
            }
        }
    };

    private static Win32Api.INPUT KeyUp(Win32Api.INPUT key)
    {
        key.U.ki.dwFlags |= Win32Api.KEYEVENTF_KEYUP;
        return key;
    }
}
