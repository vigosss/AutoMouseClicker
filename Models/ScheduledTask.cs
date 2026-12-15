using System.IO;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Models;

public enum ScheduleTarget { Macro, Recording }
public enum ScheduleFrequency { Hourly, Daily, Weekly, Once }
public enum ScheduleResultKind { None, Completed, Stopped, Skipped, Failed }
public sealed record ScheduleResult(ScheduleResultKind Kind, string Detail);

public sealed record ScheduledTask
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; init; } = string.Empty;
    public ScheduleTarget Target { get; init; }
    public string TargetId { get; init; } = string.Empty;
    public ScheduleFrequency Frequency { get; init; }

    // Older weekly tasks stored a single weekday in LocalTime.
    public DateTime LocalTime { get; init; }
    public DayOfWeek[]? Weekdays { get; init; }
    public bool Enabled { get; init; } = true;
    public PlaybackOptions Playback { get; init; } = new();
    public ScheduleResultKind LastResultKind { get; init; }
    public string LastResult { get; init; } = string.Empty;

    public DayOfWeek[] GetWeekdays()
    {
        if (Weekdays == null) return [LocalTime.DayOfWeek];
        if (Weekdays.Length == 0 || Weekdays.Any(day => !Enum.IsDefined(day)))
            throw new InvalidDataException("Select at least one valid weekday.");
        return Weekdays.Distinct().OrderBy(day => day == DayOfWeek.Sunday ? 7 : (int)day).ToArray();
    }
}
