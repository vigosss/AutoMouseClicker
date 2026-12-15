using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

public interface IRecordingCaptureService : IDisposable
{
    event Action<int>? OnActionRecorded;
    void SetWindow(WindowBinding? window)
    {
        if (window != null) throw new NotSupportedException(LocalizationService.Current.GetString("InputChooseWindow"));
    }
    void StartRecording();
    void PauseRecording();
    void PauseAtControl(int timestamp, uint virtualKey) => PauseRecording();
    void ResumeRecording();
    List<RecordedAction> StopRecording();
}

public sealed class GlobalHookService : IRecordingCaptureService
{
    private IntPtr _mouseHook, _keyboardHook;
    private readonly Win32Api.HookProc _mouseProc, _keyboardProc;
    private readonly Stopwatch _clock = new();
    private readonly List<RecordedAction> _actions = new();
    private readonly HashSet<uint> _recordedModifiers = [];
    private long _lastTime;
    private WindowTarget? _target;
    private readonly IWindowInputPlatform? _windows;
    private int _lastX, _lastY;
    private bool _hasMouse, _paused;
    public bool RecordMouseMove { get; set; } = true;
    public bool RecordKeyboard { get; set; } = true;
    public int MoveThreshold { get; set; } = 5;
    public Func<uint, bool>? IsControlKey { get; set; }
    public event Action<int>? OnActionRecorded;

