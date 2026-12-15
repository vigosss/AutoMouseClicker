using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddScheduleTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Schedule calendar keeps milliseconds across hourly, daily and weekly boundaries", ScheduleCalendar));
        tests.Add(("Weekly schedules normalize selected days, skip gaps and cross week boundaries", ScheduleWeekdays));
        tests.Add(("Legacy weekly dates and bilingual schedule results survive migration", ScheduleMigration));
        tests.Add(("Schedule failures retain their category independently of message text", ScheduleFailureCategory));
        tests.Add(("Schedule preparation commits once at the deadline in list order without blocking another task", ScheduleDispatch));
        tests.Add(("Schedule edit, deletion, disable and exit cancel pending preparation", ScheduleCancellation));
        tests.Add(("Schedules persist playback options and do not catch up on restart or clock changes", ScheduleRestart));
        tests.Add(("Schedule storage reports invalid files and rolls back rejected saves", ScheduleStorageFailure));
    }

    private static Task ScheduleCalendar()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        var now = fixture.Clock.Now;
        var template = fixture.At(now.Date.AddMilliseconds(123));
        var midnight = now.Date.AddDays(1).AddMilliseconds(123);
        Equal<DateTime?>(midnight, service.NextRun(template with { Frequency = ScheduleFrequency.Hourly }));
        Equal<DateTime?>(midnight, service.NextRun(template with { Frequency = ScheduleFrequency.Daily }));
        Equal<DateTime?>(midnight.AddDays(6), service.NextRun(template with { Frequency = ScheduleFrequency.Weekly }));
        Equal<DateTime?>(now.AddHours(1), service.NextRun(fixture.At(now) with { Frequency = ScheduleFrequency.Hourly }));
        Equal<DateTime?>(null, service.NextRun(fixture.At(now)));
        Equal<DateTime?>(null, service.NextRun(fixture.At(midnight) with { Enabled = false }));
        Equal<DateTime?>(midnight, service.NextRun(fixture.At(midnight)));
        return Task.CompletedTask;
    }

    private static async Task ScheduleWeekdays()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        var sunday = fixture.Clock.Now.Date.AddDays(1).AddMilliseconds(123);
        Equal(DayOfWeek.Sunday, sunday.DayOfWeek);
        DayOfWeek[] selected = [DayOfWeek.Sunday, DayOfWeek.Tuesday, DayOfWeek.Sunday, DayOfWeek.Monday];
        var weekly = fixture.At(sunday) with { Frequency = ScheduleFrequency.Weekly, Weekdays = selected };
        service.Save(weekly);
        selected[1] = DayOfWeek.Thursday;
        var stored = service.Tasks.Single();
        Sequence(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Sunday }, stored.GetWeekdays());
        foreach (DayOfWeek[] invalid in new[] { Array.Empty<DayOfWeek>(), new[] { (DayOfWeek)7 } })
        {
            await Throws<InvalidDataException>(() =>
            {
                service.Save(weekly with { Weekdays = invalid });
                return Task.CompletedTask;
            });
        }
        var calls = new List<DateTime>();
        service.ExecuteAsync = (_, due, _) =>
        {
            calls.Add(due);
            return Task.FromResult(new ScheduleResult(ScheduleResultKind.Completed, "ok"));
        };
        service.Start();
        foreach (var due in new[] { sunday, sunday.AddDays(1), sunday.AddDays(2), sunday.AddDays(7) })
        {
            Equal<DateTime?>(due, service.NextRun(stored));
            await fixture.Clock.Advance((int)(due - fixture.Clock.Now).TotalMilliseconds);
            Equal(due, calls.Last());
        }
        Equal(4, calls.Count);
        await fixture.Clock.Advance(86_402_000); // Monday is missed. Tuesday is still selected.
        Equal(4, calls.Count);
        Equal(ScheduleResultKind.Skipped, service.Tasks.Single().LastResultKind);
        Equal<DateTime?>(sunday.AddDays(9), service.NextRun(stored));
        using var reopened = new ScheduleService(fixture.Path, fixture.Clock);
        Sequence(stored.GetWeekdays(), reopened.Tasks.Single().GetWeekdays());
    }

    private static Task ScheduleMigration()
    {
        using var fixture = new ScheduleFixture();
        var legacy = new[]
        {
            ("已完成", ScheduleResultKind.Completed), ("Completed", ScheduleResultKind.Completed),
            ("已停止", ScheduleResultKind.Stopped), ("Stopped", ScheduleResultKind.Stopped),
            ("已跳过，电脑已锁屏或桌面不可用。", ScheduleResultKind.Skipped),
            ("Skipped — the scheduled time passed.", ScheduleResultKind.Skipped),
            ("执行失败，动作无效", ScheduleResultKind.Failed), ("Playback failed: invalid", ScheduleResultKind.Failed),
            ("", ScheduleResultKind.None)
        };
        var time = fixture.Clock.Now.Date.AddDays(-2).AddMilliseconds(432);
        var tasks = legacy.Select((entry, id) => new
        {
            Id = id.ToString(), Name = "Old", TargetId = "macro", Frequency = "Weekly",
            LocalTime = time, LastResult = entry.Item1
        });
        File.WriteAllText(fixture.Path, JsonSerializer.Serialize(new { AllDisabled = false, Tasks = tasks }));
        using var service = new ScheduleService(fixture.Path, fixture.Clock);
        Equal(legacy.Length, service.Tasks.Count);
        foreach (var (item, expected) in service.Tasks.Zip(legacy))
        {
            Equal(time.DayOfWeek, item.GetWeekdays().Single());
            Equal<DateTime?>(time.AddDays(7), service.NextRun(item));
            Equal(expected, (item.LastResult, item.LastResultKind));
        }
        service.SetAllDisabled(true);
        using var reloaded = new ScheduleService(fixture.Path, fixture.Clock);
        Sequence(legacy, reloaded.Tasks.Select(task => (task.LastResult, task.LastResultKind)));
        return Task.CompletedTask;
    }

    private static async Task ScheduleFailureCategory()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        service.Save(fixture.At(fixture.Clock.Now.AddSeconds(1)));
        service.ExecuteAsync = (_, _, _) => throw new InvalidOperationException("Completed");
        service.Start();
        await fixture.Clock.Advance(1000);
        using var reopened = new ScheduleService(fixture.Path, fixture.Clock);
        var result = reopened.Tasks.Single();
        Equal(ScheduleResultKind.Failed, result.LastResultKind);
        Equal("Completed", result.LastResult);
    }

    private static async Task ScheduleDispatch()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        var due = fixture.Clock.Now.AddMilliseconds(1123);
        var first = fixture.At(due);
        var second = fixture.At(due);
        var later = fixture.At(due.AddMilliseconds(500));
        service.Save(first);
        service.Save(second);
        service.Save(later);
        var calls = new List<(string Id, DateTime Due)>();
        var completion = new TaskCompletionSource<ScheduleResult>();
        service.ExecuteAsync = (task, time, _) =>
        {
            calls.Add((task.Id, time));
            return task.Id == first.Id ? completion.Task
                : Task.FromResult(new ScheduleResult(ScheduleResultKind.Skipped, "busy"));
        };
        service.Start();
        await fixture.Clock.Advance(872);
        Equal(0, calls.Count);
        await fixture.Clock.Advance(1);
        Equal((first.Id, due), calls.Single());
        await fixture.Clock.Advance(249);
        Check(service.Tasks.All(item => item.Enabled && item.LastResult.Length == 0));
        await fixture.Clock.Advance(1);
        Check(!service.Tasks[0].Enabled && !service.Tasks[1].Enabled);
        Equal("conflict", service.Tasks[1].LastResult);
        Equal(ScheduleResultKind.Skipped, service.Tasks[1].LastResultKind);
        await fixture.Clock.Advance(250);
        Equal((later.Id, due.AddMilliseconds(500)), calls.Last());
        Check(service.Tasks[2].Enabled && service.Tasks[2].LastResult.Length == 0);
        await fixture.Clock.Advance(250);
        Equal("busy", service.Tasks[2].LastResult);
        completion.SetResult(new(ScheduleResultKind.Completed, "completed"));
        await Dispatcher.Yield(DispatcherPriority.Background);
        Equal("completed", service.Tasks[0].LastResult);
        Equal(ScheduleResultKind.Completed, service.Tasks[0].LastResultKind);
        Equal(2, calls.Count);
        Check(service.Tasks.All(item => !item.Enabled));

        // Simulate sleep during preparation and a handler that completes during cancellation.
        var interrupted = new TaskCompletionSource<ScheduleResult>();
        service.ExecuteAsync = (task, time, token) =>
        {
            token.Register(() => interrupted.TrySetResult(new(ScheduleResultKind.Stopped, "stopped")));
            return interrupted.Task;
        };
        service.Save(fixture.At(fixture.Clock.Now.AddSeconds(1)));
        await fixture.Clock.Advance(750);
        await fixture.Clock.Advance(1500);
        Check(interrupted.Task.IsCompleted);
        Equal(ScheduleResultKind.Skipped, service.Tasks.Last().LastResultKind);
        Equal("missed", service.Tasks.Last().LastResult);
    }

    private static async Task ScheduleCancellation()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        var tokens = new List<CancellationToken>();
        service.ExecuteAsync = async (_, _, token) =>
        {
            tokens.Add(token);
            await Task.Delay(Timeout.Infinite, token);
            return new(ScheduleResultKind.Completed, "unexpected");
        };
        service.Start();
        for (int i = 0; i < 5; i++)
        {
            var item = fixture.At(fixture.Clock.Now.AddSeconds(1));
            service.Save(item);
            await fixture.Clock.Advance(750);
            Equal(i + 1, tokens.Count);
            switch (i)
            {
                case 0: service.Save(item with { LocalTime = item.LocalTime.AddDays(1) }); break;
                case 1: service.Delete(item.Id); break;
                case 2: service.Save(item with { Enabled = false }); break;
                case 3: service.SetAllDisabled(true); break;
                case 4: service.Stop(); break;
            }
            Check(tokens.Last().IsCancellationRequested);
            await fixture.Clock.Advance(300);
            service.SetAllDisabled(false);
            service.Start();
            Equal(i + 1, tokens.Count);
        }
        Check(service.Tasks.All(item => item.LastResult != "unexpected"));
        Check(service.Tasks[0].Enabled && service.Tasks.Skip(1).All(item => !item.Enabled));

        // A late wake-up can leave the window hiding step pending after the deadline.
        service.Save(fixture.At(fixture.Clock.Now.AddMilliseconds(300)));
        await fixture.Clock.Advance(300);
        Check(!service.Tasks.Last().Enabled && !tokens.Last().IsCancellationRequested);
        service.SetAllDisabled(true);
        Check(tokens.Last().IsCancellationRequested);
    }

    private static async Task ScheduleRestart()
    {
        using var fixture = new ScheduleFixture();
        var options = new PlaybackOptions { SpeedFactor = 1.5, LoopCount = -1, LoopInterval = 25 };
        var due = fixture.Clock.Now.AddSeconds(1);
        fixture.Service.Save(fixture.At(due) with { Target = ScheduleTarget.Recording, Playback = options });
        fixture.Service.Save(fixture.At(due) with { Frequency = ScheduleFrequency.Hourly });
        options.SpeedFactor = 4;
        fixture.Service.SetAllDisabled(true);
        fixture.Service.Dispose();
        await fixture.Clock.Advance(3000);

        using var service = new ScheduleService(fixture.Path, fixture.Clock) { ExpiredResult = () => "missed" };
        int calls = 0;
        service.ExecuteAsync = (_, _, _) =>
        {
            calls++;
            return Task.FromResult(new ScheduleResult(ScheduleResultKind.Completed, "ran"));
        };
        service.Start();
        Check(service.AllDisabled);
        var expired = service.Tasks[0];
        Check(!expired.Enabled && expired.Target == ScheduleTarget.Recording);
        Equal("missed", expired.LastResult);
        Equal(ScheduleResultKind.Skipped, expired.LastResultKind);
        Equal((1.5, -1, 25), (expired.Playback.SpeedFactor, expired.Playback.LoopCount, expired.Playback.LoopInterval));
        service.SetAllDisabled(false);
        Equal<DateTime?>(due.AddHours(1), service.NextRun(service.Tasks[1]));
        await fixture.Clock.Advance(3_600_000); // A wake-up two seconds after the deadline.
        Equal(0, calls);
        Equal("missed", service.Tasks[1].LastResult);
        await fixture.Clock.Advance(3_598_000);
        Equal(1, calls);
        Equal("ran", service.Tasks[1].LastResult);
        await fixture.Clock.Advance(-500);
        await fixture.Clock.Advance(500);
        Equal(1, calls);
        Equal<DateTime?>(due.AddHours(3), service.NextRun(service.Tasks[1]));
    }

    private static Task ScheduleStorageFailure()
    {
        using var fixture = new ScheduleFixture();
        File.WriteAllText(fixture.Path, "{");
        using var service = new ScheduleService(fixture.Path, fixture.Clock);
        string? error = null;
        service.Error += message => error = message;
        service.Start();
        Check(!string.IsNullOrWhiteSpace(error) && service.Tasks.Count == 0);
        service.Save(fixture.At(fixture.Clock.Now.AddHours(1)));
        Check(File.ReadAllText(Directory.GetFiles(fixture.DirectoryPath, "*.corrupt-*").Single()) == "{");
        using var invalid = new ScheduleService(Path.Combine(fixture.Path, "tasks.json"), fixture.Clock);
        try
        {
            invalid.Save(fixture.At(fixture.Clock.Now.AddHours(1)));
            throw new InvalidOperationException("Expected a storage error.");
        }
        catch (IOException) { }
        Equal(0, invalid.Tasks.Count);
        return Task.CompletedTask;
    }

    private sealed class ScheduleFixture : IDisposable
    {
        public string DirectoryPath { get; } = Directory.CreateTempSubdirectory().FullName;
        public string Path => System.IO.Path.Combine(DirectoryPath, "schedule.json");
        public ScheduleClock Clock { get; } = new();
        public ScheduleService Service { get; }
        public ScheduleFixture() => Service = new ScheduleService(Path, Clock)
        {
            ConflictResult = () => "conflict",
            ExpiredResult = () => "missed"
        };
        public ScheduledTask At(DateTime due) => new()
        {
            Name = "Test", TargetId = "test-macro", LocalTime = due, Frequency = ScheduleFrequency.Once
        };
        public void Dispose()
        {
            Service.Dispose();
            Directory.Delete(DirectoryPath, true);
        }
    }

    private sealed class ScheduleClock : TimeProvider
    {
        private readonly List<Wakeup> _timers = new();
        public DateTime Now { get; private set; } = new(2026, 1, 31, 23, 59, 59);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Wakeup(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public async Task Advance(int milliseconds)
        {
            Now = Now.AddMilliseconds(milliseconds);
            foreach (var timer in _timers.ToArray()) timer.Tick(milliseconds < 0);
            await Dispatcher.Yield(DispatcherPriority.Background);
        }

        private sealed class Wakeup(ScheduleClock clock, TimerCallback callback, object? state) : ITimer
        {
            private DateTime? _due;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Equal(Timeout.InfiniteTimeSpan, period);
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
                return true;
            }
            public void Tick(bool clockReset)
            {
                if (!_due.HasValue || !clockReset && _due.Value > clock.Now) return;
                _due = null;
                callback(state);
            }
            public void Dispose() => clock._timers.Remove(this);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
