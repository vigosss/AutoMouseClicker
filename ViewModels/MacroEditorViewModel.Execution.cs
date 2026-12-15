using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Threading;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels;

public partial class MacroEditorViewModel
{
    public event Action<MacroProfile>? ScriptCopyRequested;
    public MacroDebugSession Session { get; } = new();
    public ICommand RunCommand { get; private set; } = null!;
    public ICommand ToggleConsoleCommand { get; private set; } = null!;
    public ICommand PauseCommand { get; private set; } = null!;
    public ICommand StepCommand { get; private set; } = null!;
    public ICommand StopCommand { get; private set; } = null!;
    public ICommand ViewScriptCommand { get; private set; } = null!;
    public ICommand SaveScriptCommand { get; private set; } = null!;
    public ICommand ClosePreviewCommand { get; private set; } = null!;
    private readonly DispatcherTimer _logTimer = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly Queue<string> _log = new();
    private bool _logChanged;
    private string? _pendingId;
    private string? _currentId;
    private string? _preview;
    private bool _running;
    private bool _consoleOpen;
    private bool _breakpointsEnabled;
    private string _stopGesture = "";
    public bool IsScript => Macro.Script != null;
    public bool IsPreview => _preview != null;
    public bool ScriptPane => IsScript || IsPreview;
    public bool TreePane => !ScriptPane;
    public bool CanEdit => !IsRunning && !IsPreview;
    public bool IsRunning => _running;
    public bool ScriptEnabled => !IsRunning;
    public bool IsPaused => IsRunning && Session.IsPaused;
    public bool ConsoleOpen
    {
        get => _consoleOpen;
        set { if (SetProperty(ref _consoleOpen, value)) OnPropertyChanged(nameof(QuickStopVisible)); }
    }
    public bool QuickStopVisible => IsRunning && !ConsoleOpen;
    public bool BreakpointsEnabled
    {
        get => _breakpointsEnabled;
        set { if (CanEdit) SetProperty(ref _breakpointsEnabled, value); }
    }
    public string StopGesture
    {
        get => _stopGesture;
        set { if (SetProperty(ref _stopGesture, value)) OnPropertyChanged(nameof(StopLabel)); }
    }
    public string StopLabel => T("TreeStop") + (string.IsNullOrWhiteSpace(StopGesture) ? "" : " · " + StopGesture.Replace(" + ", "+"));
    public string RunLog { get; private set; } = "";
    public string VariableWatch { get; private set; } = "";
    public int ScriptErrorLine { get; private set; }
    public string ScriptTitle => T(IsPreview ? "TreeViewScript" : "TreeEditScript");
    public string ScriptText
    {
        get => _preview ?? Macro.Script ?? "";
        set
        {
            if (!IsScript || IsPreview || Macro.Script == value) return;
            Macro.Script = value;
            TrackEdit();
            OnPropertyChanged();
        }
    }

    private void InitializeExecution()
    {
        ToggleConsoleCommand = new RelayCommand(_ => ConsoleOpen = !ConsoleOpen);
        RunCommand = new RelayCommand(_ => _ = StartSessionAsync(), _ => CanEdit && !_isTestingMatch);
        PauseCommand = new RelayCommand(_ => TogglePause(), _ => IsRunning);
        StepCommand = new RelayCommand(_ =>
        {
            if (!IsPaused) return;
            Session.Step();
            DrainLog();
        }, _ => IsPaused);
        StopCommand = new RelayCommand(_ => Session.Stop(), _ => IsRunning);
        ViewScriptCommand = new RelayCommand(_ => ShowScriptPreview(), _ => TreePane && CanEdit);
        SaveScriptCommand = new RelayCommand(_ => SaveScriptCopy(), _ => !IsRunning && !IsScript);
        ClosePreviewCommand = new RelayCommand(_ => { _preview = null; RefreshExecution(); });
        Session.Changed += OnSessionChanged;
        _logTimer.Tick += (_, _) => DrainLog();
    }

    private void RefreshExecution()
    {
        foreach (var name in new[] { nameof(IsScript), nameof(ScriptPane), nameof(TreePane), nameof(IsPreview),
            nameof(CanEdit), nameof(IsRunning), nameof(QuickStopVisible), nameof(ScriptEnabled), nameof(IsPaused), nameof(StopLabel), nameof(ScriptTitle), nameof(ScriptText) })
            OnPropertyChanged(name);
        UpdateActionCommands();
    }

    public void ShowScriptPreview()
    {
        if (IsScript || IsRunning) return;
        try
        {
            _preview = MacroDebugSession.Generate(Macro);
            RefreshExecution();
        }
        catch (Exception ex) { StatusMessage = ex.Message; }
    }

