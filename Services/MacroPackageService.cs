using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>One entry macro and its transitive macro, recording and image dependencies.</summary>
public sealed class MacroPackageService(MacroStorageService storage, ScreenCaptureService screenshots,
    RecordingStorageService? recordings = null)
{
    private readonly RecordingStorageService _recordings = recordings ??
        new RecordingStorageService(Path.Combine(storage.DataDirectory, "recordings.json"));
    public IReadOnlyList<Recording> ImportedRecordings { get; private set; } = [];
    private const string ManifestName = "manifest.json";
    private const int MaxManifestBytes = 8 * 1024 * 1024;
    private const int MaxImageBytes = 64 * 1024 * 1024;
    private const int MaxPackageBytes = 256 * 1024 * 1024;
    private const int MaxItems = 4096;

    private sealed record Manifest(int Version, string EntryId, List<MacroProfile> Macros,
        Dictionary<string, string>? Recordings = null);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 128,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new MacroActionConverter() }
    };

    public void ExportToFile(MacroProfile entry, IReadOnlyCollection<MacroProfile> library, string destination)
    {
        var profiles = Collect(entry.Id, library).Select(macro => macro.DeepClone()).ToList();
        var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var imageDirectory = Path.GetFullPath(screenshots.GetScreenshotDirectory());
        string RegisterImage(string path)
        {
            var fullPath = Path.GetFullPath(path, imageDirectory);
            if (images.TryGetValue(fullPath, out var name)) return name;
            var relative = screenshots.GetRelativePath(fullPath);
            if (Path.IsPathRooted(relative))
                throw Invalid("ImageOutsideScreenshots", path);
            var current = imageDirectory;
            foreach (var component in relative.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, component);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw Invalid("ImageOutsideScreenshots", path);
            }
            if (images.Count >= MaxItems) throw Invalid("MacroPackageTooLarge");
            return images[fullPath] = $"images/{images.Count}.png";
        }

        foreach (var profile in profiles)
        {
            profile.Hotkey = null;
            profile.SortOrder = null;
            RewriteImages(profile, RegisterImage);
        }
        var links = RecordingLinks(profiles).Select(link => link.RecordingId).Distinct().ToArray();
        if (links.Length + images.Count > MaxItems) throw Invalid("MacroPackageTooLarge");
        var files = links.Select((id, index) => (id, index)).ToDictionary(pair => pair.id,
            pair => $"recordings/{pair.index}.json");
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new Manifest(2, entry.Id, profiles, files), JsonOptions);
        if (manifest.Length > MaxManifestBytes) throw Invalid("MacroPackageTooLarge");

        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var output = zip.CreateEntry(ManifestName).Open()) output.Write(manifest);
                long total = manifest.Length;
                if (files.Count != 0)
                {
                    var available = _recordings.ReadForPackage().ToLookup(recording => recording.Id);
                    foreach (var (id, name) in files)
                    {
                        var candidates = available[id];
                        var source = candidates.FirstOrDefault();
                        if (source == null || candidates.Skip(1).Any()) throw Invalid("NodeRecordingMissing", id);
                        ValidateRecording(source);
                        var copy = source.DeepClone();
                        copy.Hotkey = null;
                        var bytes = JsonSerializer.SerializeToUtf8Bytes(copy, JsonOptions);
                        total += bytes.Length;
                        if (total > MaxPackageBytes) throw Invalid("MacroPackageTooLarge");
                        using var output = zip.CreateEntry(name).Open();
                        output.Write(bytes);
                    }
                }
                foreach (var (path, name) in images)
                {
                    using var source = File.OpenRead(path);
                    total += source.Length;
                    if (total > MaxPackageBytes) throw Invalid("MacroPackageTooLarge");
                    var png = ReadPng(source, source.Length, Path.GetFileName(path));
                    using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    output.Write(png);
                }
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Returns newly persisted copies in list order, with the selected entry first.</summary>
    public IReadOnlyList<MacroProfile> ImportFromFile(string source, IReadOnlyCollection<MacroProfile> library)
    {
        ImportedRecordings = [];
        using var zip = ZipFile.OpenRead(source);
        if (zip.Entries.Count > MaxItems + 1) throw Invalid("MacroPackageTooLarge");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length > MaxPackageBytes - total) throw Invalid("MacroPackageTooLarge");
            total += entry.Length;
            if (!entries.TryAdd(entry.FullName, entry)) throw Invalid();
        }
        if (!entries.Remove(ManifestName, out var json)) throw Invalid();
        if (json.Length > MaxManifestBytes) throw Invalid("MacroPackageTooLarge");
        Manifest manifest;
        try
        {
            using var input = json.Open();
            manifest = JsonSerializer.Deserialize<Manifest>(ReadBytes(input, json.Length), JsonOptions) ?? throw Invalid();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(LocalizationService.Current.GetString("MacroPackageInvalid"), ex);
        }
        if (manifest.Version is not (1 or 2) || manifest.Macros == null ||
            manifest.Macros.Any(m => m == null) || manifest.Version == 1 && manifest.Recordings != null) throw Invalid();

        // Resolve only within this package. An old ID must never bind to an installed macro.
        var profiles = Collect(manifest.EntryId, manifest.Macros);
        if (profiles.Count != manifest.Macros.Count) throw Invalid();
        var imported = ReadRecordings(profiles, manifest.Recordings ?? [], entries);
        var ids = profiles.ToDictionary(m => m.Id, _ => Guid.NewGuid().ToString());
        var names = library.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        string MapImage(string name)
        {
            if (images.TryGetValue(name, out var file)) return file;
            // ZIP names are lookup keys only. Never extract a caller-provided path.
            if (!name.StartsWith("images/", StringComparison.Ordinal) ||
                !name.EndsWith(".png", StringComparison.Ordinal) || name.Length <= 11 ||
                !name[7..^4].All(char.IsAsciiDigit) || !entries.ContainsKey(name))
                throw Invalid("MacroPackageInvalidImage", name);
            return images[name] = $"import_{Guid.NewGuid():N}.png";
        }

        // Removing an item can leave a gap in the existing persisted order.
        var order = Math.Max(library.Count, (library.Max(m => m.SortOrder) ?? -1) + 1);
        foreach (var profile in profiles)
        {
            profile.Id = ids[profile.Id];
            profile.Hotkey = null;
            profile.SortOrder = order++;
            profile.CreatedAt = profile.UpdatedAt = DateTime.Now;
            var original = profile.Name;
            for (var suffix = 2; !names.Add(profile.Name); suffix++) profile.Name = $"{original} ({suffix})";
            foreach (var action in MacroTree.Flatten(profile.Actions).OfType<ExecuteMacroAction>())
                action.TargetMacroId = ids[action.TargetMacroId];
            RewriteImages(profile, MapImage);
        }
        if (entries.Count != images.Count) throw Invalid();

        // Stage the complete import before publishing any files. Commit images first,
        // then dependencies and the entry last. Roll back only files we actually added.
        var staging = Directory.CreateDirectory(Path.Combine(storage.DataDirectory, $".import-{Guid.NewGuid():N}"));
        var moved = new List<string>();
        try
        {
            var files = new List<(string Path, string Directory)>();
            foreach (var (key, file) in images)
            {
                var path = Path.Combine(staging.FullName, file);
                using var input = entries[key].Open();
                File.WriteAllBytes(path, ReadPng(input, entries[key].Length, key));
                files.Add((path, screenshots.GetScreenshotDirectory()));
            }
            var staged = new MacroStorageService(staging.FullName);
            foreach (var profile in profiles.AsEnumerable().Reverse())
                files.Add((staged.Save(profile), storage.DataDirectory));
            foreach (var (path, directory) in files)
            {
                var target = Path.Combine(directory, Path.GetFileName(path));
                File.Move(path, target);
                moved.Add(target);
            }
            // The recording store is replaced atomically as the last fallible operation.
            if (imported.Count > 0) _recordings.AppendPackageRecordings(imported);
            ImportedRecordings = imported;
            return profiles;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var file in moved)
            {
                try { File.Delete(file); }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 1) throw new AggregateException(errors);
            throw;
        }
        finally
        {
            // A locked staging folder must not make a committed import look unsuccessful.
            try { staging.Delete(recursive: true); }
            catch (IOException ex) { System.Diagnostics.Debug.WriteLine(ex); }
            catch (UnauthorizedAccessException ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    private static IEnumerable<FlowAction> RecordingLinks(IEnumerable<MacroProfile> profiles) =>
        profiles.SelectMany(profile => MacroTree.Flatten(profile.Actions)).OfType<FlowAction>()
            .Where(action => action.Kind == FlowKind.Playback);

    private static void ValidateRecording(Recording recording)
    {
        if (string.IsNullOrWhiteSpace(recording.Name) || recording.DesktopBounds == null ||
            recording.Actions == null || recording.Actions.Any(action => action == null) || recording.ActionCount == 0)
            throw Invalid();
        try { PlaybackService.ValidateRecording(recording); }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(LocalizationService.Current.GetString("MacroPackageInvalid"), ex);
        }
    }

    private List<Recording> ReadRecordings(List<MacroProfile> profiles, Dictionary<string, string> files,
        Dictionary<string, ZipArchiveEntry> entries)
    {
        var groups = RecordingLinks(profiles).GroupBy(action => action.RecordingId).ToList();
        if (files.Count != groups.Count) throw Invalid();
        if (files.Count == 0) return [];
        var names = _recordings.ReadForPackage().Select(recording => recording.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<Recording>();
        foreach (var group in groups)
        {
            if (!files.TryGetValue(group.Key, out var path) || string.IsNullOrEmpty(path) ||
                !path.StartsWith("recordings/", StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.Ordinal) ||
                path.Length <= 16 || !path[11..^5].All(char.IsAsciiDigit) || !entries.Remove(path, out var entry))
                throw Invalid("NodeRecordingMissing", group.Key);
            Recording recording;
            try
            {
                using var input = entry.Open();
                recording = JsonSerializer.Deserialize<Recording>(ReadBytes(input, entry.Length), JsonOptions) ?? throw Invalid();
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(LocalizationService.Current.GetString("MacroPackageInvalid"), ex);
            }
            if (recording.Id != group.Key) throw Invalid();
            ValidateRecording(recording);
            recording.Id = Guid.NewGuid().ToString();
            recording.CreatedAt = DateTime.Now;
            recording.Hotkey = null;
            var original = recording.Name;
            for (var suffix = 2; !names.Add(recording.Name); suffix++) recording.Name = $"{original} ({suffix})";
            foreach (var link in group)
            {
                link.RecordingId = recording.Id;
                link.Name = recording.Name;
            }
            result.Add(recording);
        }
        return result;
    }

    // Visit every stored action, including steps after a jump that an execution
    // snapshot would omit. Jump cycles and shared dependencies are stored once.
    private static List<MacroProfile> Collect(string entryId, IEnumerable<MacroProfile> library)
    {
        var byId = library.ToLookup(m => m.Id);
        var result = new List<MacroProfile>();
        var seen = new HashSet<string>();
        var pending = new Queue<string>();
        pending.Enqueue(entryId);
        while (pending.TryDequeue(out var id))
        {
            if (string.IsNullOrWhiteSpace(id) || byId[id].Skip(1).Any()) throw Invalid("MacroInvalidIdentifier", id);
            if (!seen.Add(id)) continue;
            if (seen.Count > MaxItems) throw Invalid("MacroPackageTooLarge");
            var profile = byId[id].FirstOrDefault() ?? throw Invalid("MacroTargetMissing", id);
            if (string.IsNullOrWhiteSpace(profile.Name) || profile.Actions == null ||
                profile.LoopCount < 0 || profile.LoopIntervalMs < 0) throw Invalid();
            if (!MacroTreeValidator.TryValidate(profile, out var validationError)) throw new InvalidDataException(validationError);
            foreach (var action in MacroTree.Flatten(profile.Actions))
            {
                if (action == null) throw Invalid();
                if (!MacroActionValidator.TryValidate(action, out var error)) throw new InvalidDataException(error);
                if (action is ExecuteMacroAction link) pending.Enqueue(link.TargetMacroId);
            }
            result.Add(profile);
        }
        return result;
    }

    private static void RewriteImages(MacroProfile profile, Func<string, string> map)
    {
        foreach (var find in MacroTree.Flatten(profile.Actions).OfType<FindImageAction>())
        {
            find.ImagePath = map(find.ImagePath);
            foreach (var template in find.AlternateTemplates) template.ImagePath = map(template.ImagePath);
        }
    }

    private static byte[] ReadBytes(Stream input, long length)
    {
        var bytes = new byte[checked((int)length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw Invalid();
        return bytes;
    }

    private static byte[] ReadPng(Stream input, long length, string name)
    {
        if (length > MaxImageBytes) throw Invalid("MacroPackageTooLarge");
        var png = ReadBytes(input, length);
        if (png.Length < 33 || BinaryPrimitives.ReadUInt64BigEndian(png) != 0x89504e470d0a1a0aUL ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw Invalid("MacroPackageInvalidImage", name);
        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
        if ((ulong)width * height > 32_000_000) throw Invalid("MacroPackageTooLarge");
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var image = System.Drawing.Image.FromStream(stream, false, validateImageData: true);
        }
        catch (ArgumentException) { throw Invalid("MacroPackageInvalidImage", name); }
        return png;
    }

    private static InvalidDataException Invalid(string key = "MacroPackageInvalid", params object?[] args) =>
        new(LocalizationService.Current.Format(key, args));
}
