namespace Ming_AutoClicker.Models;

/// <summary>One immutable run. Coordinates are desktop pixels, or client pixels for a window target.</summary>
public sealed record AutoClickOptions
{
    public string Button { get; init; } = "left";
    public int IntervalMs { get; init; } = 100;
    public int Count { get; init; }
    public int HoldMs { get; init; }
    public int StartDelayMs { get; init; }
    public bool HighPrecision { get; init; }
    public bool FixedPosition { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public WindowBinding? Window { get; init; }
    public bool Background { get; init; }
    public bool RandomInterval { get; init; }
    public int MinimumMs { get; init; } = 80;
    public int MaximumMs { get; init; } = 120;
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }

    public string? ValidationError => this switch
    {
        { Button: not ("left" or "right" or "middle") } => "InputButtonInvalid",
        { IntervalMs: < 1 or > 60_000 } or { Count: < 0 } or { HoldMs: < 0 or > 60_000 }
            or { StartDelayMs: < 0 or > 60_000 } => "InputTimingInvalid",
        { RandomInterval: true } when MinimumMs < 1 || MaximumMs > 60_000 || MaximumMs < MinimumMs => "InputRandomInvalid",
        { OffsetX: < 0 or > 65_535 } or { OffsetY: < 0 or > 65_535 } => "InputOffsetInvalid",
        { Background: true, Window: null } or { Window: { IsValid: false } } => "InputChooseWindow",
        { Window: not null } when !FixedPosition || X < OffsetX || Y < OffsetY => "InputOutsideClient",
        _ => null
    };
}
