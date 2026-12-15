using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

public sealed class PlaybackOptions
{
    public double SpeedFactor { get; set; } = 1;
    public int LoopCount { get; set; } = 1;
    public int LoopInterval { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RejectDisplayChanges { get; set; }
}

public sealed record PlaybackProgress(int CompletedActions, int TotalActions, int CurrentLoop);
public enum PlaybackOutcome { Completed, Stopped }

public interface IPlaybackService : IDisposable
{
    bool IsRunning { get; }
    bool IsPaused { get; }
    Task<PlaybackOutcome> StartPlaybackAsync(Recording recording, PlaybackOptions options,
        Action<PlaybackProgress>? progress = null, CancellationToken cancellationToken = default);
    void PausePlayback();
    void ResumePlayback();
    void StopPlayback();
}

public sealed class PlaybackService : IPlaybackService
{
    private readonly object _gate = new();
    private readonly IMacroInputSender _sender;
    private readonly Func<DesktopBounds> _getDesktopBounds;
    private readonly IWindowInputPlatform? _windows;
    private readonly Stopwatch _activeClock = new();
    private readonly Dictionary<(uint VirtualKey, bool Extended), PressedKey> _pressedKeys = new();
    private readonly HashSet<RecordedMouseButton> _pressedButtons = new();
    private CancellationTokenSource? _cts;
    private TaskCompletionSource<bool>? _resumeSignal;
    private bool _isRunning, _isPaused, _finishing, _disposed;

    private readonly record struct PressedKey(uint VirtualKey, uint ScanCode, bool Extended);

    public PlaybackService(IMacroInputSender? sender = null, Func<DesktopBounds>? getDesktopBounds = null,
        IWindowInputPlatform? windows = null)
    {
        _sender = sender ?? new Win32MacroInputSender();
        _getDesktopBounds = getDesktopBounds ?? DesktopSnapshot;
        _windows = windows;
    }

    public static DesktopBounds DesktopSnapshot()
    {
        var bounds = Win32Api.GetVirtualScreenBounds();
        var layout = ImageSearchScopeService.GetMonitorBounds().OrderBy(m => m.Left).ThenBy(m => m.Top)
            .Select(m => FormattableString.Invariant($"{m.Left},{m.Top},{m.Width},{m.Height},{ImageSearchScopeService.GetDpiAtPoint(m.Left, m.Top)}"));
        return new DesktopBounds
        {
            X = bounds.x, Y = bounds.y, Width = bounds.width, Height = bounds.height,
            MonitorLayout = string.Join("|", layout)
        };
    }

    public static void ValidateRecording(Recording recording) => ValidateRecording(recording, requireEnabled: true);

    internal static void ValidateRecording(Recording recording, bool requireEnabled)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (recording.Actions == null || requireEnabled && !recording.Actions.Any(a => a != null && a.IsEnabled))
            throw new ArgumentException(LocalizationService.Current.GetString("RecordingEmptyPlayback"), nameof(recording));
        if (recording.Window is { IsValid: false } || recording.DesktopBounds == null ||
            recording.DesktopBounds.Width < 0 || recording.DesktopBounds.Height < 0 ||
            recording.Actions.Any(a => a == null || !Enum.IsDefined(a.Type) || a.DelayBeforeMs is < 0 or > 3_600_000 ||
                a.Type is RecordedActionType.MouseDown or RecordedActionType.MouseUp &&
                    a.Button is not (RecordedMouseButton.Left or RecordedMouseButton.Right or RecordedMouseButton.Middle) ||
                a.Type is RecordedActionType.KeyDown or RecordedActionType.KeyUp &&
                    (a.VirtualKey is 0 or > 254 || a.ScanCode > ushort.MaxValue) ||
                recording.Window != null && a.Type is not (RecordedActionType.KeyDown or RecordedActionType.KeyUp) &&
                    (a.X < 0 || a.Y < 0)))
            throw new ArgumentException(LocalizationService.Current.GetString("InputInvalidRecording"), nameof(recording));
    }

