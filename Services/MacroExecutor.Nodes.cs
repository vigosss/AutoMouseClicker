using System.Diagnostics;
using System.Drawing;
using System.IO;
using Ming_AutoClicker.Models;
using MoonSharp.Interpreter;

namespace Ming_AutoClicker.Services;

public partial class MacroExecutor
{
    private sealed class ExecutionFrame(MacroProfile profile, ScriptFiber fiber, MacroExecutionPlan plan)
    {
        public MacroProfile Profile => profile;
        public ScriptFiber Fiber => fiber;
        public MacroExecutionEventArgs? StartedCall { get; set; }
        public Dictionary<string, Point> Positions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (FindImageAction Image, MatchResult Result)> Results { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (FindColorAction Color, MatchResult Result)> LockedColors { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> Timers { get; } = new(StringComparer.Ordinal);
        public string? LastMiss { get; set; }
        public void ClearPosition(string name)
        {
            Results.Remove(name);
            LockedColors.Remove(name);
            Positions.Remove(name);
            Positions.Remove(name + ".position");
        }
        private readonly HashSet<MacroAction> _enabled = MacroTree.EnabledNodes(profile.Actions).ToHashSet();

        private int _visualIndex;
        public (int Index, MacroAction Node) Resolve(string command, DynValue[] args)
        {
            var strings = LocalizationService.Current;
            int Arg(int index, int min = int.MinValue, int max = int.MaxValue)
            {
                if (index >= args.Length || args[index].Type != DataType.Number ||
                    !double.IsInteger(args[index].Number) || args[index].Number < min || args[index].Number > max)
                    throw new ArgumentException(strings.Format("FlowArgumentRange", command, index + 1, min, max));
                return (int)args[index].Number;
            }
            if (command == "action")
            {
                int index = Arg(0, 1, fiber.Program.Nodes.Length) - 1;
                var action = fiber.Program.Nodes[index];
                if (!_enabled.Contains(action)) throw new ArgumentException(strings.Format("FlowBindingDisabled", index + 1));
                _visualIndex = index;
                return (index, action);
            }

            MacroAction inline = command switch
            {
                "click" when args.Length == 2 || args.Length == 3 && args[2].String is "left" or "right" =>
                    new MouseClickAction { X = Arg(0), Y = Arg(1), Operation =
                    args.Length > 2 && args[2].String == "right" ? "RightClick" : "Click" },
                "click" => throw new ArgumentException(strings.GetString("FlowInvalidClick")),
                "move" when args.Length == 2 => new FlowAction { Kind = FlowKind.MouseMove, X = Arg(0), Y = Arg(1) },
                "wait" when args.Length == 1 => new WaitAction { WaitSeconds = Arg(0, 0, 3_600_000) / 1000d },
                "key" when args.Length == 1 => new KeyPressAction { VirtualKey = (uint)Arg(0, 1, 254) },
                "input" when args.Length == 1 && args[0].Type == DataType.String =>
                    new FlowAction { Kind = FlowKind.InputText, Text = args[0].String },
                "log" => new FlowAction { Kind = FlowKind.Log, Text = string.Join(" ", args.Select(a => a.ToPrintString())) },
                _ => throw new ArgumentException(strings.Format("FlowInvalidArguments", command))
            };
            if (!MacroActionValidator.TryValidate(inline, out var error))
                throw new ArgumentException(error);
            if (plan.KeyConflict(inline, _visualIndex) is { } conflict)
                throw new InvalidOperationException(conflict);
            return (_visualIndex, inline);
        }
    }

    private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteNodeAsync(
        MacroExecutionPlan plan, ExecutionFrame frame, MacroAction node, DynValue[] args,
        FlowInput output, MacroVision vision, IClickClock clock, CancellationToken token)
    {
        var fiber = frame.Fiber;
        var strings = LocalizationService.Current;
        if (node is not FlowAction { Kind: FlowKind.If or FlowKind.Stop }) frame.LastMiss = null;
        switch (node)
        {
            case WaitAction delay:
                return await ExecuteWaitActionAsync(delay, clock, token);
            case FlowAction flow:
                var message = flow.GetDescription();
                if (flow.Kind is FlowKind.SetVariable or FlowKind.Elapsed or FlowKind.Ocr or FlowKind.FileLoop)
                    frame.ClearPosition(flow.Name);
                switch (flow.Kind)
                {
                    case FlowKind.If or FlowKind.Break or FlowKind.DefineBlock or FlowKind.CallBlock or
                        FlowKind.SetVariable or FlowKind.Script:
                        break; // Branches and assignments run inside the generated coroutine.
                    case FlowKind.Loop:
                        if (args.Length != 2 || args[1].Type != DataType.Number || !double.IsInteger(args[1].Number)
                            || args[1].Number is < 0 or > int.MaxValue)
                            throw new InvalidOperationException(strings.GetString("NodeInvalidLoop"));
                        fiber.Result = args[1];
                        break;
                    case FlowKind.Log:
                    case FlowKind.Stop:
                        if (!string.IsNullOrWhiteSpace(flow.Text)) message = flow.Text;
                        else if (flow.Kind == FlowKind.Stop && frame.LastMiss != null) message = frame.LastMiss;
                        break;
                    case FlowKind.StartTimer:
                        frame.Timers[flow.Name] = Stopwatch.GetTimestamp();
                        break;
                    case FlowKind.Elapsed:
                        if (!frame.Timers.TryGetValue(flow.Text, out var start))
                            throw new InvalidOperationException(strings.Format("NodeTimerMissing", flow.Text));
                        fiber.Result = DynValue.NewNumber(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        break;
                    case FlowKind.Ocr:
                        fiber.Result = DynValue.NewString(await vision.ReadTextAsync(flow, token));
                        break;
                    case FlowKind.LockScreen: vision.Lock(); break;
                    case FlowKind.UnlockScreen: vision.Unlock(); break;
                    case FlowKind.FileLoop:
                        var file = new FileInfo(flow.Text);
                        if (!file.Exists || file.Length > 8 * 1024 * 1024)
                            throw new IOException(strings.GetString("FlowFileInvalid"));
                        var lines = new Table(fiber.Vm);
                        await foreach (var line in File.ReadLinesAsync(file.FullName, token))
                        {
                            if (lines.Length >= 100_000) throw new IOException(strings.GetString("FlowFileInvalid"));
                            lines.Append(DynValue.NewString(line));
                        }
                        fiber.Result = DynValue.NewTable(lines);
                        break;
                    case FlowKind.Playback:
                        var recording = plan.Recordings.Single(r => r.Id == flow.RecordingId);
                        using (var playback = new PlaybackService(_inputService.Sender))
                        {
                            _playback = playback;
                            try
                            {
                                var playing = playback.StartPlaybackAsync(recording,
                                    new PlaybackOptions { RejectDisplayChanges = true }, cancellationToken: token);
                                if (_isPaused) playback.PausePlayback();
                                await playing;
                                token.ThrowIfCancellationRequested();
                            }
                            finally { _playback = null; }
                        }
                        break;
                    default:
                        await output.ExecuteAsync(flow, token);
                        if (flow.Kind == FlowKind.BackgroundClick) message = strings.Format("FlowBackgroundSent", flow.Window?.Title);
                        break;
                }
                return (true, message, null);

            case FindImageAction { SavesResult: true } image:
                return await SaveMatchAsync(frame, image, vision, token);

            case MouseClickAction { PositionSource: ClickPositionSource.Variable } click:
                var reference = click.VariableName.Trim();
                var key = reference.EndsWith(".position", StringComparison.Ordinal) ? reference[..^9] : reference;
                if (frame.Results.TryGetValue(key, out var saved))
                {
                    if (!saved.Result.Found || saved.Image.Operation == "SaveAll" && saved.Result.Candidates.Count > 1)
                        return (false, strings.GetString(saved.Result.Found ? "MatchAmbiguous" : "MatchNoCandidate"), null);
                    if (!await vision.VerifyAsync(saved.Image, saved.Result, token))
                        return (false, strings.GetString("MatchTargetChanged"), null);
                }
                // A saved color from a locked frame also needs live authorization,
                // including after UnlockScreen has discarded that frame.
                if (frame.LockedColors.TryGetValue(reference, out var colorPoint))
                {
                    var current = _colorSearchService.FindColor(colorPoint.Color, token);
                    var verified = ColorSearchService.CheckSamePosition(colorPoint.Result, current);
                    if (!verified.Found)
                        return (false, strings.GetMatchFailureText(verified.FailureReason), verified);
                }
                break;
            case FindImageAction direct when vision.IsLocked:
                var found = await vision.SearchVerifiedAsync(direct, token);
                if (!found.Found) return (false, strings.GetMatchFailureText(found.FailureReason), found);
                return await ExecuteMatchedPointActionAsync(direct.Operation, found, direct.HoldDurationMs, token);
            case FindColorAction color:
                if (color.Operation == ColorOperation.SavePosition) frame.ClearPosition(color.VariableName.Trim());
                var result = await ExecuteFindColorActionAsync(color, frame.Positions, token, vision);
                if (color.Operation == ColorOperation.SavePosition)
                {
                    var variable = color.VariableName.Trim();
                    if (vision.IsLocked && result.Success && result.MatchResult != null)
                        frame.LockedColors[variable] = (color, result.MatchResult);
                    fiber.Vm.Globals[variable] = result.Success && result.MatchResult != null
                        ? PointValue(fiber.Vm, result.MatchResult) : DynValue.Nil;
                }
                return result;
        }
        return await ExecuteActionAsync(node, frame.Positions, token);
    }

    private static DynValue PointValue(Script vm, MatchCandidate item)
    {
        var position = new Table(vm);
        position["x"] = item.ClickX;
        position["y"] = item.ClickY;
        position["score"] = item.Similarity;
        return DynValue.NewTable(position);
    }

    private async Task<(bool Success, string Message, MatchResult? MatchResult)> SaveMatchAsync(
        ExecutionFrame frame, FindImageAction action, MacroVision vision, CancellationToken token)
    {
        var key = action.VariableName.Trim();
        frame.ClearPosition(key);
        var strings = LocalizationService.Current;
        MatchResult result = MatchResult.NotFound;
        for (int i = 0; i < action.Attempts; i++)
        {
            if (i > 0) await Task.Delay(action.RetryIntervalMs, token);
            await WaitForResumeAsync(token);
            result = await vision.SearchAsync(action, token);
            token.ThrowIfCancellationRequested();
            if (result.Found) break;
            if (!result.IsOrdinaryMiss)
                return (false, strings.GetMatchFailureText(result.FailureReason), result);
        }

        var vm = frame.Fiber.Vm;
        var data = new Table(vm);
        data["found"] = result.Found;
        data["score"] = result.Similarity;
        var matches = new Table(vm);
        if (result.Found)
        {
            foreach (var item in result.Candidates) matches.Append(PointValue(vm, item));
            if (matches.Length == 0) matches.Append(PointValue(vm, result));
            if (action.Operation != "SaveAll" || matches.Length == 1)
            {
                data["x"] = result.ClickX;
                data["y"] = result.ClickY;
                data["position"] = PointValue(vm, result);
                frame.Positions[key] = frame.Positions[key + ".position"] = new Point(result.ClickX, result.ClickY);
            }
        }
        data["matches"] = matches;
        data["count"] = matches.Length;
        frame.Results[key] = (action, result);
        frame.Fiber.Result = DynValue.NewTable(data);
        var label = !string.IsNullOrWhiteSpace(action.Note) ? action.Note : Path.GetFileNameWithoutExtension(action.ImagePath);
        frame.LastMiss = result.Found ? null : strings.Format("FlowStoppedAfterMiss", action.Attempts, label);
        return (true, result.Found ? strings.Format("FlowFound", matches.Length, key)
            : strings.Format("FlowMiss", action.Attempts, label), result);
    }
}
