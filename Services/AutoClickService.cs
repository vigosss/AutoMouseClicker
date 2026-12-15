using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

public sealed class AutoClickService : IDisposable
{
    private readonly object _gate = new();
    private readonly IMacroInputSender _sender;
    private readonly IClickClock? _clock;
    private readonly Func<(int X, int Y)> _cursor;
    private readonly IWindowInputPlatform? _windows;
    private CancellationTokenSource? _cts;
    private Task _worker = Task.CompletedTask;
    private volatile bool _isRunning;
    private bool _disposed;

    public AutoClickService(IMacroInputSender? sender = null, IClickClock? clock = null,
        Func<(int X, int Y)>? cursor = null, IWindowInputPlatform? windows = null)
    {
        _sender = sender ?? new Win32MacroInputSender();
        _clock = clock;
        _cursor = cursor ?? (() => Win32Api.GetCursorPos(out var p)
            ? (p.X, p.Y) : throw new InvalidOperationException(Text("InputCursorFailed")));
        _windows = windows;
    }

    public bool IsRunning => _isRunning;
    public int ClickCount { get; private set; }
    public double AverageIntervalMs { get; private set; }
    public Exception? Failure { get; private set; }
    public Task Completion { get { lock (_gate) return _worker; } }
    public event EventHandler<bool>? RunningStateChanged;
    public event EventHandler<int>? ClickCountChanged;

    private static string Text(string key) => LocalizationService.Current.GetString(key);

    public bool Start(string button, int intervalMs) =>
        Start(new AutoClickOptions { Button = button, IntervalMs = Math.Clamp(intervalMs, 1, 60_000) });

    public bool Start(AutoClickOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning || options.ValidationError != null) return false;
            ClickCount = 0;
            AverageIntervalMs = 0;
            Failure = null;
            _cts = new CancellationTokenSource();
            _isRunning = true;
            // Do not pass the run token to StartNew. A cancellation before the worker starts
            // must still run its finally block and return ownership of the session.
            var token = _cts.Token;
            _worker = Task.Factory.StartNew(() => Run(options, token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            RunningStateChanged?.Invoke(this, true);
            return true;
        }
    }

    public void Stop()
    {
        lock (_gate) _cts?.Cancel();
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            return _worker;
        }
    }

    private void Run(AutoClickOptions options, CancellationToken token)
    {
        try
        {
            using var native = _clock == null ? new ClickClock(token) : null;
            using var resolution = new TimerResolution(native?.SafeWaitHandle.IsInvalid == true);
            var clock = _clock ?? native!;
            token.ThrowIfCancellationRequested();
            if (options.StartDelayMs > 0)
                clock.WaitUntil(clock.Milliseconds + options.StartDelayMs, false, token);
            var target = options.Window == null ? null : new WindowTarget(options.Window, _windows);
            var button = options.Button switch
            {
                "left" => RecordedMouseButton.Left,
                "right" => RecordedMouseButton.Right,
                _ => RecordedMouseButton.Middle
            };
            var origin = (options.X, options.Y);
            (int X, int Y)? lastMoved = null;
            double first = 0;
            while (options.Count == 0 || ClickCount < options.Count)
            {
                token.ThrowIfCancellationRequested();
                var started = clock.Milliseconds;
                if (ClickCount == 0) first = started;
                var jitter = options.OffsetX != 0 || options.OffsetY != 0;
                if (!options.FixedPosition && jitter)
                {
                    // Jitter around the physical cursor. Do not accumulate our own previous offset.
                    var actual = _cursor();
                    if (lastMoved != actual) origin = actual;
                }
                var x = checked(origin.X + Offset(options.OffsetX));
                var y = checked(origin.Y + Offset(options.OffsetY));
                if (options.Background)
                {
                    target!.ClickAsync(x, y, button, options.HoldMs, token).GetAwaiter().GetResult();
                }
                else
                {
                    var client = (X: x, Y: y);
                    if (target != null)
                    {
                        var point = target.ForegroundPoint(x, y);
                        (x, y) = (point.X, point.Y);
                    }
                    if (options.FixedPosition || jitter)
                    {
                        if (!_sender.SetCursorPosition(x, y))
                            throw new InvalidOperationException(LocalizationService.Current.Format("MacroInputMoveFailed", x, y));
                        lastMoved = (x, y);
                        target?.RecheckForeground(client.X, client.Y, x, y);
                    }
                    ForegroundClick(button, options, clock, token);
                }

                if (ClickCount > 0) AverageIntervalMs = (started - first) / ClickCount;
                if (ClickCount < int.MaxValue) ClickCount++;
                ClickCountChanged?.Invoke(this, ClickCount);
                if (ClickCount == options.Count) break;
                var interval = options.RandomInterval
                    ? Random.Shared.Next(options.MinimumMs, options.MaximumMs + 1)
                    : options.IntervalMs;
                // A slow send never creates a backlog. The next period starts at the actual click.
                clock.WaitUntil(started + interval, options.HighPrecision, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Failure = ex; }
        finally
        {
            lock (_gate)
            {
                _cts?.Dispose();
                _cts = null;
                _isRunning = false;
            }
            RunningStateChanged?.Invoke(this, false);
        }
    }

    private static int Offset(int radius) => radius == 0 ? 0 : Random.Shared.Next(-radius, radius + 1);

    private void ForegroundClick(RecordedMouseButton button, AutoClickOptions options, IClickClock clock, CancellationToken token)
    {
        var (down, up) = button switch
        {
            RecordedMouseButton.Left => (Win32Api.MOUSEEVENTF_LEFTDOWN, Win32Api.MOUSEEVENTF_LEFTUP),
            RecordedMouseButton.Right => (Win32Api.MOUSEEVENTF_RIGHTDOWN, Win32Api.MOUSEEVENTF_RIGHTUP),
            _ => (Win32Api.MOUSEEVENTF_MIDDLEDOWN, Win32Api.MOUSEEVENTF_MIDDLEUP)
        };
        var release = Mouse(up);
        Win32Api.INPUT[] batch = options.HoldMs == 0 ? [Mouse(down), release] : [Mouse(down)];
        token.ThrowIfCancellationRequested();
        var pending = true;
        try
        {
            var sent = _sender.SendInputs(batch);
            pending = sent == 1;
            if (sent != batch.Length) throw new InvalidOperationException(Text("InputSendFailed"));
            if (options.HoldMs > 0) clock.WaitUntil(clock.Milliseconds + options.HoldMs, options.HighPrecision, token);
        }
        finally
        {
            // A sender may inject a prefix before throwing. Release a possibly held button
            // even if cancellation interrupted the hold, without moving the cursor again.
            if (pending && _sender.SendInputs([release]) != 1 && _sender.SendInputs([release]) != 1)
                throw new InvalidOperationException(Text("InputReleaseFailed"));
        }
    }

    private static Win32Api.INPUT Mouse(uint flags) => new()
    {
        type = Win32Api.INPUT_MOUSE,
        U = new Win32Api.InputUnion { mi = new Win32Api.MOUSEINPUT { dwFlags = flags, dwExtraInfo = Win32Api.InputMarker } }
    };

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _cts?.Cancel();
        }
    }
}
