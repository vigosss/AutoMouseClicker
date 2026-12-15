using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Win32;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Shared;

namespace Ming_AutoClicker.ViewModels;

public partial class MacroEditorViewModel
{
    public sealed record VariableChoice(string Reference, string Detail, bool Position)
    {
        public override string ToString() => $"{Reference}  ·  {Detail}";
    }

    private IReadOnlyList<Recording> _recordings = [];
    public IReadOnlyList<Recording> Recordings
    {
        get => _recordings;
        set => SetProperty(ref _recordings, value);
    }
    public FlowAction? Flow => SelectedAction as FlowAction;
    public bool SavesImage => FindImageAction?.SavesResult == true;
    public bool DirectImage => !SavesImage;
    public string? PlaybackId
    {
        get => Flow?.RecordingId;
        set
        {
            if (Flow is not { Kind: FlowKind.Playback } flow || value == null || value == flow.RecordingId) return;
            flow.RecordingId = value;
            flow.Name = Recordings.FirstOrDefault(r => r.Id == value)?.Name ?? "";
            TrackEdit();
            OnPropertyChanged();
        }
    }
    public string? BlockName
    {
        get => Flow?.Name;
        set
        {
            if (Flow is not { Kind: FlowKind.CallBlock } flow || value == null || value == flow.Name) return;
            flow.Name = value;
            TrackEdit();
            OnPropertyChanged();
        }
    }
    public IReadOnlyList<string> Blocks => Actions.OfType<FlowAction>()
        .Where(f => f.Kind == FlowKind.DefineBlock && f.Enabled && !string.IsNullOrWhiteSpace(f.Name))
        .Select(f => f.Name).ToArray();

