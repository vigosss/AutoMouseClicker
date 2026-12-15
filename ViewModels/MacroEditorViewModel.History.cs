using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels;

public partial class MacroEditorViewModel
{
    private sealed record Snapshot(MacroProfile Profile, string? Selection);
    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];
    private Snapshot? _head;
    private string? _lastEdit;
    private bool _dirty;
    private bool _restoring;
    private bool _hasDraft;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private static readonly JsonSerializerOptions DraftOptions = new()
    {
        MaxDepth = 128, AllowDuplicateProperties = false, Converters = { new MacroActionConverter() }
    };
    public bool HasDraft { get => _hasDraft; private set => SetProperty(ref _hasDraft, value); }

    // An imported macro ID is data, never a filesystem path.
    private string DraftPath => Path.Combine(_storageService.DataDirectory, "drafts",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Macro.Id))) + ".json");

    // Screenshot cleanup must see unfinished trees too. An unreadable draft is
    // reason to defer cleanup, because its template references are unknown.
    internal static bool TryGetDrafts(MacroStorageService storage, out List<MacroProfile> drafts)
    {
        drafts = [];
        try
        {
            string directory = Path.Combine(storage.DataDirectory, "drafts");
            if (!Directory.Exists(directory)) return true;
            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                var draft = JsonSerializer.Deserialize<MacroProfile>(File.ReadAllBytes(path), DraftOptions);
                if (draft == null || !MacroTreeValidator.TryValidateStructure(draft, out _)) return false;
                drafts.Add(draft);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return false;
        }
    }

    private void InitializeHistory()
    {
        _head = new(Macro.DeepClone(), null);
        HasDraft = File.Exists(DraftPath);
        _draftTimer.Tick += OnDraftTimer;
    }

    // Consecutive edits in the same field undo together, structural edits always
    // create a boundary. Snapshotting does not depend on the ListBox selection.
    private void TrackEdit([CallerMemberName] string? field = null)
    {
        if (_restoring || _head == null) return;
        Macro.UpdatedAt = DateTime.Now;
        if (field == null || field != _lastEdit)
        {
            _undo.Add(_head);
            int limit = Math.Clamp(30000 / Math.Max(1, _nodes.Count), 2, 60);
            if (_undo.Count > limit) _undo.RemoveRange(0, _undo.Count - limit);
        }
        _lastEdit = field;
        _head = new(Macro.DeepClone(), SelectedAction?.Id);
        _redo.Clear();
        SelectedRow?.Refresh();
        MarkDraftDirty();
        UpdateActionCommands();
    }

    private void MarkDraftDirty()
    {
        _dirty = true;
        _draftTimer.Stop();
        if (!HasDraft) _draftTimer.Start();
    }

    private void Undo() => TraverseHistory(_undo, _redo);
    private void Redo() => TraverseHistory(_redo, _undo);
    private void TraverseHistory(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0 || _head == null) return;
        to.Add(_head);
        _head = from[^1];
        from.RemoveAt(from.Count - 1);
        LoadSnapshot(_head);
        MarkDraftDirty();
    }

    private void LoadSnapshot(Snapshot snapshot)
    {
        _restoring = true;
        try
        {
            SelectedAction = null;
            _selectedNodes.Clear();
            _imageFields.Clear();
            _clickHoldDrafts.Clear();
            _invalidNumbers.Clear();
            _scrollFields.Clear();
            _colorFields.Clear();
            _lastEdit = null;
            Actions.CollectionChanged -= _collectionChangedHandler;
            Macro = snapshot.Profile.DeepClone();
            Actions.CollectionChanged += _collectionChangedHandler;
            foreach (var transfer in MacroTree.Flatten(Actions).OfType<ExecuteMacroAction>()) ResolveMacroTarget(transfer);
            BuildRows();
            if (_nodes.Keys.FirstOrDefault(n => n.Id == snapshot.Selection) is { } selected) Reveal(selected);
            OnPropertyChanged(string.Empty);
        }
        finally { _restoring = false; }
    }

    private void OnDraftTimer(object? sender, EventArgs e) => FlushDraft();
    private void FlushDraft()
    {
        _draftTimer.Stop();
        if (!_dirty || HasDraft) return;
        string file = DraftPath;
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Macro, DraftOptions));
            File.Move(temp, file, true);
            _dirty = false;
        }
        catch (Exception ex)
        {
            StatusMessage = F("TreeDraftFailed", ex.Message);
            try { File.Delete(temp); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void RestoreDraft()
    {
        try
        {
            var draft = JsonSerializer.Deserialize<MacroProfile>(File.ReadAllBytes(DraftPath), DraftOptions);
            if (draft == null || !string.Equals(draft.Id, Macro.Id, StringComparison.Ordinal) ||
                draft.Actions == null || (draft.Script != null) != IsScript ||
                !MacroTreeValidator.TryValidateStructure(draft, out _))
                throw new InvalidDataException(T("TreeInvalidDraft"));
            // Never overwrite a shortcut or ordering changed since the draft was created.
            draft.Hotkey = Macro.Hotkey?.Clone();
            draft.SortOrder = Macro.SortOrder;
            draft.CreatedAt = Macro.CreatedAt;
            LoadSnapshot(new(draft, null));
            HasDraft = false;
            TrackEdit(null);
            StatusMessage = T("TreeRestored");
        }
        catch (Exception ex) { StatusMessage = F("TreeDraftFailed", ex.Message); }
    }

    private void DiscardDraft()
    {
        try
        {
            File.Delete(DraftPath);
            HasDraft = false;
            if (_dirty) MarkDraftDirty();
        }
        catch (Exception ex) { StatusMessage = F("TreeDraftFailed", ex.Message); }
    }

    private void CompleteEditing()
    {
        _draftTimer.Stop();
        _dirty = false;
        DiscardDraft();
    }

    private void DisposeTree()
    {
        _draftTimer.Tick -= OnDraftTimer;
        _logTimer.Stop();
        FlushDraft();
        Session.Changed -= OnSessionChanged;
        if (IsRunning) Session.Stop();
    }
}
