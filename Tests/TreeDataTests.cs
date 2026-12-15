using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddTreeDataTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Tree migration preserves the original macro and node identities", TreeMigration));
        tests.Add(("Tree cloning and preflight preserve branches, scope and dependencies", TreeReferences));
        tests.Add(("Expression validation respects custom code scope and reserved names", TreeExpressionScope));
        tests.Add(("Nested templates, macros and recordings survive repeated ZIP imports", TreePackage));
    }

    private static async Task TreeMigration()
    {
        var directory = Directory.CreateTempSubdirectory("macro-tree-migration-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            var path = Path.Combine(directory.FullName, "Old_legacy.json");
            const string original = """
                {"Id":"legacy","Name":"Old","LoopEnabled":true,"LoopCount":2,"LoopIntervalMs":200,
                 "Actions":[{"Type":"Wait","WaitSeconds":0.2},{"Type":"FindImage","ImagePath":"a.png",
                   "NotFoundBehavior":"EndRound","OffsetX":-2}]}
                """;
            File.WriteAllText(path, original);
            var profile = storage.Load(path);
            Equal(MacroProfile.CurrentSchemaVersion, profile.SchemaVersion);
            Equal("legacy", profile.Id);
            Check(profile.LoopEnabled && profile.LoopCount == 2 && profile.LoopIntervalMs == 200);
            Check(profile.Actions[1] is FindImageAction { NotFoundBehavior: ImageNotFoundBehavior.EndRound,
                OffsetX: -2, Attempts: 1, Enabled: true, Breakpoint: false });
            var ids = profile.Actions.Select(node => node.Id).ToList();
            Equal(2, ids.Distinct().Count());
            Sequence(ids, storage.Load(path).Actions.Select(node => node.Id));
            Equal(original, File.ReadAllText(directory.GetDirectories("Backups").Single().GetFiles().Single().FullName));

            var invalid = profile.DeepClone();
            invalid.Actions[1].Id = invalid.Actions[0].Id;
            await Throws<InvalidDataException>(() => Task.FromResult(storage.Save(invalid)));
            Sequence(ids, storage.Load(path).Actions.Select(node => node.Id));
            var future = Path.Combine(directory.FullName, "Future.json");
            const string unsupported = """{"SchemaVersion":999,"Id":"new","Name":"new","Actions":[]}""";
            File.WriteAllText(future, unsupported);
            Equal(1, storage.LoadAll().Count);
            Check(!storage.LastLoadCompleted);
            Equal(unsupported, File.ReadAllText(future));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Task TreeReferences()
    {
        var capture = new FindImageAction
        {
            ImagePath = "button.png", Operation = "SaveResult", VariableName = "result", Attempts = 3, RetryIntervalMs = 250
        };
        var branch = new FlowAction
        {
            Kind = FlowKind.If, Expression = "result.found and result.score >= 0.8", Breakpoint = true,
            Children = [new MouseClickAction { PositionSource = ClickPositionSource.Variable, VariableName = "result.position" }],
            ElseChildren = [new FlowAction { Kind = FlowKind.Stop, Text = "No match" }]
        };
        var macro = new MacroProfile { Name = "Report", Actions = [capture, branch] };
        Check(MacroTreeValidator.TryValidate(macro, out var error), error);
        var original = JsonSerializer.Serialize(macro, JsonOptions());
        var clone = JsonSerializer.Deserialize<MacroProfile>(original, JsonOptions())!.DeepClone();
        Equal(original, JsonSerializer.Serialize(clone, JsonOptions()));
        var ids = MacroTree.Flatten(macro.Actions).Select(node => node.Id).ToList();
        MacroTree.RenewIds(clone.Actions[1]);
        Check(!MacroTree.Flatten(clone.Actions.Skip(1)).Any(node => ids.Contains(node.Id)));
        clone.Actions[1].Children.Clear();
        Equal(1, branch.Children.Count);
        Equal(4, ids.Count);
        branch.Enabled = false;
        Sequence(new MacroAction[] { capture }, MacroTree.EnabledNodes(macro.Actions));
        branch.Enabled = true;

        capture.Enabled = false;
        Check(!MacroTreeValidator.TryValidate(macro, out var missing) && missing.Contains("result"));
        capture.Enabled = true;
        branch.Expression = "result.invalid";
        Check(!MacroTreeValidator.TryValidate(macro, out _));
        branch.Expression = "result.found and string.len('literal') > 0";
        branch.Children.Add(new FlowAction { Kind = FlowKind.SetVariable, Name = "localValue", Expression = "3" });
        branch.ElseChildren.Insert(0, new FlowAction { Kind = FlowKind.Log, Text = "else" });
        macro.Actions.Add(new FlowAction { Kind = FlowKind.If, Expression = "localValue > 1" });
        Check(!MacroTreeValidator.TryValidate(macro, out var scope) && scope.Contains("localValue"));
        macro.Actions.RemoveAt(2);
        var loop = new FlowAction { Kind = FlowKind.Loop, Count = 0, Children = [new FlowAction { Kind = FlowKind.Break }] };
        macro.Actions.Add(loop);
        Check(MacroTreeValidator.TryValidate(macro, out error), error);
        loop.Kind = FlowKind.If;
        loop.Expression = "true";
        Check(!MacroTreeValidator.TryValidate(macro, out _));
        macro.Actions.RemoveAt(2);
        var block = new FlowAction { Kind = FlowKind.DefineBlock, Name = "A",
            Children = [new FlowAction { Kind = FlowKind.CallBlock, Name = "B" }] };
        macro.Actions.Add(block);
        Check(!MacroTreeValidator.TryValidate(macro, out _));
        macro.Actions.Add(new FlowAction { Kind = FlowKind.DefineBlock, Name = "B",
            Children = [new FlowAction { Kind = FlowKind.CallBlock, Name = "A" }] });
        Check(!MacroTreeValidator.TryValidate(macro, out _));
        block.Children.Clear();

        var target = new MacroProfile { Name = "Script", Script = "log('done')" };
        branch.Children.Add(RunMacro(target, MacroTransferMode.Jump));
        branch.ElseChildren.Insert(0, new ExecuteMacroAction { TargetMacroId = "missing" });
        Check(!MacroExecutionPlan.TryCreate(macro, [macro, target], [], _ => "", out _, out error) && error.Contains("missing"));
        branch.ElseChildren[0].Enabled = false;
        var plan = CheckedMacroPlan(macro, target);
        Equal(2, plan.Profiles.Count());
        target.Script = "changed";
        Equal("log('done')", plan.Profiles.Single(profile => profile.Id == target.Id).Script);
        return Task.CompletedTask;
    }

    private static Task TreeExpressionScope()
    {
        var code = new FlowAction { Kind = FlowKind.Script, Text = "x = math.floor(3.7)" };
        var condition = new FlowAction { Kind = FlowKind.If, Expression = "x == 3 and not false" };
        var outer = new FlowAction { Kind = FlowKind.If, Expression = "true", Children = [code, condition] };
        var profile = new MacroProfile { Actions = [outer] };
        Check(MacroTreeValidator.TryValidate(profile, out var error), error);
        _ = new ScriptFiber(new MacroScript(profile));
        code.Enabled = false;
        Check(!MacroTreeValidator.TryValidate(profile, out _));
        code.Enabled = true;
        outer.ElseChildren.Add(new FlowAction { Kind = FlowKind.If, Expression = "x > 0" });
        Check(!MacroTreeValidator.TryValidate(profile, out _));
        outer.ElseChildren.Clear();
        var assignment = new FlowAction { Kind = FlowKind.SetVariable, Name = "action", Expression = "1" };
        profile.Actions.Add(assignment);
        Check(!MacroTreeValidator.TryValidate(profile, out _));
        assignment.Name = "value";
        assignment.Expression = "x";
        Check(!MacroTreeValidator.TryValidate(profile, out _));
        assignment.Expression = "math.max(4, 5)";
        Check(MacroTreeValidator.TryValidate(profile, out error), error);
        return Task.CompletedTask;
    }

    private static async Task TreePackage()
    {
        var directory = Directory.CreateTempSubdirectory("macro-tree-package-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var images = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            using var bitmap = new System.Drawing.Bitmap(3, 4);
            var primary = images.SaveBitmap(bitmap, "primary");
            var alternate = images.SaveBitmap(bitmap, "alternate");
            var recordings = new RecordingStorageService(Path.Combine(directory.FullName, "recordings.json"));
            var recording = new Recording
            {
                Name = "Save", Hotkey = new(), DesktopBounds = new() { Width = 1920, Height = 1080 },
                Actions = [new RecordedAction { Type = RecordedActionType.MouseMove, X = 10, Y = 5 }]
            };
            recordings.Save(recording);
            var playback = new FlowAction { Kind = FlowKind.Playback, RecordingId = recording.Id };
            var search = new FindImageAction { ImagePath = primary, AlternateTemplates = [new() { ImagePath = alternate }] };
            var worker = new MacroProfile { Name = "Worker", Script = "log('worker')", Actions = [playback] };
            var branch = new FlowAction
            {
                Kind = FlowKind.If, Expression = "true", Children = [RunMacro(worker)],
                ElseChildren = [search, new FlowAction { Kind = FlowKind.Playback, RecordingId = recording.Id }]
            };
            var macro = new MacroProfile { Name = "Root", Actions = [branch] };
            Check(!MacroExecutionPlan.TryCreate(macro, [macro, worker], [], _ => "", out _, out _));
            Check(MacroExecutionPlan.TryCreate(macro, [macro, worker], [], _ => "", out var plan, out var error, [recording]), error);
            recording.Actions[0].X = 70;
            Equal(10, plan!.Recordings.Single().Actions[0].X);
            Equal(0, images.CleanupUnusedScreenshots([macro]));

            var file = Path.Combine(directory.FullName, "report.zip");
            var packages = new MacroPackageService(storage, images, recordings);
            packages.ExportToFile(macro, [macro, worker], file);
            using (var zip = ZipFile.OpenRead(file)) Equal(4, zip.Entries.Count);
            var first = packages.ImportFromFile(file, []);
            var firstRecording = packages.ImportedRecordings.Single();
            Check(firstRecording.Id != recording.Id && firstRecording.Hotkey == null);
            var second = packages.ImportFromFile(file, first);
            var secondRecording = packages.ImportedRecordings.Single();
            Check(secondRecording.Id != firstRecording.Id && first[0].Id != second[0].Id);
            Equal(3, recordings.LoadAll().Count);
            foreach (var (profiles, expected) in new[] { (first, firstRecording), (second, secondRecording) })
            {
                var imported = profiles[0].Actions[0];
                Equal(profiles[1].Id, ((ExecuteMacroAction)imported.Children.Single()).TargetMacroId);
                Equal(expected.Id, ((FlowAction)profiles[1].Actions.Single()).RecordingId);
                Equal(expected.Id, ((FlowAction)imported.ElseChildren[1]).RecordingId);
                var find = (FindImageAction)imported.ElseChildren[0];
                Check(find.GetTemplates().All(t => File.Exists(Path.Combine(images.GetScreenshotDirectory(), t.ImagePath))));
            }
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Update)) zip.GetEntry("recordings/0.json")!.Delete();
            await Throws<InvalidDataException>(() => Task.FromResult(packages.ImportFromFile(file, first)));
            Equal(3, recordings.LoadAll().Count);
            Equal(4, storage.LoadAll().Count);
            Equal(6, images.ListScreenshots().Length);
        }
        finally { directory.Delete(recursive: true); }
    }
}
