using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Creates a new editable macro, preserving delays, scan codes, drags and disabled inputs.</summary>
public static class RecordingMacroConverter
{
    public static MacroProfile Convert(Recording recording)
    {
        PlaybackService.ValidateRecording(recording);
        var result = new MacroProfile { Name = recording.Name };
        foreach (var action in recording.Actions)
        {
            if (action.PreciseDelayMs > 0)
                result.Actions.Add(new WaitAction
                {
                    Order = result.Actions.Count,
                    WaitSeconds = action.PreciseDelayMs / 1000d
                });
            result.Actions.Add(new FlowAction
            {
                Order = result.Actions.Count,
                Enabled = action.IsEnabled,
                Kind = action.Type switch
                {
                    RecordedActionType.MouseMove => FlowKind.MouseMove,
                    RecordedActionType.MouseDown => FlowKind.MouseDown,
                    RecordedActionType.MouseUp => FlowKind.MouseUp,
                    RecordedActionType.MouseWheel => FlowKind.Wheel,
                    RecordedActionType.KeyDown => FlowKind.KeyDown,
                    RecordedActionType.KeyUp => FlowKind.KeyUp,
                    _ => throw new ArgumentOutOfRangeException(nameof(recording))
                },
                Window = recording.Window,
                X = action.X, Y = action.Y,
                Button = action.Button == RecordedMouseButton.None ? RecordedMouseButton.Left : action.Button,
                WheelDelta = action.WheelDelta,
                VirtualKey = action.VirtualKey,
                ScanCode = action.ScanCode,
                IsExtendedKey = action.IsExtendedKey
            });
        }
        return result;
    }
}
