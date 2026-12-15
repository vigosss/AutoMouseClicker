using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Owns local-time schedules on the UI dispatcher. Only the timer wake-up runs off-thread.</summary>
public sealed class ScheduleService : IDisposable
{
    private sealed record ScheduleFile(bool AllDisabled, List<ScheduledTask> Tasks);
    private sealed class Occurrence(DateTime due)
    {
        public DateTime Due { get; } = due;
        public CancellationTokenSource? Preparation { get; set; }
        public bool Committed { get; set; }
        public ScheduleResult? Result { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly TimeSpan Lead = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxLateness = TimeSpan.FromSeconds(1);
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private readonly Dictionary<string, DateTime> _next = new();
    private readonly Dictionary<string, DateTime> _lastFired = new();
    private readonly Dictionary<string, Occurrence> _runs = new();
    private List<ScheduledTask> _tasks = new();
    private DateTime _previousTime;
    private bool _started, _disposed, _processing, _backupNeeded;
    private string? _loadError;

    public IReadOnlyList<ScheduledTask> Tasks => _tasks.AsReadOnly();
    public bool AllDisabled { get; private set; }
    public event Action? Changed;
    public event Action<string>? Error;
    public Func<ScheduledTask, DateTime, CancellationToken, Task<ScheduleResult>>? ExecuteAsync { get; set; }
    public Func<string>? ConflictResult { get; set; }
    public Func<string>? ExpiredResult { get; set; }

    public ScheduleService(string path, TimeProvider? timeProvider = null)
    {
        _path = Path.GetFullPath(path);
        _clock = timeProvider ?? TimeProvider.System;
        var dispatcher = Dispatcher.CurrentDispatcher;
        _timer = _clock.CreateTimer(_ => dispatcher.InvokeAsync(ProcessTime),
            null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        try
        {
            if (!File.Exists(_path)) return;
            var file = JsonSerializer.Deserialize<ScheduleFile>(File.ReadAllText(_path), JsonOptions);
            if (file?.Tasks == null || file.Tasks.Select(t => t.Id).Distinct().Count() != file.Tasks.Count)
                throw new InvalidDataException("Invalid schedule list.");
            _tasks = file.Tasks.Select(ReadTask).ToList();
            AllDisabled = file.AllDisabled;
        }
        catch (Exception ex)
        {
            _loadError = ex.Message;
            _backupNeeded = true;
        }
    }

    private DateTime Now => _clock.GetLocalNow().DateTime;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;
        if (_loadError is { } message)
        {
            _loadError = null;
            Error?.Invoke(message);
        }
        ProcessTime();
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        ResetUpcoming();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        _timer.Dispose();
    }

    // User changes are published only after an atomic write succeeds.
    public void SetAllDisabled(bool disabled)
    {
        if (AllDisabled == disabled) return;
        Write(disabled, _tasks);
        AllDisabled = disabled;
        ResetUpcoming();
        ProcessTime();
        Changed?.Invoke();
    }

    public void Save(ScheduledTask task)
    {
        var item = Snapshot(task);
        var updated = _tasks.ToList();
        var index = updated.FindIndex(t => t.Id == item.Id);
        if (index < 0) updated.Add(item);
        else updated[index] = item;
        Write(AllDisabled, updated);
        _tasks = updated;
        Forget(item.Id);
        ProcessTime();
        Changed?.Invoke();
    }

    public void Delete(string id)
    {
        var updated = _tasks.Where(t => t.Id != id).ToList();
        if (updated.Count == _tasks.Count) return;
        Write(AllDisabled, updated);
        _tasks = updated;
        Forget(id);
        _lastFired.Remove(id);
        ProcessTime();
        Changed?.Invoke();
    }

    private void Forget(string id)
    {
        _next.Remove(id);
        if (_runs.Remove(id, out var run)) run.Preparation?.Cancel();
    }

    private void ResetUpcoming()
    {
        _next.Clear();
        foreach (var (id, run) in _runs.ToArray())
        {
            // The time may have arrived while the window was still minimizing. The
            // caller stops using this token once it has launched the actual executor.
            if (!run.Committed) _runs.Remove(id);
            run.Preparation?.Cancel();
        }
    }

    public DateTime? NextRun(ScheduledTask item) =>
        AllDisabled || !item.Enabled ? null : NextAfter(item, Now);

    private DateTime? NextAfter(ScheduledTask item, DateTime now)
    {
        var time = item.LocalTime;
        if (item.Frequency == ScheduleFrequency.Once)
            return time > now && !_clock.LocalTimeZone.IsInvalidTime(time) ? time : null;

        var candidate = now.Date + time.TimeOfDay;
        var step = TimeSpan.FromDays(1);
        var weekdays = item.Frequency == ScheduleFrequency.Weekly ? item.GetWeekdays() : null;
        if (item.Frequency == ScheduleFrequency.Hourly)
        {
            candidate = candidate.AddHours(now.Hour - time.Hour);
            step = TimeSpan.FromHours(1);
        }
        // Skip nonexistent local times and do not repeat an occurrence if the clock moves back.
        while (candidate <= now || weekdays != null && !weekdays.Contains(candidate.DayOfWeek) ||
               _clock.LocalTimeZone.IsInvalidTime(candidate) ||
               _lastFired.TryGetValue(item.Id, out var previous) && previous == candidate)
            candidate += step;
        return candidate;
    }

    private void ProcessTime()
    {
        if (!_started || _processing) return;
        _processing = true;
        try
        {
            var now = Now;
            bool movedBack = now < _previousTime;
            if (movedBack) ResetUpcoming();
            _previousTime = now;
            bool changed = false;
            var upcoming = new List<(ScheduledTask Item, DateTime Due)>();
            for (int i = 0; i < _tasks.Count; i++)
            {
                var item = _tasks[i];
                if (!item.Enabled || AllDisabled && item.Frequency != ScheduleFrequency.Once) continue;
                if (!_next.TryGetValue(item.Id, out var due))
                {
                    if (NextAfter(item, now) is not { } next)
                    {
                        _tasks[i] = item with
                        {
                            Enabled = false, LastResultKind = ScheduleResultKind.Skipped, LastResult = Missed()
                        };
                        changed = true;
                        continue;
                    }
                    _next[item.Id] = due = next;
                }
                if (due <= now + Lead) upcoming.Add((item, due));
            }

            // OrderBy is stable, so simultaneous tasks use their order in the list.
            var claimed = _runs.Values.Where(run => !run.Committed).Select(run => run.Due).ToHashSet();
            foreach (var (item, due) in upcoming.OrderBy(entry => entry.Due))
            {
                if (!_started || !_next.TryGetValue(item.Id, out var scheduled) || scheduled != due) continue;
                bool missed = AllDisabled || now - due > MaxLateness;
                if (!_runs.TryGetValue(item.Id, out var run) || run.Due != due)
                {
                    if (missed && now < due) continue;
                    _runs[item.Id] = run = new Occurrence(due);
                    if (!missed)
                    {
                        if (!claimed.Add(due))
                            run.Result = new(ScheduleResultKind.Skipped, ConflictResult?.Invoke() ?? "Skipped");
                        else _ = RunAsync(item, run);
                    }
                }
                if (now < due || !_runs.TryGetValue(item.Id, out var current) || current != run) continue;

                // A callback may finish during preparation. Do not consume the occurrence early.
                run.Committed = true;
                _lastFired[item.Id] = due;
                _next.Remove(item.Id);
                if (item.Frequency != ScheduleFrequency.Once)
                    _next[item.Id] = NextAfter(item, now)!.Value;
                if (missed)
                {
                    // Cancelling preparation may synchronously return a stopped result.
                    // A wake-up past the deadline must keep its skipped classification.
                    _runs.Remove(item.Id);
                    run.Result = new(ScheduleResultKind.Skipped, Missed());
                    run.Preparation?.Cancel();
                }
                else if (run.Result != null) _runs.Remove(item.Id);
                ReplaceResult(item.Id, run.Result);
                changed = true;
            }
            if (changed) PublishResults();
            else if (movedBack) Changed?.Invoke();
        }
        catch (Exception ex) { Error?.Invoke(ex.Message); }
        finally
        {
            _processing = false;
            if (_started) Arm();
        }
    }

    private string Missed() => ExpiredResult?.Invoke() ?? "Missed";

    private void Arm()
    {
        // One-shot wake-ups avoid sub-second polling. Recheck the local clock at least
        // once a second while armed so sleep and time adjustments do not leave stale waits.
        var wait = Timeout.InfiniteTimeSpan;
        if (_next.Count > 0)
        {
            wait = TimeSpan.FromSeconds(1);
            var now = Now;
            foreach (var (id, due) in _next)
            {
                bool prepared = _runs.TryGetValue(id, out var run) && run.Due == due;
                var delay = due - now - (prepared || AllDisabled ? TimeSpan.Zero : Lead);
                if (delay < wait) wait = delay;
            }
            if (wait < TimeSpan.FromMilliseconds(1)) wait = TimeSpan.FromMilliseconds(1);
        }
        _timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    private async Task RunAsync(ScheduledTask item, Occurrence run)
    {
        using var cancellation = new CancellationTokenSource();
        run.Preparation = cancellation;
        ScheduleResult result;
        try
        {
            if (ExecuteAsync == null) throw new InvalidOperationException("No scheduled task handler.");
            result = await ExecuteAsync(Snapshot(item), run.Due, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (_runs.GetValueOrDefault(item.Id) == run) _runs.Remove(item.Id);
            return;
        }
        catch (Exception ex)
        {
            result = new(ScheduleResultKind.Failed, ex.Message);
            Error?.Invoke(ex.Message);
        }
        finally { run.Preparation = null; }

        if (_disposed || _runs.GetValueOrDefault(item.Id) != run) return;
        run.Result = result;
        if (!run.Committed) return;
        _runs.Remove(item.Id);
        ReplaceResult(item.Id, result);
        PublishResults();
    }

    private void ReplaceResult(string id, ScheduleResult? result)
    {
        int index = _tasks.FindIndex(item => item.Id == id);
        if (index < 0) return;
        var item = _tasks[index];
        _tasks[index] = item with
        {
            Enabled = item.Frequency != ScheduleFrequency.Once,
            LastResultKind = result?.Kind ?? item.LastResultKind,
            LastResult = result?.Detail ?? item.LastResult
        };
    }

    private void PublishResults()
    {
        try { Write(AllDisabled, _tasks); }
        catch (Exception ex) { Error?.Invoke(ex.Message); }
        Changed?.Invoke();
    }

    private static ScheduledTask ReadTask(ScheduledTask task)
    {
        var item = Snapshot(task);
        // Legacy stores only recorded the localized message. Preserve the original
        // detail and translate known historical labels once, when reading the file.
        if (item.LastResultKind != ScheduleResultKind.None || string.IsNullOrWhiteSpace(item.LastResult))
            return item;
        var kind = item.LastResult.Trim() switch
        {
            "Completed" or "已完成" => ScheduleResultKind.Completed,
            "Stopped" or "已停止" => ScheduleResultKind.Stopped,
            var text when text.StartsWith("Skipped", StringComparison.Ordinal) ||
                          text.StartsWith("已跳过", StringComparison.Ordinal) => ScheduleResultKind.Skipped,
            var text when text.StartsWith("Failed", StringComparison.Ordinal) ||
                          text.StartsWith("Playback failed", StringComparison.Ordinal) ||
                          text.StartsWith("启动失败", StringComparison.Ordinal) ||
                          text.StartsWith("执行失败", StringComparison.Ordinal) ||
                          text.StartsWith("回放失败", StringComparison.Ordinal) => ScheduleResultKind.Failed,
            _ => ScheduleResultKind.None
        };
        return item with { LastResultKind = kind };
    }

    private static ScheduledTask Snapshot(ScheduledTask task)
    {
        if (string.IsNullOrWhiteSpace(task.Id) || string.IsNullOrWhiteSpace(task.Name) ||
            string.IsNullOrWhiteSpace(task.TargetId) || !Enum.IsDefined(task.Target) ||
            !Enum.IsDefined(task.Frequency) || !Enum.IsDefined(task.LastResultKind) ||
            task.Playback is not { } options ||
            !double.IsFinite(options.SpeedFactor) || options.SpeedFactor is < 0.5 or > 5 ||
            options.LoopCount != -1 && options.LoopCount < 1 || options.LoopInterval < 0)
            throw new InvalidDataException("Invalid scheduled task.");
        return task with
        {
            LocalTime = DateTime.SpecifyKind(task.LocalTime, DateTimeKind.Unspecified),
            Weekdays = task.Frequency == ScheduleFrequency.Weekly ? task.GetWeekdays() : null,
            Playback = new PlaybackOptions
            {
                SpeedFactor = options.SpeedFactor,
                LoopCount = options.LoopCount,
                LoopInterval = options.LoopInterval
            }
        };
    }

    private void Write(bool disabled, List<ScheduledTask> tasks)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (_backupNeeded && File.Exists(_path))
        {
            File.Copy(_path, $"{_path}.corrupt-{Guid.NewGuid():N}");
            _backupNeeded = false;
        }
        string temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new ScheduleFile(disabled, tasks), JsonOptions);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }
}
