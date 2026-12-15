using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels;

public partial class MacroEditorViewModel
{
    // The list is a projection. Each row still owns its actual sibling collection,
    // so a reorder never converts nested actions into top-level instructions.
    public sealed class NodeRow(MacroAction node, ObservableCollection<MacroAction> siblings,
        NodeRow? parent, int index, int depth, bool alternate, bool expanded) : ViewModelBase
    {
        public MacroAction Node { get; } = node;
        public ObservableCollection<MacroAction> Siblings { get; } = siblings;
        public NodeRow? Parent { get; } = parent;
        public bool Alternate { get; } = alternate;
        public int Step { get; } = index;
        public int Depth { get; } = depth;
        public Thickness Indent => new(Math.Min(Depth, 6) * 20, 0, 4, 4);
        public bool EffectiveEnabled => Node.Enabled && (Parent?.EffectiveEnabled ?? true);
        public bool Group => !Alternate && IsGroup(Node);
        public bool Expanded { get; } = expanded;
        public string FoldGlyph => Expanded ? "−" : "+";
        public bool Flagged => !Alternate && (!Node.Enabled || Node.Breakpoint);
        public string Caption => Alternate ? "Else" : Node switch
        {
            FlowAction { Kind: FlowKind.If } condition => "If  " + condition.Expression,
            FindImageAction { SavesResult: true } image =>
                T("EditorAddFindImage") + "  " + System.IO.Path.GetFileName(image.ImagePath) + " → " + image.VariableName,
            _ => Node.Description
        };
        public string Number => Alternate ? "" : Step.ToString("00");
        public string State => (Node.Breakpoint ? "● " + T("TreeBreakpoint") + " " : "") + (Node.Enabled ? "" : T("TreeDisabled"));
        public string Note => Alternate ? "" : Node.Note;
        public bool HasNote => !string.IsNullOrWhiteSpace(Note);
        private bool _current;
        public bool Current { get => _current; set => SetProperty(ref _current, value); }
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }

