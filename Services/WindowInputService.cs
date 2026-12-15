using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Views.ImageMatching;

namespace Ming_AutoClicker.Services;

public readonly record struct MessagePoint(nint Handle, int X, int Y);

/// <summary>All window I/O, including message dispatch, can be replaced for deterministic tests.</summary>
public interface IWindowInputPlatform
{
    IReadOnlyList<ImageWindowInfo> GetWindows();
    bool TryGetClient(nint handle, out Rectangle bounds, out double dpi);
    bool IsForeground(nint handle);
    bool IsAtPoint(nint handle, Point screenPoint);
    MessagePoint ChildAt(nint handle, Point screenPoint);
    bool Post(nint root, nint target, int message, int flags, int coordinates);
}

public static class WindowInputService
{
    public static WindowBinding? PickWindow(System.Windows.Window? owner = null)
    {
        var picker = new ImageWindowSelectWindow("InputChooseWindowHint")
        {
            Owner = owner ?? System.Windows.Application.Current?.MainWindow
        };
        return picker.ShowDialog() == true && picker.SelectedWindow is { } selected
            ? WindowBinding.From(selected) : null;
    }

    public static void CheckForeground(WindowBinding window) => new WindowTarget(window).CheckForeground();

    public static (int X, int Y) CheckForeground(WindowBinding window, int x, int y)
    {
        var point = new WindowTarget(window).ForegroundPoint(x, y);
        return (point.X, point.Y);
    }

    public static Task ClickAsync(WindowBinding window, int x, int y, bool rightButton,
        int holdDurationMs, CancellationToken cancellationToken) =>
        new WindowTarget(window).ClickAsync(x, y, rightButton ? RecordedMouseButton.Right : RecordedMouseButton.Left,
            holdDurationMs, cancellationToken);
}

/// <summary>Pin a unique top-level HWND for the session and re-read its client origin on every input.</summary>
public sealed class WindowTarget
{
    private readonly IWindowInputPlatform _platform;
    private readonly nint _handle;
    private readonly WindowBinding _window;

    public WindowTarget(WindowBinding window, IWindowInputPlatform? platform = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        if (!window.IsValid) throw Missing();
        _platform = platform ?? new NativeWindowInput(window);
        var matches = _platform.GetWindows().Where(w =>
            string.Equals(w.ProcessName, window.ProcessName, StringComparison.OrdinalIgnoreCase)
            && w.Title == window.Title && w.ClassName == window.ClassName).Take(2).ToArray();
        if (matches.Length > 1) throw new InvalidOperationException(Text("ImageScopeMultipleWindows"));
        if (matches.Length == 0 || matches[0].Handle == 0 ||
            (window.SelectedHandle != 0 && matches[0].Handle != window.SelectedHandle)) throw Missing();
        _handle = matches[0].Handle;
        Bounds(out _);
    }

    private static string Text(string key) => LocalizationService.Current.GetString(key);
    private InvalidOperationException Missing() =>
        new(LocalizationService.Current.Format("InputMissingWindow", _window.Title));

    private Rectangle Bounds(out double scale)
    {
        if (!_platform.TryGetClient(_handle, out var bounds, out var dpi)
            || bounds.Width <= 0 || bounds.Height <= 0 || !(dpi is >= 48 and <= 960)) throw Missing();
        scale = dpi / _window.Dpi;
        return bounds;
    }

    private Point Map(int x, int y)
    {
        var bounds = Bounds(out var scale);
        var dx = Math.Round(x * scale);
        var dy = Math.Round(y * scale);
        if (x < 0 || y < 0 || dx >= bounds.Width || dy >= bounds.Height)
            throw new InvalidOperationException(Text("InputOutsideClient"));
        return new Point(checked(bounds.Left + (int)dx), checked(bounds.Top + (int)dy));
    }

    public Point ClientPoint(int screenX, int screenY)
    {
        var bounds = Bounds(out var scale);
        if (!bounds.Contains(screenX, screenY) || !_platform.IsAtPoint(_handle, new Point(screenX, screenY)))
            throw new InvalidOperationException(Text("InputOutsideClient"));
        return new Point((int)Math.Round((screenX - bounds.Left) / scale),
            (int)Math.Round((screenY - bounds.Top) / scale));
    }

    // Hook callbacks discard unrelated input. Never let a missing window escape a native callback.
    public bool TryCapture(Point screen, out Point client)
    {
        client = default;
        if (!_platform.IsForeground(_handle) || !_platform.IsAtPoint(_handle, screen)) return false;
        if (!_platform.TryGetClient(_handle, out var bounds, out var dpi)
            || !bounds.Contains(screen) || !(dpi is >= 48 and <= 960)) return false;
        client = new Point((int)Math.Round((screen.X - bounds.Left) * _window.Dpi / dpi),
            (int)Math.Round((screen.Y - bounds.Top) * _window.Dpi / dpi));
        return true;
    }

    public bool AcceptsKeyboard => _platform.IsForeground(_handle)
        && _platform.TryGetClient(_handle, out _, out _);

    public void CheckForeground()
    {
        Bounds(out _);
        if (!_platform.IsForeground(_handle)) throw new InvalidOperationException(Text("InputNotFocused"));
    }