    public GlobalHookService() : this(null) { }
    internal GlobalHookService(IWindowInputPlatform? windows)
    {
        _windows = windows;
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
    }
    public void SetWindow(WindowBinding? window)
    {
        if (_mouseHook != IntPtr.Zero) throw new InvalidOperationException();
        _target = window == null ? null : new WindowTarget(window, _windows);
    }
    public void StartRecording()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _actions.Clear(); _recordedModifiers.Clear(); _lastTime = 0; _hasMouse = false; _paused = false; _clock.Restart();
        var module = Win32Api.GetModuleHandle(null);
        _mouseHook = Win32Api.SetWindowsHookEx(Win32Api.WH_MOUSE_LL, _mouseProc, module, 0);
        _keyboardHook = Win32Api.SetWindowsHookEx(Win32Api.WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
        {
            StopRecording();
            throw new InvalidOperationException(LocalizationService.Current.GetString("InputCaptureFailed"));
        }
    }
    public void PauseRecording() { _paused = true; _clock.Stop(); }
    public void PauseAtControl(int timestamp, uint virtualKey)
    {
        PauseRecording();
        var first = _actions.FindLastIndex(action => action.CaptureTimestamp == timestamp &&
            (virtualKey == 0 ? action.Type == RecordedActionType.MouseDown && action.Button == RecordedMouseButton.Left
                             : action.Type == RecordedActionType.KeyDown && action.VirtualKey == virtualKey));
        if (first < 0) return;
        for (var i = first; i < _actions.Count; i++)
            _lastTime -= _actions[i].DelayBeforeTicks ?? _actions[i].DelayBeforeMs * TimeSpan.TicksPerMillisecond;
        _actions.RemoveRange(first, _actions.Count - first);
        OnActionRecorded?.Invoke(_actions.Count);
    }
    public void ResumeRecording() { _clock.Start(); _paused = false; }
    public List<RecordedAction> StopRecording()
    {
        if (_mouseHook != IntPtr.Zero) Win32Api.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) Win32Api.UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = IntPtr.Zero; _clock.Stop();
        return _actions.Select(a => a.Clone()).ToList();
    }
    private void Add(RecordedAction action)
    {
        var now = _clock.Elapsed.Ticks;
        var ticks = Math.Max(0, now - _lastTime);
        action.DelayBeforeMs = ticks / TimeSpan.TicksPerMillisecond;
        action.DelayBeforeTicks = ticks;
        _lastTime = now;
        _actions.Add(action);
        OnActionRecorded?.Invoke(_actions.Count);
    }
    private IntPtr MouseCallback(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && !_paused) CaptureMouse(wp.ToInt32(), Marshal.PtrToStructure<Win32Api.MSLLHOOKSTRUCT>(lp));
        return Win32Api.CallNextHookEx(_mouseHook, code, wp, lp);
    }

    internal void CaptureMouse(int message, Win32Api.MSLLHOOKSTRUCT data)
    {
        if (data.dwExtraInfo == Win32Api.InputMarker || (data.flags & 1) != 0) return;
        var type = message switch
        {
            Win32Api.WM_MOUSEMOVE => RecordedActionType.MouseMove,
            Win32Api.WM_MOUSEWHEEL => RecordedActionType.MouseWheel,
            Win32Api.WM_LBUTTONDOWN or Win32Api.WM_RBUTTONDOWN or Win32Api.WM_MBUTTONDOWN => RecordedActionType.MouseDown,
            Win32Api.WM_LBUTTONUP or Win32Api.WM_RBUTTONUP or Win32Api.WM_MBUTTONUP => RecordedActionType.MouseUp,
            _ => (RecordedActionType?)null
        };
        if (type == null || type == RecordedActionType.MouseMove && !RecordMouseMove) return;
        var point = new System.Drawing.Point(data.pt.X, data.pt.Y);
        if (_target != null && !_target.TryCapture(point, out point)) return;
        if (type == RecordedActionType.MouseMove && _hasMouse &&
            Math.Abs((long)point.X - _lastX) < MoveThreshold && Math.Abs((long)point.Y - _lastY) < MoveThreshold) return;
        (_lastX, _lastY, _hasMouse) = (point.X, point.Y, true);
        Add(new RecordedAction
        {
            CaptureTimestamp = unchecked((int)data.time), Type = type.Value, X = point.X, Y = point.Y,
            WheelDelta = type == RecordedActionType.MouseWheel ? (short)(data.mouseData >> 16) : 0,
            Button = message switch
            {
                Win32Api.WM_LBUTTONDOWN or Win32Api.WM_LBUTTONUP => RecordedMouseButton.Left,
                Win32Api.WM_RBUTTONDOWN or Win32Api.WM_RBUTTONUP => RecordedMouseButton.Right,
                Win32Api.WM_MBUTTONDOWN or Win32Api.WM_MBUTTONUP => RecordedMouseButton.Middle,
                _ => RecordedMouseButton.None
            }
        });
    }

    private IntPtr KeyboardCallback(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && !_paused && RecordKeyboard)
            CaptureKey(wp.ToInt32(), Marshal.PtrToStructure<Win32Api.KBDLLHOOKSTRUCT>(lp));
        return Win32Api.CallNextHookEx(_keyboardHook, code, wp, lp);
    }

    internal void CaptureKey(int message, Win32Api.KBDLLHOOKSTRUCT data)
    {
        if (data.dwExtraInfo == Win32Api.InputMarker || (data.flags & 0x10) != 0 ||
            IsControlKey?.Invoke(data.vkCode) == true || _target is { AcceptsKeyboard: false }) return;
        if (message is not (Win32Api.WM_KEYDOWN or Win32Api.WM_SYSKEYDOWN or Win32Api.WM_KEYUP or Win32Api.WM_SYSKEYUP)) return;
        var down = message is Win32Api.WM_KEYDOWN or Win32Api.WM_SYSKEYDOWN;
        // The starting shortcut's modifiers were pressed before these hooks were installed.
        // Capturing their releases would release a modifier this recording never held.
        if (data.vkCode is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5)
        {
            if (down) _recordedModifiers.Add(data.vkCode);
            else if (!_recordedModifiers.Remove(data.vkCode)) return;
        }
        Add(new RecordedAction
        {
            CaptureTimestamp = unchecked((int)data.time),
            Type = down ? RecordedActionType.KeyDown : RecordedActionType.KeyUp,
            VirtualKey = data.vkCode, ScanCode = data.scanCode, IsExtendedKey = (data.flags & 1) != 0,
            KeyName = KeyInterop.KeyFromVirtualKey((int)data.vkCode).ToString()
        });
    }
    public void Dispose() => StopRecording();
}
