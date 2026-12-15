using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

public sealed class RecordingStorageService
{
    private readonly string _path;
    private readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public RecordingStorageService(string? path = null)
    {
        _path = path ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "recordings.json");
    }

    public List<Recording> LoadAll()
    {
        if (!File.Exists(_path)) { Write(new RecordingStore()); return new(); }
        try { return JsonSerializer.Deserialize<RecordingStore>(File.ReadAllText(_path), _options)?.Recordings ?? new(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[录制] 加载失败: {ex}");
            var backup = _path + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            try { File.Copy(_path, backup, overwrite: false); } catch { }
            return new();
        }
    }

    // Package import must not overwrite an unreadable library with an empty fallback.
    internal List<Recording> ReadForPackage()
    {
        if (!File.Exists(_path)) return [];
        var data = JsonSerializer.Deserialize<RecordingStore>(File.ReadAllText(_path), _options);
        if (data?.SchemaVersion != 1 || data.Recordings == null ||
            data.Recordings.Any(r => r == null || string.IsNullOrWhiteSpace(r.Id) || r.Actions == null))
            throw new InvalidDataException(LocalizationService.Current.GetString("MacroPackageInvalid"));
        return data.Recordings;
    }

    internal void AppendPackageRecordings(IReadOnlyList<Recording> additions)
    {
        var records = ReadForPackage();
        if (records.Any(existing => additions.Any(recording => recording.Id == existing.Id)))
            throw new InvalidDataException(LocalizationService.Current.GetString("MacroPackageInvalid"));
        records.AddRange(additions);
        Write(new RecordingStore { Recordings = records });
    }

    public void Save(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var store = new RecordingStore { Recordings = LoadAll() };
        var index = store.Recordings.FindIndex(r => r.Id == recording.Id);
        if (index >= 0) store.Recordings[index] = recording.DeepClone(); else store.Recordings.Add(recording.DeepClone());
        Write(store);
    }

    public void Delete(string id) { var s = new RecordingStore { Recordings = LoadAll() }; s.Recordings.RemoveAll(r => r.Id == id); Write(s); }

    public void ExportToFile(string id, string destination)
    {
        var recording = LoadAll().FirstOrDefault(r => r.Id == id) ?? throw new InvalidOperationException("Recording not found.");
        AtomicWrite(destination, JsonSerializer.Serialize(new RecordingStore { Recordings = new() { recording } }, _options));
    }

    public Recording ImportFromFile(string source)
    {
        var store = JsonSerializer.Deserialize<RecordingStore>(File.ReadAllText(source), _options);
        if (store?.SchemaVersion != 1 || store.Recordings is not [Recording recording] ||
            string.IsNullOrWhiteSpace(recording.Name))
            throw new InvalidDataException(LocalizationService.Current.GetString("InputInvalidRecording"));
        try { PlaybackService.ValidateRecording(recording, requireEnabled: false); }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(LocalizationService.Current.GetString("InputInvalidRecording"), ex);
        }
        recording.Id = Guid.NewGuid().ToString();
        recording.CreatedAt = DateTime.Now;
        recording.Hotkey = null;
        AppendPackageRecordings([recording]);
        return recording;
    }

    private void Write(RecordingStore store) => AtomicWrite(_path, JsonSerializer.Serialize(store, _options));
    private static void AtomicWrite(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }
}
