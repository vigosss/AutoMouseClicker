using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ming_AutoClicker.Services;

public interface IClickClock
{
    double Milliseconds { get; }
    void WaitUntil(double deadlineMs, bool highPrecision, CancellationToken cancellationToken);
}

internal sealed class ClickClock : WaitHandle, IClickClock
{
    private const uint CreateHighResolutionTimer = 0x2;
    private const uint TimerModifyState = 0x2, Synchronize = 0x100000;
    private readonly WaitHandle[] _handles;

    public ClickClock(CancellationToken token)
    {
        // High resolution waitable timers are supported from Windows 10 1803. Older
        // systems and environments denying timer creation use the coarse fallback.
        SafeWaitHandle = CreateWaitableTimerExW(0, null, CreateHighResolutionTimer, TimerModifyState | Synchronize);
        _handles = [this, token.WaitHandle];
    }

    public double Milliseconds => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    // Runs on a dedicated worker. Only the precision mode spins at the end of an interval.
    public void WaitUntil(double deadlineMs, bool highPrecision, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadlineMs - Milliseconds;
            if (remaining <= 0) return;
            var sleep = highPrecision ? remaining - 0.8 : remaining;
            if (sleep <= 0)
            {
                Thread.SpinWait(32);
                continue;
            }
            // Negative values are relative delays in 100 ns units.
            var due = -Math.Max(1L, (long)(sleep * TimeSpan.TicksPerMillisecond));
            if (!SafeWaitHandle.IsInvalid && SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false))
                WaitAny(_handles);
            else
                cancellationToken.WaitHandle.WaitOne((int)Math.Ceiling(sleep));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint completion, nint state, bool resume);
}

/// <summary>Pair the multimedia timer requests even when the user stops in the middle of a hold.</summary>
internal sealed class TimerResolution(bool enabled) : IDisposable
{
    private readonly bool _requested = enabled && timeBeginPeriod(1) == 0;
    public void Dispose() { if (_requested) timeEndPeriod(1); }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