    public Point ForegroundPoint(int x, int y)
    {
        var point = Map(x, y);
        if (!_platform.IsForeground(_handle) || !_platform.IsAtPoint(_handle, point))
            throw new InvalidOperationException(Text("InputNotFocused"));
        return point;
    }

    public void RecheckForeground(int clientX, int clientY, int x, int y)
    {
        var current = ForegroundPoint(clientX, clientY);
        if (current.X != x || current.Y != y) throw new InvalidOperationException(Text("InputNotFocused"));
    }

    public async Task ClickAsync(int x, int y, RecordedMouseButton button,
        int holdDurationMs, CancellationToken cancellationToken)
    {
        if (holdDurationMs is < 0 or > 60_000) throw new ArgumentOutOfRangeException(nameof(holdDurationMs));
        var (down, up, flags) = button switch
        {
            RecordedMouseButton.Left => (Win32Api.WM_LBUTTONDOWN, Win32Api.WM_LBUTTONUP, 1),
            RecordedMouseButton.Right => (Win32Api.WM_RBUTTONDOWN, Win32Api.WM_RBUTTONUP, 2),
            RecordedMouseButton.Middle => (Win32Api.WM_MBUTTONDOWN, Win32Api.WM_MBUTTONUP, 16),
            _ => throw new ArgumentOutOfRangeException(nameof(button))
        };
        cancellationToken.ThrowIfCancellationRequested();
        var point = _platform.ChildAt(_handle, Map(x, y));
        if (point.Handle == 0 || point.X is < 0 or > short.MaxValue || point.Y is < 0 or > short.MaxValue)
            throw new InvalidOperationException(Text("InputOutsideClient"));
        var coordinates = point.X | (point.Y << 16);
        void Send(int message, int state)
        {
            if (!_platform.Post(_handle, point.Handle, message, state, coordinates))
                throw new InvalidOperationException(Text("InputPostFailed"));
        }

        Send(Win32Api.WM_MOUSEMOVE, 0);
        cancellationToken.ThrowIfCancellationRequested();
        Send(down, flags);
        try
        {
            if (holdDurationMs > 0) await Task.Delay(holdDurationMs, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Release only to the original target. Never synthesize desktop input on failure.
            Send(up, 0);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}

internal sealed class NativeWindowInput(WindowBinding identity) : IWindowInputPlatform
{
    private uint _process;
    public IReadOnlyList<ImageWindowInfo> GetWindows() => ImageSearchScopeService.GetWindows();

    public bool TryGetClient(nint handle, out Rectangle bounds, out double dpi)
    {
        bounds = Rectangle.Empty;
        dpi = 96;
        if (!IsWindowVisible(handle) || IsIconic(handle) || !IsWindowEnabled(handle)
            || GetWindowThreadProcessId(handle, out var pid) == 0 || pid == Environment.ProcessId
            || !GetClientRect(handle, out var rect)) return false;
        var origin = new Win32Api.POINT();
        if (!ClientToScreen(handle, ref origin)) return false;
        var name = new StringBuilder(256);
        var title = new StringBuilder(Math.Max(1, GetWindowTextLength(handle) + 1));
        if (GetClassName(handle, name, name.Capacity) == 0 || GetWindowText(handle, title, title.Capacity) == 0)
            return false;
        if (_process == 0) _process = pid;
        if (_process != pid || identity.ClassName != name.ToString() || identity.Title != title.ToString()) return false;
        bounds = new Rectangle(origin.X, origin.Y, rect.Right, rect.Bottom);
        dpi = ImageSearchScopeService.GetDpiAtPoint(origin.X + rect.Right / 2, origin.Y + rect.Bottom / 2);
        return true;
    }

    public bool IsForeground(nint handle) => Win32Api.GetForegroundWindow() == handle;
    public bool IsAtPoint(nint handle, Point screenPoint) =>
        GetAncestor(WindowFromPoint(new Win32Api.POINT { X = screenPoint.X, Y = screenPoint.Y }), 2) == handle;

    public MessagePoint ChildAt(nint handle, Point screenPoint)
    {
        var current = handle;
        for (var depth = 0; depth < 64; depth++)
        {
            var local = new Win32Api.POINT { X = screenPoint.X, Y = screenPoint.Y };
            if (!ScreenToClient(current, ref local) || !GetClientRect(current, out var rect)
                || local.X < 0 || local.Y < 0 || local.X >= rect.Right || local.Y >= rect.Bottom) return default;
            var child = ChildWindowFromPointEx(current, local, 1 | 4); // Skip invisible and transparent controls.
            if (child == 0 || !IsWindowEnabled(child)) return default;
            if (child == current) return new MessagePoint(current, local.X, local.Y);
            current = child;
        }
        return default;
    }

    public bool Post(nint root, nint target, int message, int flags, int coordinates) =>
        GetAncestor(target, 2) == root && GetWindowThreadProcessId(root, out var pid) != 0 && pid == _process
        && PostMessageW(target, message, flags, coordinates);

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Win32Api.POINT point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint handle, int flags);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint parent, Win32Api.POINT point, uint flags);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint handle, ref Win32Api.POINT point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint handle, ref Win32Api.POINT point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint handle, out Win32Api.RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder text, int maximum);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, StringBuilder text, int maximum);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint handle, int message, nint flags, nint coordinates);
}
