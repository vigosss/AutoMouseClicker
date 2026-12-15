using System.Diagnostics.CodeAnalysis;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>The checked, independent snapshots used throughout one execution session.</summary>
public sealed class MacroExecutionPlan
{
    private readonly Dictionary<string, MacroProfile> _profiles;
    private readonly Dictionary<uint, (string Gesture, string Target)> _reservedKeys;
    public IEnumerable<MacroProfile> Profiles => _profiles.Values;
    public IReadOnlyList<Recording> Recordings { get; }
    internal MacroProfile Entry { get; }
    internal MacroProfile GetTarget(ExecuteMacroAction action) => _profiles[action.TargetMacroId];

    private MacroExecutionPlan(string entryId, Dictionary<string, MacroProfile> profiles, IReadOnlyList<Recording> recordings,
        IReadOnlyList<RegisteredHotkey> hotkeys, Func<string?, string> describeHotkeyTarget)
    {
        _profiles = profiles;
        Recordings = recordings;
        Entry = profiles[entryId];
        _reservedKeys = new();
        foreach (var key in hotkeys)
        {
            var gesture = key.Gesture;
            if (gesture.Modifiers == HotkeyModifierKeys.None)
                _reservedKeys.TryAdd(gesture.VirtualKey, (HotkeyGestureHelper.Format(gesture), describeHotkeyTarget(key.Target)));
        }
    }

    // Script key codes can be computed at runtime. Check against the same hotkey
    // snapshot as the visual macro immediately before dispatch.
    internal string? KeyConflict(MacroAction action, int index) =>
        action is KeyPressAction { Modifiers: KeyModifiers.None } key &&
        _reservedKeys.TryGetValue(key.VirtualKey, out var binding)
            ? LocalizationService.Current.Format("MacroHotkeyConflict", index + 1, binding.Gesture, binding.Target)
            : null;

    public static bool TryCreate(MacroProfile entry, IEnumerable<MacroProfile> library,
        IReadOnlyList<RegisteredHotkey> hotkeys, Func<string?, string> describeHotkeyTarget,
        [NotNullWhen(true)] out MacroExecutionPlan? plan, out string error, IEnumerable<Recording>? recordings = null)
    {
        if (TryPrepare(entry, library, hotkeys, describeHotkeyTarget, out plan, out var failure, recordings))
        {
            error = string.Empty;
            return true;
        }
        error = failure.Message;
        return false;
    }