    public bool IsRunning { get { lock (_gate) return _isRunning; } }
    public bool IsPaused { get { lock (_gate) return _isPaused; } }

    public async Task<PlaybackOutcome> StartPlaybackAsync(Recording recording, PlaybackOptions options,
        Action<PlaybackProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(options);
        ValidateRecording(recording);
        if (!double.IsFinite(options.SpeedFactor) || options.SpeedFactor is < .5 or > 5)
            throw new ArgumentOutOfRangeException(nameof(options), LocalizationService.Current.GetString("PlaybackInvalidSpeed"));
        if (options.LoopCount != -1 && options.LoopCount < 1 || options.LoopInterval < 0)
            throw new ArgumentOutOfRangeException(nameof(options), LocalizationService.Current.GetString(
                options.LoopInterval < 0 ? "PlaybackInvalidInterval" : "PlaybackInvalidLoopCount"));

        // A run owns its data and callback; editing an item or starting a later run cannot change it.
        var snapshot = recording.DeepClone();
        var speed = options.SpeedFactor;
        var loopCount = options.LoopCount;
        var loopInterval = options.LoopInterval;
        var rejectLayoutChange = options.RejectDisplayChanges;
        var total = snapshot.ActionCount;
        CancellationTokenSource session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning) throw new InvalidOperationException(LocalizationService.Current.GetString("RecordingStatusPlaying"));
            session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _cts = session;
            _isRunning = true;
            _isPaused = _finishing = false;
            _resumeSignal = null;
            _activeClock.Restart();
        }

        var token = session.Token;
        var outcome = PlaybackOutcome.Completed;
        Exception? failure = null;
        try
        {
            using var resolution = new TimerResolution(true);
            // Return control before sending input, including recordings with no action delays.
            await Task.Delay(1, token).ConfigureAwait(false);
            var desktop = _getDesktopBounds();
            var window = snapshot.Window == null ? null : new WindowTarget(snapshot.Window, _windows);
            if (window == null && rejectLayoutChange && snapshot.DesktopBounds.DiffersFrom(desktop))
                throw new InvalidOperationException(LocalizationService.Current.GetString("ScheduleSkipDisplay"));
            var currentLoop = 0;
            while (loopCount == -1 || currentLoop < loopCount)
            {
                currentLoop = currentLoop == int.MaxValue ? int.MaxValue : currentLoop + 1;
                var completed = 0;
                progress?.Invoke(new PlaybackProgress(0, total, currentLoop));
                // Deadline-based playback avoids adding the cost of every send to the recording.
                double deadline;
                lock (_gate) deadline = _activeClock.Elapsed.TotalMilliseconds;
                foreach (var action in snapshot.Actions)
                {
                    deadline += action.PreciseDelayMs / speed;
                    await WaitUntilAsync(deadline, token).ConfigureAwait(false);
                    // Pause/stop and the send share a gate so that a request cannot slip between them.
                    while (true)
                    {
                        await WaitWhilePausedAsync(token).ConfigureAwait(false);
                        lock (_gate)
                        {
                            token.ThrowIfCancellationRequested();
                            if (_isPaused) continue;
                            if (action.IsEnabled) Send(action, snapshot.DesktopBounds, desktop, window);
                            break;
                        }
                    }
                    if (action.IsEnabled)
                        progress?.Invoke(new PlaybackProgress(++completed, total, currentLoop));
                    token.ThrowIfCancellationRequested();
                }
                if (loopCount == -1 || currentLoop < loopCount)
                {
                    lock (_gate) deadline = _activeClock.Elapsed.TotalMilliseconds + loopInterval;
                    await WaitUntilAsync(deadline, token).ConfigureAwait(false);
                    // Infinite, zero-delay recordings must always yield and remain stoppable.
                    await Task.Delay(1, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = PlaybackOutcome.Stopped;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            lock (_gate)
            {
                _finishing = true;
                _activeClock.Stop();
            }
            try { ReleasePressed(); }
            catch (Exception ex) { failure = failure == null ? ex : new AggregateException(failure, ex); }
            finally
            {
                lock (_gate)
                {
                    _isRunning = _isPaused = _finishing = false;
                    _resumeSignal?.TrySetResult(true);
                    _resumeSignal = null;
                    _cts = null;
                    session.Dispose();
                }
            }
        }

        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return outcome;
    }

    public void PausePlayback()
    {
        lock (_gate)
        {
            if (!_isRunning || _isPaused || _finishing || _cts!.IsCancellationRequested) return;
            _isPaused = true;
            _activeClock.Stop();
            _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void ResumePlayback()
    {
        lock (_gate)
        {
            if (!_isRunning || !_isPaused || _finishing || _cts!.IsCancellationRequested) return;
            _isPaused = false;
            _activeClock.Start();
            _resumeSignal?.TrySetResult(true);
            _resumeSignal = null;
        }
    }

    public void StopPlayback()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _resumeSignal?.TrySetResult(true);
        }
    }

    private async Task WaitWhilePausedAsync(CancellationToken token)
    {
        while (true)
        {
            Task? wait;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                wait = _isPaused ? _resumeSignal?.Task : null;
            }
            if (wait == null) return;
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private async Task WaitUntilAsync(double deadline, CancellationToken token)
    {
        while (true)
        {
            await WaitWhilePausedAsync(token).ConfigureAwait(false);
            double remaining;
            lock (_gate) remaining = deadline - _activeClock.Elapsed.TotalMilliseconds;
            if (remaining <= 0) return;
            if (remaining < 1) Thread.SpinWait(32);
            else await Task.Delay((int)Math.Min(remaining, 25), token).ConfigureAwait(false);
        }
    }

    private void Send(RecordedAction action, DesktopBounds source, DesktopBounds initialDesktop, WindowTarget? window)
    {
        var current = _getDesktopBounds();
        if (window == null && initialDesktop.DiffersFrom(current))
            throw new InvalidOperationException(LocalizationService.Current.GetString("InputDisplayChanged"));
        if (action.Type is RecordedActionType.KeyDown or RecordedActionType.KeyUp)
        {
            window?.CheckForeground();
            var key = new PressedKey(action.VirtualKey, action.ScanCode, action.IsExtendedKey);
            var identity = (key.VirtualKey, key.Extended);
            // Retain cleanup information even if a native sender throws after injecting a key down.
            if (action.Type == RecordedActionType.KeyDown) _pressedKeys[identity] = key;
            SendKey(key, action.Type == RecordedActionType.KeyUp);
            if (action.Type == RecordedActionType.KeyUp) _pressedKeys.Remove(identity);
            return;
        }

        if (current.Width <= 0 || current.Height <= 0)
            throw new InvalidOperationException(LocalizationService.Current.GetString("InputDisplayChanged"));
        var x = action.X;
        var y = action.Y;
        if (window != null)
        {
            var point = window.ForegroundPoint(x, y);
            (x, y) = (point.X, point.Y);
            if ((long)x - current.X < 0 || (long)x - current.X >= current.Width ||
                (long)y - current.Y < 0 || (long)y - current.Y >= current.Height)
                throw new InvalidOperationException(LocalizationService.Current.GetString("InputOutsideClient"));
        }
        else
        {
            if (source.Width > 0)
                x = checked(current.X + (int)Math.Round((x - (double)source.X) * (current.Width - 1d) / Math.Max(1, source.Width - 1)));
            if (source.Height > 0)
                y = checked(current.Y + (int)Math.Round((y - (double)source.Y) * (current.Height - 1d) / Math.Max(1, source.Height - 1)));
        }
        x = Math.Clamp(x, current.X, current.X + current.Width - 1);
        y = Math.Clamp(y, current.Y, current.Y + current.Height - 1);
        var nx = (int)Math.Round((x - current.X) * 65535d / Math.Max(1, current.Width - 1));
        var ny = (int)Math.Round((y - current.Y) * 65535d / Math.Max(1, current.Height - 1));
        uint flags = Win32Api.MOUSEEVENTF_MOVE | Win32Api.MOUSEEVENTF_ABSOLUTE | Win32Api.MOUSEEVENTF_VIRTUALDESK;
        uint data = 0;
        if (action.Type == RecordedActionType.MouseDown)
        {
            flags |= action.Button switch
            {
                RecordedMouseButton.Left => Win32Api.MOUSEEVENTF_LEFTDOWN,
                RecordedMouseButton.Right => Win32Api.MOUSEEVENTF_RIGHTDOWN,
                _ => Win32Api.MOUSEEVENTF_MIDDLEDOWN
            };
            _pressedButtons.Add(action.Button);
        }
        if (action.Type == RecordedActionType.MouseUp) flags |= ButtonUpFlag(action.Button);
        if (action.Type == RecordedActionType.MouseWheel)
        {
            flags |= Win32Api.MOUSEEVENTF_WHEEL;
            data = unchecked((uint)action.WheelDelta);
        }
        SendInput(new Win32Api.INPUT
        {
            type = Win32Api.INPUT_MOUSE,
            U = new Win32Api.InputUnion
            {
                mi = new Win32Api.MOUSEINPUT
                {
                    dx = nx, dy = ny, mouseData = data, dwFlags = flags, dwExtraInfo = Win32Api.InputMarker
                }
            }
        });
        if (action.Type == RecordedActionType.MouseUp) _pressedButtons.Remove(action.Button);
    }

    private void SendKey(PressedKey key, bool up)
    {
        var flags = (key.ScanCode != 0 ? Win32Api.KEYEVENTF_SCANCODE : 0)
            | (key.Extended ? Win32Api.KEYEVENTF_EXTENDEDKEY : 0)
            | (up ? Win32Api.KEYEVENTF_KEYUP : 0);
        SendInput(new Win32Api.INPUT
        {
            type = Win32Api.INPUT_KEYBOARD,
            U = new Win32Api.InputUnion
            {
                ki = new Win32Api.KEYBDINPUT
                {
                    wVk = (ushort)(key.ScanCode == 0 ? key.VirtualKey : 0), wScan = (ushort)key.ScanCode,
                    dwFlags = flags, dwExtraInfo = Win32Api.InputMarker
                }
            }
        });
    }

    private void SendInput(Win32Api.INPUT input)
    {
        if (_sender.SendInputs(new[] { input }) != 1)
            throw new InvalidOperationException(LocalizationService.Current.GetString("InputSendFailed"));
    }

    private static uint ButtonUpFlag(RecordedMouseButton button) => button switch
    {
        RecordedMouseButton.Left => Win32Api.MOUSEEVENTF_LEFTUP,
        RecordedMouseButton.Right => Win32Api.MOUSEEVENTF_RIGHTUP,
        _ => Win32Api.MOUSEEVENTF_MIDDLEUP
    };

    private void ReleasePressed()
    {
        var failures = new List<Exception>();
        foreach (var key in _pressedKeys.Values)
        {
            try { SendKey(key, true); }
            catch (Exception ex) { failures.Add(ex); }
        }
        _pressedKeys.Clear();
        foreach (var button in _pressedButtons)
        {
            try
            {
                SendInput(new Win32Api.INPUT
                {
                    type = Win32Api.INPUT_MOUSE,
                    U = new Win32Api.InputUnion
                    {
                        mi = new Win32Api.MOUSEINPUT { dwFlags = ButtonUpFlag(button), dwExtraInfo = Win32Api.InputMarker }
                    }
                });
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        _pressedButtons.Clear();
        if (failures.Count > 0)
            throw new AggregateException(LocalizationService.Current.GetString("InputReleaseFailed"), failures);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cts?.Cancel();
            _resumeSignal?.TrySetResult(true);
        }
    }
}
