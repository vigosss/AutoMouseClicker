using System.Diagnostics;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Writes compact event snapshots without holding up macro input or retaining captured frames.</summary>
public sealed class MacroRunLog : IDisposable
{
    private const int MaxFileBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ming-AutoClicker", "logs");

    private readonly MacroExecutor _executor;
    private readonly string _directory;
    private readonly Channel<Entry> _entries;
    private readonly Task _writer;
    private long _dropped;
    private long _runStarted;

    public MacroRunLog(MacroExecutor executor, string directory)
    {
        _executor = executor;
        _directory = directory;
        _entries = Channel.CreateBounded<Entry>(new BoundedChannelOptions(512)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, _ => Interlocked.Increment(ref _dropped));
        _writer = Task.Run(WriteAsync);
        executor.StateChanged += OnStateChanged;
        executor.ActionExecuted += OnActionExecuted;
        executor.ExecutionCompleted += OnExecutionCompleted;
    }

    private sealed record Entry(string Event, string Macro, int? Round = null, int? Step = null,
        string? Action = null, string? Policy = null, string? Outcome = null, string? Reason = null,
        string? Detail = null, long? ElapsedMs = null, int? LoopCount = null)
    {
        public DateTimeOffset Time { get; } = DateTimeOffset.Now;
        public long? DroppedEntries { get; set; }
    }

    private void OnStateChanged(object? sender, MacroExecutionState state)
    {
        if (state != MacroExecutionState.Running || _runStarted != 0 || _executor.CurrentProfile is not { } profile)
            return;
        _runStarted = Stopwatch.GetTimestamp();
        _entries.Writer.TryWrite(new Entry("RunStarted", Clip(MacroExecutionPlan.DisplayName(profile)),
            LoopCount: profile.LoopEnabled ? profile.LoopCount : 1));
    }

    private static string Clip(string text) => text.Length <= 512 ? text : text[..510] + "…";

    private static string? Policy(MacroAction? action) => action switch
    {
        FindImageAction image => image.NotFoundBehavior.ToString(),
        FindColorAction color => color.NotFoundBehavior.ToString(),
        _ => null
    };

    private void OnActionExecuted(object? sender, MacroExecutionEventArgs e)
    {
        var match = e.MatchResult;
        _entries.Writer.TryWrite(new Entry("StepFinished", Clip(e.MacroPath), e.RoundNumber, e.ActionIndex + 1,
            e.Action?.Type.ToString(), Policy(e.Action), e.Outcome.ToString(),
            match is { Found: false } ? match.FailureReason.ToString() : null,
            e.Outcome == MacroStepOutcome.Failed ? Clip(e.Message) : null,
            (long)Stopwatch.GetElapsedTime(e.StartedTimestamp).TotalMilliseconds));
    }

    private void OnExecutionCompleted(object? sender, MacroExecutionEventArgs e)
    {
        var started = _runStarted;
        _runStarted = 0;
        _entries.Writer.TryWrite(new Entry("RunFinished", Clip(e.MacroPath), e.RoundNumber,
            e.Action == null ? null : e.ActionIndex + 1, e.Action?.Type.ToString(), Policy(e.Action),
            e.WasCancelled ? "Cancelled" : e.Outcome.ToString(),
            e.WasCancelled ? "StopRequested" : !e.Success ? e.MatchResult?.FailureReason.ToString() : null,
            Clip(e.Message), started == 0 ? null : (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private async Task WriteAsync()
    {
        var current = Path.Combine(_directory, "macro.log");
        var previous = Path.Combine(_directory, "macro.previous.log");
        FileStream? stream = null;
        long retryAfter = 0;
        try
        {
            await foreach (var entry in _entries.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (Stopwatch.GetTimestamp() < retryAfter)
                {
                    Interlocked.Increment(ref _dropped);
                    continue;
                }
                var dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped != 0) entry.DroppedEntries = dropped;
                try
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
                    if (stream == null)
                    {
                        Directory.CreateDirectory(_directory);
                        stream = new FileStream(current, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
                    }
                    if (stream.Length + bytes.Length + 1 > MaxFileBytes)
                    {
                        stream.Dispose();
                        stream = null;
                        File.Move(current, previous, overwrite: true);
                        stream = new FileStream(current, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete);
                    }
                    stream.Write(bytes);
                    stream.WriteByte((byte)'\n');
                    if (!_entries.Reader.TryPeek(out _) || entry.Event == "RunFinished") stream.Flush();
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    Debug.WriteLine($"Macro log: {ex.Message}");
                    CloseStream(stream);
                    stream = null;
                    Interlocked.Add(ref _dropped, dropped + 1);
                    retryAfter = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                }
            }
        }
        finally { CloseStream(stream); }
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException;

    private static void CloseStream(FileStream? stream)
    {
        try { stream?.Dispose(); }
        catch (Exception ex) when (IsFileError(ex)) { Debug.WriteLine($"Macro log: {ex.Message}"); }
    }

    public void Dispose()
    {
        _executor.StateChanged -= OnStateChanged;
        _executor.ActionExecuted -= OnActionExecuted;
        _executor.ExecutionCompleted -= OnExecutionCompleted;
        _entries.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }
}
