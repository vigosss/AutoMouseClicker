using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Settings;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static async Task MacroLogImageTimeouts()
    {
        var directory = Directory.CreateTempSubdirectory("Ming-ImageTimeoutLog-");
        try
        {
            foreach (var duringVerification in new[] { false, true })
            {
                using var fixture = new ImageExecutionFixture();
                using var log = new MacroRunLog(fixture.Executor, directory.FullName);
                fixture.Action.NotFoundBehavior = ImageNotFoundBehavior.SkipStep;
                fixture.Action.TimeoutMs = duringVerification ? 5000 : 30;
                fixture.Frames.OnCapture = () =>
                {
                    if (fixture.Frames.Captures == (duringVerification ? 2 : 1))
                        Thread.Sleep(duringVerification ? 400 : 60);
                };
                var result = await fixture.Run(fixture.Action);
                Equal(!duringVerification, result.Success);
            }

            var entries = File.ReadAllLines(Path.Combine(directory.FullName, "macro.log"))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            var steps = entries.Where(e => e.GetProperty("event").GetString() == "StepFinished").ToArray();
            Equal(2, steps.Length);
            Equal("Skipped", steps[0].GetProperty("outcome").GetString());
            Equal("WaitDeadline", steps[0].GetProperty("timeoutKind").GetString());
            Check(steps[0].GetProperty("detail").GetString()!
                .Contains(LocalizationService.Current.GetString("MatchWaitSearchIncomplete")));
            Equal("Failed", steps[1].GetProperty("outcome").GetString());
            Equal("VerificationBudget", steps[1].GetProperty("timeoutKind").GetString());
            Equal("VerificationBudget", entries.Last().GetProperty("timeoutKind").GetString());
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task MacroLogRecordsRun()
    {
        Equal(AppContext.BaseDirectory, MacroRunLog.DefaultDirectory);
        var directory = Directory.CreateTempSubdirectory("Ming-MacroLog-");
        try
        {
            using var fixture = new ImageExecutionFixture();
            fixture.Frames.ShowTarget = false;
            fixture.Action.NotFoundBehavior = ImageNotFoundBehavior.SkipStep;
            var profile = new MacroProfile
            {
                Name = "日志测试", Actions = [fixture.Action],
                LoopEnabled = true, LoopCount = 0, LoopIntervalMs = 0
            };
            // The next entry should rotate this log before it would exceed the size limit.
            var logPath = Path.Combine(directory.FullName, "macro.log");
            using (var old = File.Create(logPath)) old.SetLength(1024 * 1024);
            using (var log = new MacroRunLog(fixture.Executor, directory.FullName))
            {
                Equal(directory.FullName, log.DirectoryPath);
                fixture.Executor.ActionExecuted += (_, e) =>
                {
                    if (e.RoundNumber == 2) fixture.Executor.Stop();
                };
                Check(!(await fixture.Run(profile)).Success);
            }

            Check(File.Exists(Path.Combine(directory.FullName, "macro.previous.log")));
            var entries = File.ReadAllLines(logPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            Equal("RunStarted", entries.First().GetProperty("event").GetString());
            Equal(0, entries.First().GetProperty("loopCount").GetInt32());
            var steps = entries.Where(e => e.GetProperty("event").GetString() == "StepFinished").ToArray();
            Sequence(new[] { 1, 2 }, steps.Select(e => e.GetProperty("round").GetInt32()));
            foreach (var step in steps)
            {
                Equal(profile.Name, step.GetProperty("macro").GetString());
                Equal(1, step.GetProperty("step").GetInt32());
                Equal("FindImage", step.GetProperty("action").GetString());
                Equal("Skipped", step.GetProperty("outcome").GetString());
                Equal("SkipStep", step.GetProperty("policy").GetString());
                Equal("BelowThreshold", step.GetProperty("reason").GetString());
                Check(step.GetProperty("elapsedMs").GetInt64() >= 0);
            }
            Equal("RunFinished", entries.Last().GetProperty("event").GetString());
            Equal("Cancelled", entries.Last().GetProperty("outcome").GetString());
            Equal("StopRequested", entries.Last().GetProperty("reason").GetString());
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task MacroLogUnwritable()
    {
        var directory = Directory.CreateTempSubdirectory("Ming-MacroLog-");
        var current = Path.Combine(directory.FullName, "macro.log");
        var previous = Path.Combine(directory.FullName, "macro.previous.log");
        try
        {
            using (var locked = File.Create(current))
            {
                // This directory exists, but the current log cannot be opened for appending.
                await VerifyUnavailable(directory.FullName);
                locked.SetLength(1024 * 1024);
            }
            await VerifyUnavailable(current); // A file in place of the directory.

            using var fixture = new ImageExecutionFixture();
            var log = new MacroRunLog(fixture.Executor, directory.FullName);
            using (log)
            {
                using (File.Create(previous))
                {
                    // The current log can be opened, but the locked backup cannot be replaced.
                    await RunKeyMacro(fixture);
                    Check(SpinWait.SpinUntil(() => !string.IsNullOrWhiteSpace(log.LastWriteError),
                        TimeSpan.FromSeconds(5)), "Expected the failed log rotation to reach Settings.");
                    var settings = new HotkeySettingsWindow(HotkeyGesture.Default, LocalizationService.Current.SelectedLanguage,
                        (_, _) => throw new InvalidOperationException(), log);
                    try
                    {
                        var error = (TextBlock)settings.FindName("MacroLogErrorText");
                        Equal(Visibility.Visible, error.Visibility);
                        Check(error.Text.Contains(directory.FullName) && error.Text.Contains(log.LastWriteError!));
                    }
                    finally { settings.Close(); }
                    Equal(1024L * 1024, new FileInfo(current).Length);
                    Equal(0L, new FileInfo(previous).Length);
                }
                // The writer backs off for one second after an I/O failure.
                await Task.Delay(TimeSpan.FromMilliseconds(1100));
                await RunKeyMacro(fixture);
                Equal(2, fixture.Sender.Batches.Count);
            }
            Check(log.LastWriteError == null, "A successful write should clear the previous failure.");
            Equal(1024L * 1024, new FileInfo(previous).Length);
            var last = JsonSerializer.Deserialize<JsonElement>(File.ReadAllLines(current).Last());
            Equal("RunFinished", last.GetProperty("event").GetString());
        }
        finally { directory.Delete(recursive: true); }

        static async Task VerifyUnavailable(string directoryPath)
        {
            using var fixture = new ImageExecutionFixture();
            var log = new MacroRunLog(fixture.Executor, directoryPath);
            using (log)
            {
                Equal(directoryPath, log.DirectoryPath);
                await RunKeyMacro(fixture);
                Equal(1, fixture.Sender.Batches.Count);
            }
            // Dispose drains queued entries, including failed writes reported to Settings.
            Check(!string.IsNullOrWhiteSpace(log.LastWriteError));
        }

        static async Task RunKeyMacro(ImageExecutionFixture fixture)
        {
            var result = await fixture.Run(new MacroProfile { Actions = [new KeyPressAction()] });
            Check(result.Success, result.Message);
        }
    }
}
