using System.Text.Json.Serialization;

namespace Ming_AutoClicker.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordedActionType { MouseMove, MouseDown, MouseUp, MouseWheel, KeyDown, KeyUp }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordedMouseButton { None, Left, Right, Middle }

public sealed class DesktopBounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? MonitorLayout { get; set; }

    public bool DiffersFrom(DesktopBounds current) => Width > 0 && Height > 0 &&
        (X != current.X || Y != current.Y || Width != current.Width || Height != current.Height ||
        (MonitorLayout != null && MonitorLayout != current.MonitorLayout));
}

public sealed class RecordedAction
{
    // The hook and WPF input events share the native message timestamp.
    // It is only used to identify the input that finished this capture.
    internal int? CaptureTimestamp { get; set; }
    public RecordedActionType Type { get; set; }
    private long _delayBeforeMs;
    public long DelayBeforeMs
    {
        get => _delayBeforeMs;
        set
        {
            if (_delayBeforeMs != value) DelayBeforeTicks = null;
            _delayBeforeMs = value;
        }
    }
    // Preserve sub-millisecond capture timing. Editing the legacy millisecond field supersedes it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? DelayBeforeTicks { get; set; }
    [JsonIgnore]
    public double PreciseDelayMs => DelayBeforeTicks is long ticks && ticks >= 0 &&
        Math.Abs(ticks / (double)TimeSpan.TicksPerMillisecond - DelayBeforeMs) <= 1
        ? ticks / (double)TimeSpan.TicksPerMillisecond : DelayBeforeMs;
    public int X { get; set; }
    public int Y { get; set; }
    public RecordedMouseButton Button { get; set; }
    public int WheelDelta { get; set; }
    public uint VirtualKey { get; set; }
    public uint ScanCode { get; set; }
    public bool IsExtendedKey { get; set; }
    public string? KeyName { get; set; }
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore]
    public string InputText
    {
        get => Type is RecordedActionType.KeyDown or RecordedActionType.KeyUp
            ? KeyName ?? $"VK {VirtualKey}"
            : $"{X}, {Y}";
        set
        {
            if (Type is RecordedActionType.KeyDown or RecordedActionType.KeyUp)
            {
                var text = value?.Trim();
                if (string.IsNullOrEmpty(text)) return;

                System.Windows.Input.Key key;
                if (text.Length == 1 && char.IsDigit(text[0]))
                    key = System.Windows.Input.Key.D0 + (int)char.GetNumericValue(text[0]);
                else if (!Enum.TryParse(text, true, out key) || key == System.Windows.Input.Key.None)
                    return;

                VirtualKey = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
                ScanCode = 0;
                IsExtendedKey = false;
                KeyName = key.ToString();
                return;
            }

            var parts = (value ?? string.Empty)
                .Replace('，', ',')
                .Split(new[] { ',', ' ', ';', '；', '/', '|' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && int.TryParse(parts[0], out var x) && int.TryParse(parts[1], out var y))
            {
                X = x;
                Y = y;
            }
        }
    }

    public RecordedAction Clone() => (RecordedAction)MemberwiseClone();
}

public sealed class Recording
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public HotkeyGesture? Hotkey { get; set; }
    public DesktopBounds DesktopBounds { get; set; } = new();
    public WindowBinding? Window { get; set; }
    public string KeyboardLayout { get; set; } = string.Empty;
    public List<RecordedAction> Actions { get; set; } = new();

    [JsonIgnore] public long Duration => (long)Math.Round(Actions.Sum(a => Math.Max(0, a.PreciseDelayMs)));
    [JsonIgnore] public int ActionCount => Actions.Count(a => a.IsEnabled);

    public Recording DeepClone() => new()
    {
        Id = Id, Name = Name, CreatedAt = CreatedAt, Hotkey = Hotkey?.Clone(),
        KeyboardLayout = KeyboardLayout, Window = Window,
        DesktopBounds = new DesktopBounds { X = DesktopBounds.X, Y = DesktopBounds.Y,
            Width = DesktopBounds.Width, Height = DesktopBounds.Height, MonitorLayout = DesktopBounds.MonitorLayout },
        Actions = Actions.Select(a => a.Clone()).ToList()
    };
}

public sealed class RecordingStore
{
    public int SchemaVersion { get; set; } = 1;
    public List<Recording> Recordings { get; set; } = new();
}