    internal static bool TryPrepare(MacroProfile entry, IEnumerable<MacroProfile> library,
        IReadOnlyList<RegisteredHotkey> hotkeys, Func<string?, string> describeHotkeyTarget,
        [NotNullWhen(true)] out MacroExecutionPlan? plan, [NotNullWhen(false)] out MacroExecutionEventArgs? failure,
        IEnumerable<Recording>? recordings = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var strings = LocalizationService.Current;
        plan = null;
        var byId = library.ToLookup(profile => profile.Id);

        var reached = new Dictionary<string, (MacroProfile Profile, int Count)>();
        var recordingLibrary = (recordings ?? []).ToLookup(recording => recording.Id);
        var linkedRecordings = new Dictionary<string, Recording>();
        var pending = new Queue<MacroProfile>();
        var transferred = new HashSet<string>();
        var active = new HashSet<string> { entry.Id };
        var stack = new List<Frame> { new(entry) };

        MacroExecutionEventArgs Failure(string message, MacroAction? action = null)
        {
            var path = string.Join(" → ", stack.Select(item => DisplayName(item.Profile)));
            var frame = stack[^1];
            return new MacroExecutionEventArgs
            {
                RootMacroId = stack[0].Profile.Id,
                MacroName = DisplayName(frame.Profile),
                MacroPath = path,
                Action = action,
                ActionIndex = frame.Index,
                Outcome = MacroStepOutcome.Failed,
                Message = strings.Format("MacroExecutionContext", path, message)
            };
        }
        if (string.IsNullOrWhiteSpace(entry.Id) || byId[entry.Id].Skip(1).Any())
        {
            failure = Failure(strings.Format("MacroInvalidIdentifier", entry.Id));
            return false;
        }

        // A jump is a new root, not a recursive call. Validate it independently so
        // a jump inside an If does not hide a missing reference in the Else branch.
        while (stack.Count > 0 || pending.Count > 0)
        {
            if (stack.Count == 0)
            {
                var next = pending.Dequeue();
                if (reached.ContainsKey(next.Id)) continue;
                stack.Add(new Frame(next));
                active.Add(next.Id);
            }
            var frame = stack[^1];
            var profile = frame.Profile;
            if (frame.NextStep == 0 && !MacroTreeValidator.TryValidate(profile, out var problem))
            {
                failure = Failure(problem);
                return false;
            }
            if (frame.NextStep == 0 && profile.Script == null && !profile.Actions.Any(node => node.Enabled))
            {
                failure = Failure(strings.GetString("ExecutorNoActions"));
                return false;
            }
            if (frame.NextStep == 0 && (profile.LoopIntervalMs < 0 || profile.LoopEnabled && profile.LoopCount < 0))
            {
                failure = Failure(strings.GetString(profile.LoopIntervalMs < 0
                    ? "ExecutorNegativeLoopInterval" : "ExecutorNegativeLoopCount"));
                return false;
            }

            if (frame.NextStep == 0) frame.Initialize();
            if (frame.Transfers || frame.NextStep == frame.Steps.Count)
            {
                reached.Add(profile.Id, (profile, frame.Transfers ? frame.RootCount : profile.Actions.Count));
                active.Remove(profile.Id);
                stack.RemoveAt(stack.Count - 1);
                if (frame.Transfers)
                {
                    transferred.Add(profile.Id);
                    if (stack.Count != 0 && stack[^1].Unconditional) stack[^1].Transfers = true;
                }
                continue;
            }

            var action = frame.Steps[frame.NextStep++];
            frame.Index = frame.Indexes[action];
            frame.Unconditional = profile.Script == null && frame.Roots.TryGetValue(action, out _);
            if (frame.Unconditional) frame.RootCount = frame.Roots[action] + 1;
            MacroExecutionEventArgs InvalidStep(string reason) =>
                Failure(strings.Format("ExecutorInvalidAction", frame.Index + 1, reason), action);
            if (action is FlowAction { Kind: FlowKind.Playback } playback && !linkedRecordings.ContainsKey(playback.RecordingId))
            {
                var matches = recordingLibrary[playback.RecordingId];
                var recording = matches.FirstOrDefault();
                if (recording == null || matches.Skip(1).Any())
                {
                    failure = InvalidStep(strings.Format("NodeRecordingMissing", playback.RecordingId));
                    return false;
                }
                try { PlaybackService.ValidateRecording(recording); }
                catch (ArgumentException ex)
                {
                    failure = InvalidStep(ex.Message);
                    return false;
                }
                linkedRecordings.Add(recording.Id, recording.DeepClone());
            }
            if (!MacroActionValidator.TryValidate(action, out var invalidAction))
            {
                failure = InvalidStep(invalidAction);
                return false;
            }
            if (MacroHotkeyValidator.FindConflict(action, hotkeys) is { } conflict)
            {
                var message = strings.Format("MacroHotkeyConflict", frame.Index + 1,
                    HotkeyGestureHelper.Format(conflict.Gesture), describeHotkeyTarget(conflict.Target));
                if (conflict.Target?.StartsWith("macro:", StringComparison.Ordinal) == true &&
                    conflict.Target[6..] != profile.Id)
                    message += " " + strings.GetString("MacroUseTransferHint");
                failure = Failure(message, action);
                return false;
            }
            if (action is not ExecuteMacroAction transfer)
                continue;

            var targets = byId[transfer.TargetMacroId];
            var target = transfer.TargetMacroId == entry.Id ? entry : targets.FirstOrDefault();
            if (target == null)
            {
                failure = InvalidStep(strings.Format("MacroTargetMissing", transfer.TargetMacroId));
                return false;
            }
            if (targets.Skip(1).Any())
            {
                failure = InvalidStep(strings.Format("MacroInvalidIdentifier", target.Id));
                return false;
            }
            if (target.Id == profile.Id)
            {
                failure = InvalidStep(strings.GetString("MacroSelfTransfer"));
                return false;
            }

            if (transfer.Mode == MacroTransferMode.Jump)
            {
                pending.Enqueue(target);
                frame.Transfers = frame.Unconditional;
                continue;
            }
            if (reached.ContainsKey(target.Id))
            {
                frame.Transfers = frame.Unconditional && transferred.Contains(target.Id);
                continue;
            }
            if (!active.Add(target.Id))
            {
                var cycle = stack.SkipWhile(item => item.Profile.Id != target.Id)
                    .Select(item => DisplayName(item.Profile)).Append(DisplayName(target));
                failure = InvalidStep(strings.Format("MacroCallCycle", string.Join(" → ", cycle)));
                return false;
            }
            stack.Add(new Frame(target));
        }

        var snapshots = reached.ToDictionary(pair => pair.Key,
            pair => pair.Value.Profile.DeepClone(pair.Value.Count));
        foreach (var snapshot in snapshots.Values)
            foreach (var transfer in MacroTree.EnabledNodes(snapshot.Actions).OfType<ExecuteMacroAction>())
                if (snapshots.TryGetValue(transfer.TargetMacroId, out var target))
                    transfer.TargetMacroName = DisplayName(target);
        plan = new MacroExecutionPlan(entry.Id, snapshots, linkedRecordings.Values.ToArray(), hotkeys, describeHotkeyTarget);
        failure = null;
        return true;
    }

    internal static string DisplayName(MacroProfile profile) =>
        string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name;

    private sealed class Frame(MacroProfile profile)
    {
        public MacroProfile Profile { get; } = profile;
        public int NextStep { get; set; }
        public int Index { get; set; }
        public int RootCount { get; set; }
        public bool Transfers { get; set; }
        public bool Unconditional { get; set; }
        public List<MacroAction> Steps { get; private set; } = [];
        public Dictionary<MacroAction, int> Indexes { get; private set; } = [];
        public Dictionary<MacroAction, int> Roots { get; private set; } = [];

        public void Initialize()
        {
            Indexes = MacroTree.Flatten(Profile.Actions).Select((node, i) => (node, i)).ToDictionary(x => x.node, x => x.i);
            Roots = Profile.Actions.Select((node, i) => (node, i)).ToDictionary(x => x.node, x => x.i);
            Steps = MacroTree.EnabledNodes(Profile.Actions).ToList();
        }
    }
}
