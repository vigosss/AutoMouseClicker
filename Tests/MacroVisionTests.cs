using Emgu.CV.Structure;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddMacroVisionTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("A locked screenshot serves images and color regions but never authorizes stale clicks", MacroVisionFrame));
        tests.Add(("SaveAll exposes multiple matches without implicitly choosing a click target", MacroVisionCandidates));
        tests.Add(("Uniform margins preserve padded templates against screen edges", MacroVisionPaddedEdge));
        tests.Add(("OCR validates input and supports installed Windows recognizers on a locked frame", MacroVisionOcrChecks));
    }

    private static Task MacroVisionPaddedEdge()
    {
        using var fixture = new ImageMatchFixture();
        using var icon = ImagePattern(24, 24);
        using var padded = ImageBackground(48, 48);
        ImagePaste(padded, icon, 12, 12);
        var action = fixture.Action(padded);
        using var desktop = ImageBackground(963, 545);
        var origin = new System.Drawing.Point(-963, -545);
        ImagePaste(desktop, padded, desktop.Width - padded.Width, desktop.Height - padded.Height);
        var result = fixture.Matcher.MatchFrame(desktop, action, origin);
        Check(result.Found);
        Equal(-24, result.X);
        Equal(-24, result.Y);
        ImagePaste(desktop, padded, 0, 0);
        Equal(MatchFailureReason.Ambiguous, fixture.Matcher.MatchFrame(desktop, action, origin).FailureReason);
        return Task.CompletedTask;
    }

    private static async Task MacroVisionFrame()
    {
        using var template = ImagePattern();
        using var desktop = ImageBackground();
        ImagePaste(desktop, template, 90, 70);
        desktop[6, 7] = new Bgr(0, 10, 200);
        var frames = new ImageTestFrameSource(desktop, _ => { });
        using var fixture = new ImageMatchFixture(frames);
        using var vision = new MacroVision(fixture.Matcher, new ColorSearchService(frames));
        var image = fixture.Action(template);
        image.Operation = "SaveResult";
        image.VariableName = "result";
        vision.Lock();
        desktop.SetValue(new Bgr(200, 200, 200));
        var result = await vision.SearchAsync(image, default);
        Check(result.Found);
        var color = new FindColorAction
        {
            TargetColor = "#C80A00", Tolerance = 0,
            SearchScope = new() { Kind = ImageSearchScopeKind.Region, X = 3, Y = 4, Width = 20, Height = 12 }
        };
        var pixel = await vision.SearchColorAsync(color, default, false);
        Check(pixel.Found && pixel.X == 7 && pixel.Y == 6);
        Equal(1, frames.Captures);
        Check(!await vision.VerifyAsync(image, result, default));
        Equal(MatchFailureReason.TargetChanged, (await vision.SearchColorAsync(color, default)).FailureReason);
        Equal(MatchFailureReason.TargetChanged, (await vision.SearchVerifiedAsync(image, default)).FailureReason);
        color.SearchScope.X = -5;
        Equal(MatchFailureReason.ScopeUnavailable, (await vision.SearchColorAsync(color, default, false)).FailureReason);
        Check((await vision.SearchAsync(image, default)).Found);
        vision.Unlock();
        Check(!vision.IsLocked && !(await vision.SearchAsync(image, default)).Found);
        vision.Unlock();
    }

    private static async Task MacroVisionCandidates()
    {
        using var template = ImagePattern();
        using var desktop = ImageBackground();
        ImagePaste(desktop, template, 30, 20);
        ImagePaste(desktop, template, 150, 125);
        var frames = new ImageTestFrameSource(desktop, _ => { });
        using var fixture = new ImageMatchFixture(frames);
        using var vision = new MacroVision(fixture.Matcher, new ColorSearchService(frames));
        var image = fixture.Action(template);
        image.Operation = "SaveAll";
        image.VariableName = "results";
        var all = await vision.SearchAsync(image, default);
        Check(all.Found && all.Candidates.Count == 2);
        Check(all.Candidates[0].Y < all.Candidates[1].Y);
        Check(!await vision.VerifyAsync(image, all, default));
        image.Operation = "SaveResult";
        Equal(MatchFailureReason.Ambiguous, (await vision.SearchAsync(image, default)).FailureReason);
        image.SelectionMode = ImageSelectionMode.Ordered;
        image.MatchIndex = 2;
        var chosen = await vision.SearchAsync(image, default);
        Check(chosen.Found && await vision.VerifyAsync(image, chosen, default));
    }

    private static async Task MacroVisionOcrChecks()
    {
        using var desktop = ImageBackground();
        var frames = new ImageTestFrameSource(desktop, _ => { });
        using var fixture = new ImageMatchFixture(frames);
        using var vision = new MacroVision(fixture.Matcher, new ColorSearchService(frames));
        var action = new FlowAction { Kind = FlowKind.Ocr, Name = "text" };
        await Throws<ArgumentException>(() => vision.ReadTextAsync(action, default));
        action.EndX = 100;
        action.EndY = 60;
        await Throws<OperationCanceledException>(() => vision.ReadTextAsync(action, new CancellationToken(true)));
        Equal(0, frames.Captures);
        vision.Lock();
        if (Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages() == null)
            await Throws<InvalidOperationException>(() => vision.ReadTextAsync(action, default));
        else
            Check(string.IsNullOrWhiteSpace(await vision.ReadTextAsync(action, default)));
        Equal(1, frames.Captures);
    }
}