    public enum Placement { After, Child, Else, Before, End }
    public sealed record PlaceChoice(Placement Value, string Label)
    {
        public override string ToString() => Label;
    }
    public sealed record ActionChoice(string Key, string Label, bool Available);
    private static string T(string key) => LocalizationService.Current.GetString(key);
    private static string F(string key, params object[] args) => LocalizationService.Current.Format(key, args);
    private readonly HashSet<string> _collapsed = [];
    private readonly HashSet<MacroAction> _selectedNodes = [];
    private readonly Dictionary<MacroAction, NodeRow> _nodes = [];
    private List<MacroAction> _clipboard = [];
    private string _filter = "";
    private Placement _placement;
    private bool _editingTree;
    private bool _libraryOpen = true;
    public IReadOnlyList<NodeRow> Rows { get; private set; } = [];
    public bool EmptyTree => !HasActions;
    public bool LibraryOpen { get => _libraryOpen; set => SetProperty(ref _libraryOpen, value); }
    public string LibraryFilter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value)) OnPropertyChanged(nameof(ActionLibrary)); }
    }
    public IEnumerable<ActionChoice> ActionLibrary
    {
        get
        {
            ActionChoice Standard(string key, bool available = true) => new(key, T("EditorAdd" + key), available);
            ActionChoice Flow(FlowKind kind) => new(kind.ToString(), T("NodeKind" + kind), true);
            var basics = new[] { Standard("Click"), Standard("Wait"), Standard("Keyboard"), Standard("FindImage"),
                Flow(FlowKind.Playback), Standard("FindColor"), Standard("Scroll"), Standard("ExecuteMacro", HasMacroTargets) };
            string filter = LibraryFilter.Trim();
            return basics.Concat(Enum.GetValues<FlowKind>().Where(k => k != FlowKind.Playback).Select(Flow))
                .Where(item => item.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                               item.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
    }
    public Placement InsertAt { get => _placement; set => SetProperty(ref _placement, value); }
    public IEnumerable<PlaceChoice> Placements
    {
        get
        {
            if (SelectedAction != null)
            {
                yield return new(Placement.After, T("TreeAfter"));
                if (IsGroup(SelectedAction)) yield return new(Placement.Child, T("TreeChild"));
                if (SelectedAction is FlowAction { Kind: FlowKind.If }) yield return new(Placement.Else, T("TreeElse"));
                yield return new(Placement.Before, T("TreeBefore"));
            }
            yield return new(Placement.End, T("TreeEnd"));
        }
    }

    public ICommand AddLibraryCommand { get; private set; } = null!;
    public ICommand ToggleGroupCommand { get; private set; } = null!;
    public ICommand CopyNodesCommand { get; private set; } = null!;
    public ICommand PasteNodesCommand { get; private set; } = null!;
    public ICommand ToggleEnabledCommand { get; private set; } = null!;
    public ICommand BreakpointCommand { get; private set; } = null!;
    public ICommand ExampleCommand { get; private set; } = null!;
    public ICommand UndoCommand { get; private set; } = null!;
    public ICommand RedoCommand { get; private set; } = null!;
    public ICommand RestoreDraftCommand { get; private set; } = null!;
    public ICommand DiscardDraftCommand { get; private set; } = null!;

    private void InitializeTree()
    {
        AddLibraryCommand = new RelayCommand(arg => AddLibraryItem((string)arg!), _ => CanEdit && !IsScript);
        ToggleGroupCommand = new RelayCommand(arg => ToggleGroup((NodeRow)arg!));
        CopyNodesCommand = new RelayCommand(_ => CopyNodes(), _ => IsActionSelected);
        PasteNodesCommand = new RelayCommand(_ => PasteNodes(), _ => CanEdit && _clipboard.Count > 0);
        ToggleEnabledCommand = new RelayCommand(_ => ToggleFlags(false), _ => CanEdit && IsActionSelected);
        BreakpointCommand = new RelayCommand(_ => ToggleFlags(true), _ => CanEdit && IsActionSelected);
        ExampleCommand = new RelayCommand(arg => AddExample((string)arg!), _ => CanEdit && !IsScript);
        UndoCommand = new RelayCommand(_ => Undo(), _ => CanEdit && _undo.Count > 0);
        RedoCommand = new RelayCommand(_ => Redo(), _ => CanEdit && _redo.Count > 0);
        RestoreDraftCommand = new RelayCommand(_ => RestoreDraft(), _ => CanEdit && HasDraft);
        DiscardDraftCommand = new RelayCommand(_ => DiscardDraft(), _ => CanEdit && HasDraft);
        InsertAt = Placement.End;
        BuildRows();
        InitializeHistory();
        InitializeExecution();
    }

    private static bool IsGroup(MacroAction node) => node is FlowAction
        { Kind: FlowKind.If or FlowKind.Loop or FlowKind.DefineBlock or FlowKind.FileLoop };

    private void BuildRows()
    {
        _nodes.Clear();
        List<NodeRow> visible = [];
        int step = 0;
        void Walk(ObservableCollection<MacroAction> items, NodeRow? parent, int depth, bool show)
        {
            for (int i = 0; i < items.Count; ++i)
            {
                var node = items[i];
                node.Order = i;
                var row = new NodeRow(node, items, parent, ++step, depth, false, !_collapsed.Contains(node.Id))
                    { Current = node.Id == _currentId };
                _nodes.Add(node, row);
                if (show) visible.Add(row);
                if (!row.Group) continue;
                bool expanded = show && row.Expanded;
                Walk(node.Children, row, depth + 1, expanded);
                if (node is not FlowAction { Kind: FlowKind.If }) continue;
                if (expanded) visible.Add(new NodeRow(node, items, parent, step, depth, true, true));
                Walk(node.ElseChildren, row, depth + 1, expanded);
            }
        }
        Walk(Actions, null, 0, true);
        Rows = visible;
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(EmptyTree));
        OnPropertyChanged(nameof(AvailablePositionVariables));
        OnPropertyChanged(nameof(NeedsClickVariableHint));
        OnPropertyChanged(nameof(Variables));
        UpdateActionCommands();
    }

    private void OnSelectedNodeChanged()
    {
        _selectedNodes.Clear();
        _lastEdit = null;
        if (SelectedAction != null) _selectedNodes.Add(SelectedAction);
        OnPropertyChanged(nameof(Placements));
        InsertAt = SelectedAction == null ? Placement.End : Placement.After;
        OnPropertyChanged(nameof(InsertAt));
        RefreshParameters();
        OnPropertyChanged(nameof(SelectedRow));
    }

    public NodeRow? SelectedRow => SelectedAction == null ? null : _nodes.GetValueOrDefault(SelectedAction);
    public void SelectRows(IEnumerable<NodeRow> selection, NodeRow primary)
    {
        SelectedAction = primary.Node;
        _selectedNodes.Clear();
        foreach (var row in selection.Where(r => !r.Alternate)) _selectedNodes.Add(row.Node);
        if (_selectedNodes.Count == 0) _selectedNodes.Add(primary.Node);
        InsertAt = primary.Alternate ? Placement.Else : Placement.After;
    }

    public void Reveal(MacroAction action)
    {
        if (!_nodes.TryGetValue(action, out var row)) return;
        bool changed = false;
        for (var ancestor = row.Parent; ancestor != null; ancestor = ancestor.Parent)
            changed |= _collapsed.Remove(ancestor.Node.Id);
        if (changed) BuildRows();
        SelectedAction = action;
        OnPropertyChanged(nameof(SelectedRow));
    }

    private void ToggleGroup(NodeRow row)
    {
        if (!row.Group) return;
        if (!_collapsed.Add(row.Node.Id)) _collapsed.Remove(row.Node.Id);
        if (SelectedAction != null && MacroTree.Flatten(row.Node.Children.Concat(row.Node.ElseChildren)).Contains(SelectedAction))
            SelectedAction = row.Node;
        _selectedNodes.Clear();
        if (SelectedAction != null) _selectedNodes.Add(SelectedAction);
        BuildRows();
    }

    private void AddLibraryItem(string key)
    {
        switch (key)
        {
            case "Click": AddMouseClickAction(); break;
            case "FindImage": AddFindImageAction(); break;
            case "FindColor": AddFindColorAction(); break;
            case "Wait": AddWaitAction(); break;
            case "Keyboard": AddKeyPressAction(); break;
            case "Scroll": AddMouseScrollAction(); break;
            case "ExecuteMacro" when HasMacroTargets: AddExecuteMacroAction(); break;
            default:
                if (!Enum.TryParse<FlowKind>(key, out var kind)) return;
                var flow = NewFlow(kind);
                InsertNodes([flow], kind == FlowKind.DefineBlock ? Placement.End : InsertAt);
                StatusMessage = flow.Description;
                break;
        }
    }

    private FlowAction NewFlow(FlowKind kind)
    {
        var node = new FlowAction { Kind = kind };
        switch (kind)
        {
            case FlowKind.If:
                node.Expression = InsertAt == Placement.After && SelectedAction is FindImageAction { Enabled: true, SavesResult: true } match
                    ? match.VariableName + ".found"
                    : Variables.LastOrDefault(v => v.Reference.EndsWith(".found", StringComparison.Ordinal))?.Reference ?? "true";
                break;
            case FlowKind.SetVariable: node.Name = "value"; node.Expression = "0"; break;
            case FlowKind.DefineBlock: node.Name = "block" + (Blocks.Count + 1); break;
            case FlowKind.CallBlock: node.Name = Blocks.FirstOrDefault() ?? ""; break;
            case FlowKind.FileLoop: node.Name = "line"; break;
            case FlowKind.Ocr: node.Name = "text"; break;
            case FlowKind.StartTimer: node.Name = "timer"; break;
            case FlowKind.Elapsed: node.Name = "elapsed"; node.Text = "timer"; break;
            case FlowKind.Wheel: node.WheelDelta = 120; break;
            case FlowKind.KeyDown or FlowKind.KeyUp: node.VirtualKey = 13; break;
            case FlowKind.Script: node.Text = "log('OK')"; break;
        }
        return node;
    }

    private void AddExample(string key)
    {
        if (key == "Simple")
        {
            InsertNodes([new MouseClickAction { X = 320, Y = 450 }, new WaitAction { WaitSeconds = 0.5 },
                new KeyPressAction { VirtualKey = 13 }], Placement.End);
            StatusMessage = T("TreeInputHint");
            return;
        }
        var image = new FindImageAction
        {
            TimeoutMs = 0, ClickPoint = new(), Operation = "SaveResult", VariableName = "result",
            Attempts = 3, RetryIntervalMs = 1000, Note = T("TreeExport"),
            SearchScope = new() { Kind = ImageSearchScopeKind.Window }
        };
        var branch = new FlowAction { Kind = FlowKind.If, Expression = "result.found" };
        branch.Children.Add(new MouseClickAction { PositionSource = ClickPositionSource.Variable, VariableName = "result.position" });
        var recording = Recordings.FirstOrDefault(r => r.Name == T("TreeSaveReport"));
        branch.Children.Add(new FlowAction { Kind = FlowKind.Playback,
            RecordingId = recording?.Id ?? "", Name = recording?.Name ?? "" });
        branch.ElseChildren.Add(new FlowAction { Kind = FlowKind.Stop });
        InsertNodes([image, branch], Placement.End);
        SelectedAction = image;
        ImageAdvancedExpanded = true;
        StatusMessage = T("TreeReportHint");
    }

    private (ObservableCollection<MacroAction> Items, int Index) Destination(NodeRow? row, Placement where)
    {
        if (row == null || where == Placement.End) return (Actions, Actions.Count);
        if (where == Placement.Else && row.Node is FlowAction { Kind: FlowKind.If })
            return (row.Node.ElseChildren, row.Node.ElseChildren.Count);
        if (where == Placement.Child && IsGroup(row.Node))
            return (row.Node.Children, row.Node.Children.Count);
        return (row.Siblings, row.Siblings.IndexOf(row.Node) + (where == Placement.Before ? 0 : 1));
    }

    private void EditTree(Action change, MacroAction? focus)
    {
        _editingTree = true;
        try { change(); }
        finally { _editingTree = false; }
        BuildRows();
        SelectedAction = null;
        if (focus != null) Reveal(focus);
        TrackEdit(null);
    }

    private void InsertNodes(IReadOnlyList<MacroAction> nodes, Placement where)
    {
        if (nodes.Count == 0) return;
        var (items, index) = Destination(SelectedRow, where);
        EditTree(() => { foreach (var node in nodes) items.Insert(index++, node); }, nodes[^1]);
    }

    private IEnumerable<NodeRow> SelectedRoots()
    {
        foreach (var row in Rows.Where(r => !r.Alternate && _selectedNodes.Contains(r.Node)))
        {
            var ancestor = row.Parent;
            while (ancestor != null && !_selectedNodes.Contains(ancestor.Node)) ancestor = ancestor.Parent;
            if (ancestor == null) yield return row;
        }
    }

    private void CopyNodes()
    {
        _clipboard = SelectedRoots().Select(row => row.Node.Clone()).ToList();
        StatusMessage = F("TreeCopied", _clipboard.Count);
        UpdateActionCommands();
    }

    private void PasteNodes()
    {
        var nodes = _clipboard.Select(n => n.Clone()).ToArray();
        foreach (var node in nodes) MacroTree.RenewIds(node);
        InsertNodes(nodes, InsertAt);
    }

    private void ToggleFlags(bool breakpoint)
    {
        if (SelectedAction == null) return;
        bool value = breakpoint ? !SelectedAction.Breakpoint : !SelectedAction.Enabled;
        foreach (var node in _selectedNodes)
        {
            if (breakpoint) node.Breakpoint = value;
            else node.Enabled = value;
        }
        TrackEdit(null);
        OnPropertyChanged(nameof(EnabledLabel));
        OnPropertyChanged(nameof(BreakpointLabel));
        foreach (var row in Rows) row.Refresh();
    }

    public string EnabledLabel => T(SelectedAction?.Enabled == false ? "TreeEnable" : "TreeDisable");
    public string BreakpointLabel => T(SelectedAction?.Breakpoint == true ? "TreeRemoveBreakpoint" : "TreeBreakpoint");

    private void RemoveAction()
    {
        var roots = SelectedRoots().ToArray();
        if (roots.Length == 0) return;
        var removed = MacroTree.Flatten(roots.Select(r => r.Node)).ToHashSet();
        var rest = Rows.Where(r => !r.Alternate && !removed.Contains(r.Node)).ToArray();
        var next = rest.FirstOrDefault(r => r.Step >= roots[0].Step) ?? rest.LastOrDefault();
        EditTree(() =>
        {
            foreach (var row in roots) row.Siblings.Remove(row.Node);
            foreach (var node in removed)
            {
                foreach (var key in _invalidNumbers.Keys.Where(k => k.Item1 == node).ToArray()) _invalidNumbers.Remove(key);
                if (node is ClickableMacroAction click) _clickHoldDrafts.Remove(click);
                if (node is MouseScrollAction scroll) _scrollFields.Remove(scroll);
                if (node is FindColorAction color) _colorFields.Remove(color);
                if (node is FindImageAction image) _imageFields.Remove(image);
            }
        }, next?.Node);
        StatusMessage = T("EditorRemovedAction");
    }

    private bool CanMoveUp() => CanEdit && SelectedRow is { } row && row.Siblings.IndexOf(row.Node) > 0;
    private bool CanMoveDown() => CanEdit && SelectedRow is { } row && row.Siblings.IndexOf(row.Node) < row.Siblings.Count - 1;
    private void MoveUp() => MoveBy(-1);
    private void MoveDown() => MoveBy(1);
    private void MoveBy(int direction)
    {
        if (SelectedRow is not { } row) return;
        int index = row.Siblings.IndexOf(row.Node);
        if (index + direction < 0 || index + direction >= row.Siblings.Count) return;
        EditTree(() => row.Siblings.Move(index, index + direction), row.Node);
        StatusMessage = T(direction < 0 ? "EditorMovedUp" : "EditorMovedDown");
    }

    public bool MoveNodes(NodeRow target, Placement where, bool preview = false)
    {
        if (!CanEdit || !Rows.Contains(target)) return false;
        var roots = SelectedRoots().ToArray();
        if (roots.Length == 0 || MacroTree.Flatten(roots.Select(r => r.Node)).Contains(target.Node)) return false;
        var (items, index) = Destination(target, where);
        if (items != Actions && roots.Any(r => r.Node is FlowAction { Kind: FlowKind.DefineBlock })) return false;
        if (preview) return true;
        EditTree(() =>
        {
            foreach (var row in roots)
            {
                if (row.Siblings == items && items.IndexOf(row.Node) < index) --index;
                row.Siblings.Remove(row.Node);
            }
            foreach (var row in roots) items.Insert(index++, row.Node);
        }, roots[0].Node);
        return true;
    }
}