    private void SaveScriptCopy()
    {
        if (IsScript || IsRunning) return;
        try
        {
            var copy = Macro.DeepClone();
            copy.Id = Guid.NewGuid().ToString();
            copy.Name = F("TreeCopyName", Macro.Name);
            copy.CreatedAt = copy.UpdatedAt = DateTime.Now;
            copy.Hotkey = null;
            copy.SortOrder = null;
            // Keep the host actions and their IDs. Script calls reference this
            // snapshot, never the live visual macro.
            copy.Script = _preview ?? MacroDebugSession.Generate(Macro);
            if (ScriptCopyRequested == null) _storageService.Save(copy);
            else ScriptCopyRequested.Invoke(copy);
            StatusMessage = F("TreeSavedScript", copy.Name);
        }
        catch (Exception ex) { StatusMessage = F("StatusSaveFailed", ex.Message); }
    }

    private void TogglePause()
    {
        if (!IsRunning) return;
        if (IsPaused)
        {
            OnSessionChanged("", T("TreeResumed"));
            Session.Continue();
        }
        else
        {
            Session.Pause();
            if (IsPaused) OnSessionChanged("", T("TreePaused"));
        }
        DrainLog();
    }

    private async Task StartSessionAsync()
    {
        if (!CanEdit || _isTestingMatch) return;
        ConsoleOpen = true;
        string? error = null;
        try
        {
            if (!ValidateEditor())
            {
                OnSessionChanged("", StatusMessage);
                DrainLog();
                return;
            }
            _running = true;
            ScriptErrorLine = 0;
            _currentId = null;
            lock (_log) { _log.Clear(); _pendingId = null; }
            RunLog = VariableWatch = "";
            OnPropertyChanged(nameof(RunLog));
            OnPropertyChanged(nameof(VariableWatch));
            foreach (var row in Rows) row.Current = false;
            StatusMessage = T("TreeInputHint");
            RefreshExecution();
            OnSessionChanged("", F("TreeRunStarted", Macro.Name));
            _logTimer.Start();
            await Session.RunAsync(Macro.DeepClone(), BreakpointsEnabled);
            StatusMessage = T("TreeFinished");
        }
        catch (OperationCanceledException) { StatusMessage = T("TreeStopped"); }
        catch (Exception ex)
        {
            ConsoleOpen = true;
            StatusMessage = error = ex.Message;
        }
        finally
        {
            _logTimer.Stop();
            _running = false;
            RefreshExecution();
        }
        OnSessionChanged("", StatusMessage);
        DrainLog();
        if (error != null) LocateError(error);
        if (ScriptErrorLine > 0) OnPropertyChanged(nameof(ScriptErrorLine));
    }

    // A tight loop can generate thousands of steps per second. Bound the log,
    // retain the newest location and publish at the pace of the UI.
    private void OnSessionChanged(string id, string line)
    {
        lock (_log)
        {
            if (!string.IsNullOrWhiteSpace(id)) _pendingId = id;
            if (string.IsNullOrWhiteSpace(line)) return;
            while (_log.Count >= 200) _log.Dequeue();
            var message = line.Length <= 1024 ? line : line[..1024] + "…";
            _log.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");
            _logChanged = true;
        }
    }

    private void DrainLog()
    {
        string? next;
        string? log = null;
        lock (_log)
        {
            next = _pendingId;
            _pendingId = null;
            if (_logChanged) log = string.Join(Environment.NewLine, _log);
            _logChanged = false;
        }
        if (log != null)
        {
            RunLog = log;
            OnPropertyChanged(nameof(RunLog));
        }
        if (VariableWatch != Session.Variables)
        {
            VariableWatch = Session.Variables;
            OnPropertyChanged(nameof(VariableWatch));
        }
        if (IsRunning) StatusMessage = T(IsPaused ? "TreePaused" : "TreeInputHint");
        OnPropertyChanged(nameof(IsPaused));
        UpdateActionCommands();
        if (next == null || next == _currentId || IsScript) return;
        _currentId = next;
        if (_nodes.Keys.FirstOrDefault(node => node.Id == next) is not { } current) return;
        Reveal(current);
        foreach (var row in Rows) row.Current = row.Node == current && !row.Alternate;
    }

    private void LocateError(string error)
    {
        if (IsScript)
        {
            var location = Regex.Match(error, @"\((\d+)[,:)]");
            if (location.Success && int.TryParse(location.Groups[1].Value, out var line)) ScriptErrorLine = line;
            return;
        }
        var match = Regex.Match(error, @"(?:(?:第|节点)\s*|(?:Step|node)\s+)(\d+)", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var step) &&
            _nodes.Values.FirstOrDefault(n => n.Step == step) is { } row)
            Reveal(row.Node);
    }
}