    public IReadOnlyList<VariableChoice> Variables
    {
        get
        {
            Dictionary<string, VariableChoice> variables = [];
            // Only preceding siblings along the current path can define outputs.
            // Neither a later sibling nor the other branch is in scope here.
            var path = new Stack<NodeRow>();
            for (var row = SelectedRow; row != null; row = row.Parent) path.Push(row);
            while (path.TryPop(out var current))
            {
                foreach (var node in current.Siblings.TakeWhile(n => n != current.Node).Where(n => n.Enabled))
                {
                    switch (node)
                    {
                        case FindImageAction { SavesResult: true } image:
                            foreach (var (suffix, type) in new[] { ("found", "Boolean"), ("position", "Position"),
                                ("x", "Number"), ("y", "Number"), ("count", "Number"), ("score", "Number"), ("matches", "List") })
                                Add(node, image.VariableName, type, "." + suffix);
                            break;
                        case FindColorAction { Operation: ColorOperation.SavePosition } color:
                            Add(node, color.VariableName, "Position");
                            break;
                        case FlowAction f when f.Kind is FlowKind.SetVariable or FlowKind.Elapsed or FlowKind.Ocr:
                            Add(node, f.Name, f.Kind switch { FlowKind.Ocr => "Text", FlowKind.Elapsed => "Number", _ => "Value" });
                            break;
                    }
                }
                if (path.Count > 0 && current.Node is FlowAction { Kind: FlowKind.FileLoop } file)
                    Add(file, file.Name, "Text");
                if (path.Count > 0 && current.Node is FlowAction { Kind: FlowKind.DefineBlock }) variables.Clear();
            }
            return variables.Values.ToArray();

            void Add(MacroAction source, string name, string type, string suffix = "")
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                string reference = name.Trim() + suffix;
                variables[reference] = new(reference, F("TreeVariableSource", _nodes[source].Step, T("TreeType" + type)), type == "Position");
            }
        }
    }

    public bool HasFlow => Flow != null;
    public string FlowTitle => Flow == null ? "" : T("NodeKind" + Flow.Kind);
    public string FlowHelp => Flow?.Kind switch
    {
        FlowKind.Loop or FlowKind.FileLoop => T("TreeLoopHelp"),
        FlowKind.If => T("TreeIfHelp"),
        FlowKind.Break => T("TreeBreakHelp"),
        FlowKind.DefineBlock or FlowKind.CallBlock => T("TreeBlockHelp"),
        FlowKind.Script => T("TreeScriptHelp"),
        FlowKind.BackgroundClick => T("TreeBackgroundHelp"),
        FlowKind.Ocr => T("TreeOcrHelp"),
        FlowKind.LockScreen or FlowKind.UnlockScreen => T("TreeScreenHelp"),
        FlowKind.Playback => T("TreePlaybackHelp"),
        FlowKind.Stop => T("TreeStopHelp"),
        _ => ""
    };
    public bool HasName => Flow?.Kind is FlowKind.SetVariable or FlowKind.DefineBlock or FlowKind.Ocr
        or FlowKind.StartTimer or FlowKind.Elapsed or FlowKind.FileLoop;
    public string NameLabel => T(Flow?.Kind switch
    {
        FlowKind.DefineBlock => "TreeBlock",
        FlowKind.StartTimer => "TreeTimer",
        FlowKind.FileLoop => "TreeLine",
        _ => "TreeVariable"
    });
    public bool HasExpression => Flow?.Kind is FlowKind.If or FlowKind.SetVariable or FlowKind.Loop;
    public bool HasText => Flow?.Kind is FlowKind.FileLoop or FlowKind.Script or FlowKind.InputText or FlowKind.Log
        or FlowKind.Elapsed or FlowKind.Stop;
    public string TextLabel => T(Flow?.Kind switch
    {
        FlowKind.FileLoop => "TreeFile",
        FlowKind.Elapsed => "TreeTimer",
        FlowKind.Script => "TreeEditScript",
        FlowKind.Stop or FlowKind.Log => "TreeMessage",
        _ => "TreeText"
    });
    public bool HasPoint => Flow?.Kind is FlowKind.MouseMove or FlowKind.MouseDown or FlowKind.MouseUp
        or FlowKind.Drag or FlowKind.BackgroundClick or FlowKind.Ocr or FlowKind.Wheel;
    public bool HasSecondPoint => Flow?.Kind is FlowKind.Drag or FlowKind.Ocr;
    public bool HasMouseButton => Flow?.Kind is FlowKind.MouseDown or FlowKind.MouseUp or FlowKind.Drag or FlowKind.BackgroundClick;
    public bool HasVirtualKey => Flow?.Kind is FlowKind.KeyDown or FlowKind.KeyUp;
    public bool HasInterval => Flow?.Kind is FlowKind.Loop or FlowKind.BackgroundClick or FlowKind.Drag or FlowKind.InputText;
    public bool IsCondition => Flow?.Kind == FlowKind.If;
    public bool IsLoop => Flow?.Kind == FlowKind.Loop;
    public bool IsPlayback => Flow?.Kind == FlowKind.Playback;
    public bool IsCall => Flow?.Kind == FlowKind.CallBlock;
    public bool IsWheel => Flow?.Kind == FlowKind.Wheel;
    public bool HasWindowBinding => Flow?.Kind == FlowKind.BackgroundClick || Flow?.Window != null;
    public bool IsFile => Flow?.Kind == FlowKind.FileLoop;
    public string WindowDescription => Flow?.Window is { } target ? target.Title + " · " + target.ProcessName : T("ImageScopeNotSelected");
    public string IntervalLabel => T(Flow?.Kind switch
    {
        FlowKind.Drag => "TreeDragTime",
        FlowKind.InputText => "TreeLetterTime",
        FlowKind.BackgroundClick => "EditorClickHold",
        _ => "TreeLoopTime"
    });

    private void RefreshParameters()
    {
        foreach (var property in new[] { nameof(Flow), nameof(HasFlow), nameof(FlowTitle), nameof(FlowHelp), nameof(Blocks),
            nameof(Variables), nameof(PlaybackId), nameof(BlockName), nameof(FindImageAction), nameof(SavesImage), nameof(DirectImage),
            nameof(HasName), nameof(NameLabel), nameof(HasExpression), nameof(HasText), nameof(TextLabel),
            nameof(HasPoint), nameof(HasSecondPoint), nameof(HasMouseButton), nameof(HasVirtualKey),
            nameof(HasInterval), nameof(IsCondition), nameof(IsLoop), nameof(IsPlayback), nameof(IsCall),
            nameof(NodeCount), nameof(NodeIntervalMs), nameof(NodeX), nameof(NodeY), nameof(NodeEndX), nameof(NodeEndY), nameof(NodeWheelDelta), nameof(NodeAttempts), nameof(NodeRetryIntervalMs),
            nameof(IsWheel), nameof(HasWindowBinding), nameof(IsFile), nameof(WindowDescription), nameof(IntervalLabel),
            nameof(EnabledLabel), nameof(BreakpointLabel) })
            OnPropertyChanged(property);
    }

    // Preserve partial numeric edits such as a lone minus sign when the user
    // changes nodes. Never execute a previous valid value behind an invalid field.
    private readonly Dictionary<(MacroAction, string), string> _invalidNumbers = [];
    private string NumberText(int? number, [CallerMemberName] string field = "") =>
        number.HasValue && SelectedAction != null
            ? _invalidNumbers.GetValueOrDefault((SelectedAction, field), number.Value.ToString()) : "";

    private void EditNumber(string text, Action<int> assign, [CallerMemberName] string field = "")
    {
        if (SelectedAction is not (FlowAction or Models.FindImageAction)) return;
        if (int.TryParse(text, out var number))
        {
            _invalidNumbers.Remove((SelectedAction, field));
            assign(number);
            TrackEdit(field);
        }
        else _invalidNumbers[(SelectedAction, field)] = text;
        OnPropertyChanged(field);
    }

    public string NodeCount
    {
        get => NumberText(Flow?.Count);
        set => EditNumber(value, n => Flow!.Count = n);
    }
    public string NodeIntervalMs
    {
        get => NumberText(Flow?.IntervalMs);
        set => EditNumber(value, n => Flow!.IntervalMs = n);
    }
    public string NodeX
    {
        get => NumberText(Flow?.X);
        set => EditNumber(value, n => Flow!.X = n);
    }
    public string NodeY
    {
        get => NumberText(Flow?.Y);
        set => EditNumber(value, n => Flow!.Y = n);
    }
    public string NodeEndX
    {
        get => NumberText(Flow?.EndX);
        set => EditNumber(value, n => Flow!.EndX = n);
    }
    public string NodeEndY
    {
        get => NumberText(Flow?.EndY);
        set => EditNumber(value, n => Flow!.EndY = n);
    }
    public string NodeWheelDelta
    {
        get => NumberText(Flow?.WheelDelta);
        set => EditNumber(value, n => Flow!.WheelDelta = n);
    }
    public string NodeAttempts
    {
        get => NumberText(FindImageAction?.Attempts);
        set => EditNumber(value, n => FindImageAction!.Attempts = n);
    }
    public string NodeRetryIntervalMs
    {
        get => NumberText(FindImageAction?.RetryIntervalMs);
        set => EditNumber(value, n => FindImageAction!.RetryIntervalMs = n);
    }

    public void ParameterEdited(string field)
    {
        if (Flow != null && field == "Flow.VirtualKey") { Flow.ScanCode = 0; Flow.IsExtendedKey = false; }
        TrackEdit(field);
    }

    public void ChooseFile()
    {
        if (Flow is not { Kind: FlowKind.FileLoop } flow) return;
        var dialog = new OpenFileDialog { CheckFileExists = true, Title = T("TreeFile") };
        if (dialog.ShowDialog() != true) return;
        flow.Text = dialog.FileName;
        TrackEdit();
        OnPropertyChanged(nameof(Flow));
    }

    public void ChooseWindow(Window? owner)
    {
        if (Flow is not { } node || !HasWindowBinding) return;
        if (WindowInputService.PickWindow(owner) is not { } selected) return;
        node.Window = selected;
        TrackEdit();
        OnPropertyChanged(nameof(WindowDescription));
    }

    public async Task PickNodePointAsync(bool end)
    {
        if (Flow is not { } node || _isPickingCoordinate) return;
        _isPickingCoordinate = true;
        try
        {
            using var hidden = CaptureWindowVisibilityScope.HideVisibleWindows();
            await Task.Delay(200);
            (int X, int Y)? point = null;
            var picker = new CoordinatePickWindow();
            picker.CoordinatePicked += (x, y) => point = (x, y);
            if (picker.ShowDialog() != true || point == null || !_nodes.ContainsKey(node)) return;
            var (x, y) = point.Value;
            if (node.Kind == FlowKind.BackgroundClick || node.Window != null)
            {
                if (node.Window == null) { StatusMessage = T("TreeBackgroundHelp"); return; }
                var relative = new WindowTarget(node.Window).ClientPoint(x, y);
                (x, y) = (relative.X, relative.Y);
            }
            if (end) (node.EndX, node.EndY) = (x, y);
            else (node.X, node.Y) = (x, y);
            foreach (string field in end ? new[] { nameof(NodeEndX), nameof(NodeEndY) } : new[] { nameof(NodeX), nameof(NodeY) })
            {
                _invalidNumbers.Remove((node, field));
                OnPropertyChanged(field);
            }
            TrackEdit(null);
            OnPropertyChanged(nameof(Flow));
            StatusMessage = F("EditorPickedCoordinate", x, y);
        }
        catch (Exception ex) { StatusMessage = F("EditorPickFailed", ex.Message); }
        finally { _isPickingCoordinate = false; }
    }
}
