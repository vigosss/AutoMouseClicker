using System.IO;
using System.Text.Json;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static async Task MacroLogRecordsRun()
    {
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
        var path = Path.GetTempFileName();
        try
        {
            using var fixture = new ImageExecutionFixture();
            using var log = new MacroRunLog(fixture.Executor, path);
            var result = await fixture.Run(new MacroProfile { Actions = [new KeyPressAction()] });
            Check(result.Success, result.Message);
            Equal(1, fixture.Sender.Batches.Count);
        }
        finally { File.Delete(path); }
    }
}
