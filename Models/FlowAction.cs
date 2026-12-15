using System.Text.Json.Serialization;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Models;

[JsonConverter(typeof(JsonStringEnumConverter<FlowKind>))]
public enum FlowKind
{
    If, Loop, Break, SetVariable, DefineBlock, CallBlock, Playback, Stop, Script, Log,
    MouseMove, MouseDown, MouseUp, Drag, KeyDown, KeyUp, InputText, Wheel,
    LockScreen, UnlockScreen, Ocr, StartTimer, Elapsed, FileLoop, BackgroundClick
}

public sealed class FlowAction : MacroAction
{
    public override ActionType Type => ActionType.Flow;
    public FlowKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Expression { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string RecordingId { get; set; } = string.Empty;
    public int Count { get; set; } = 1;
    public int IntervalMs { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int EndX { get; set; }
    public int EndY { get; set; }
    public RecordedMouseButton Button { get; set; } = RecordedMouseButton.Left;
    public uint VirtualKey { get; set; }
    public uint ScanCode { get; set; }
    public bool IsExtendedKey { get; set; }
    public int WheelDelta { get; set; }
    public WindowBinding? Window { get; set; }

    public override FlowAction Clone() => (FlowAction)base.Clone();

    public override string GetDescription()
    {
        var strings = LocalizationService.Current;
        var title = strings.GetString($"NodeKind{Kind}");
        var details = Kind switch
        {
            FlowKind.If => Expression,
            FlowKind.Loop => !string.IsNullOrWhiteSpace(Expression) ? Expression :
                Count == 0 ? strings.GetString("EditorInfiniteTooltip") : Count.ToString(),
            FlowKind.SetVariable => $"{Name} = {Expression}",
            FlowKind.DefineBlock or FlowKind.CallBlock or FlowKind.StartTimer or FlowKind.Playback => Name,
            FlowKind.FileLoop or FlowKind.Elapsed => $"{Text} → {Name}",
            FlowKind.MouseMove or FlowKind.MouseDown or FlowKind.MouseUp or FlowKind.BackgroundClick => $"({X}, {Y})",
            FlowKind.Drag or FlowKind.Ocr => $"({X}, {Y}) → ({EndX}, {EndY})",
            FlowKind.Wheel => WheelDelta.ToString(),
            FlowKind.KeyDown or FlowKind.KeyUp => $"VK {VirtualKey}",
            FlowKind.Stop or FlowKind.Log => Text,
            _ => string.Empty
        };
        return string.IsNullOrWhiteSpace(details) ? title : $"{title} · {details}";
    }

    public override string ToString() => GetDescription();
}
