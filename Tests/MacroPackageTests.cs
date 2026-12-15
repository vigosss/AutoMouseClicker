using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddMacroPackageTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Macro ZIP keeps linked actions, jump cycles and shared templates without hotkeys", MacroPackageRoundTrip));
        tests.Add(("Invalid macro packages leave the library and existing exports intact", MacroPackageFailures));
        tests.Add(("Macro package commands respect selection and execution state", MacroPackageCommands));
    }

    private static Task MacroPackageRoundTrip()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-Package-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            var packages = new MacroPackageService(storage, screenshots);
            using var bitmap = new System.Drawing.Bitmap(5, 4);
            var primary = screenshots.SaveBitmap(bitmap, "primary");
            bitmap.SetPixel(0, 0, System.Drawing.Color.Red);
            var alternate = screenshots.SaveBitmap(bitmap, "alternate");
            var find = new FindImageAction
            {
                ImagePath = primary, Note = "主图", CaptureDpi = 120,
                AlternateTemplates = [new() { ImagePath = Path.GetFileName(alternate), ClickPoint = new() { X = .25 } }]
            };
            var worker = new MacroProfile { Name = "Worker", Hotkey = new(), Actions = [find] };
            var hidden = new MacroProfile { Name = "After jump", Actions = [new WaitAction()] };
            var entry = new MacroProfile
            {
                Name = "入口", Hotkey = new(), LoopEnabled = true, LoopCount = 3, LoopIntervalMs = 120,
                Actions = [new FindImageAction { ImagePath = Path.GetFileName(primary) },
                    RunMacro(worker, MacroTransferMode.Jump), RunMacro(hidden)]
            };
            worker.Actions.Add(RunMacro(entry, MacroTransferMode.Jump));
            MacroProfile[] library = [entry, worker, hidden, new() { Name = "Unrelated" }];
            storage.SaveMacros(library);
            var zipPath = Path.Combine(directory.FullName, "portable.zip");
            packages.ExportToFile(entry, library, zipPath);
            Check(entry.Hotkey != null && worker.Hotkey != null && find.ImagePath == primary);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                Equal(3, zip.Entries.Count);
                using var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open());
                var manifest = reader.ReadToEnd();
                Check(!manifest.Contains("Hotkey") && !manifest.Contains("Unrelated") && !manifest.Contains("primary.png"));
            }
            var imported = packages.ImportFromFile(zipPath, library);
            Equal(3, imported.Count);
            Check(imported.All(copy => copy.Hotkey == null && library.All(original => original.Id != copy.Id)));
            Equal("入口 (2)", imported[0].Name);
            Check(imported[0].LoopEnabled && imported[0].LoopCount == 3 && imported[0].LoopIntervalMs == 120);
            var reloaded = storage.LoadAll();
            Sequence(library.Concat(imported).Select(m => m.Id), reloaded.Select(m => m.Id));
            var root = reloaded[4];
            var target = reloaded[5];
            Equal(target.Id, ((ExecuteMacroAction)root.Actions[1]).TargetMacroId);
            Equal(reloaded[6].Id, ((ExecuteMacroAction)root.Actions[2]).TargetMacroId);
            Equal(root.Id, ((ExecuteMacroAction)target.Actions[1]).TargetMacroId);
            var image = (FindImageAction)target.Actions[0];
            Equal("主图", image.Note);
            Equal(.25, image.AlternateTemplates.Single().ClickPoint!.X);
            Equal(((FindImageAction)root.Actions[0]).ImagePath, image.ImagePath);
            Equal(4, screenshots.ListScreenshots().Length);
            foreach (var (oldPath, newName) in new[] { (primary, image.ImagePath), (alternate, image.AlternateTemplates[0].ImagePath) })
            {
                Check(!Path.IsPathRooted(newName) && newName != Path.GetFileName(oldPath));
                Sequence(File.ReadAllBytes(oldPath), File.ReadAllBytes(Path.Combine(screenshots.GetScreenshotDirectory(), newName)));
            }
            CheckedMacroPlan(root, target, reloaded[6]);
            var fresh = new MacroStorageService(Path.Combine(directory.FullName, "other"));
            using var templates = new ScreenCaptureService(Path.Combine(fresh.DataDirectory, "screenshots"));
            var copies = new MacroPackageService(fresh, templates).ImportFromFile(zipPath, []);
            Equal(entry.Name, copies[0].Name);
            Equal(2, templates.ListScreenshots().Length);
            Equal(3, fresh.LoadAll().Count);
            CheckedMacroPlan(copies[0], copies[1], copies[2]);
        }
        finally { directory.Delete(recursive: true); }
        return Task.CompletedTask;
    }

    private static async Task MacroPackageFailures()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-BrokenPackage-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            var packages = new MacroPackageService(storage, screenshots);
            using var bitmap = new System.Drawing.Bitmap(3, 3);
            var photo = screenshots.SaveBitmap(bitmap, "keep");
            var png = File.ReadAllBytes(photo);
            var existing = new MacroProfile { Name = "Keep", Actions = [new WaitAction()] };
            var existingPath = storage.Save(existing);
            var originalBytes = File.ReadAllBytes(existingPath);
            var zipPath = Path.Combine(directory.FullName, "broken.zip");

            async Task Reject(MacroProfile[] items, params (string Name, byte[] Data)[] files)
            {
                using (var file = File.Create(zipPath))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    using (var json = zip.CreateEntry("manifest.json").Open())
                        JsonSerializer.Serialize(json, new { Version = 1, EntryId = items[0].Id, Macros = items }, JsonOptions());
                    foreach (var (name, data) in files)
                    {
                        using var entry = zip.CreateEntry(name).Open();
                        entry.Write(data);
                    }
                }
                await Throws<InvalidDataException>(() =>
                {
                    packages.ImportFromFile(zipPath, [existing]);
                    return Task.CompletedTask;
                });
                Equal(existing.Id, storage.LoadAll().Single().Id);
                Sequence(originalBytes, File.ReadAllBytes(existingPath));
                Equal(photo, screenshots.ListScreenshots().Single());
                Sequence(png, File.ReadAllBytes(photo));
                Check(!directory.GetDirectories(".import-*").Any());
            }

            var missing = new MacroProfile { Name = "Missing dependency", Actions = [RunMacro(existing)] };
            await Reject([missing]); // The matching installed ID must never be used to satisfy a missing link.
            await Reject([existing, existing.DeepClone()]);
            await Reject([existing], ("../unwanted.png", png));
            await Reject([existing], ("manifest.json", []));
            var find = new FindImageAction { ImagePath = "images/0.png" };
            var root = new MacroProfile { Name = "Template", Actions = [find] };
            await Reject([root]);
            find.ImagePath = "images/../keep.png";
            await Reject([root], (find.ImagePath, png));
            find.ImagePath = "images/0.png";
            find.AlternateTemplates.Add(new() { ImagePath = "images/1.png" });
            await Reject([root], ("images/0.png", png), ("images/1.png", [0, 1, 2]));
            var originalZip = File.ReadAllBytes(zipPath);
            File.WriteAllText(Path.Combine(screenshots.GetScreenshotDirectory(), "broken.png"), "broken");
            find.ImagePath = "keep.png";
            find.AlternateTemplates[0].ImagePath = "broken.png";
            await Throws<InvalidDataException>(() =>
            {
                packages.ExportToFile(root, [root], zipPath);
                return Task.CompletedTask;
            });
            Sequence(originalZip, File.ReadAllBytes(zipPath));
            Check(!directory.GetFiles("*.tmp").Any());
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task MacroPackageCommands()
    {
        var directory = Directory.CreateTempSubdirectory("MingAutoClicker-PackageCommands-");
        try
        {
            var storage = new MacroStorageService(directory.FullName);
            using var screenshots = new ScreenCaptureService(Path.Combine(directory.FullName, "screenshots"));
            using var matching = new ImageMatchService(screenshots);
            var sender = new FakeInputSender();
            using var executor = new MacroExecutor(matching, screenshots, new MacroInputService(sender));
            using var hotkeys = new MacroTestHotkeys();
            using var vm = new MainViewModel(storage, screenshots, matching, executor, hotkeys,
                new AppSettingsService(), new AppSettings(), new AutoClickService(),
                new RecordingStorageService(Path.Combine(directory.FullName, "recordings.json")), new GlobalHookService(), CreateTestPlayback(sender));
            vm.CurrentTabIndex = 1;
            Check(vm.ImportMacroCommand.CanExecute(null) && !vm.ExportMacroCommand.CanExecute(null));
            vm.Macros.Add(new() { Name = "Wait", Actions = [new WaitAction()] });
            vm.SelectedMacro = vm.Macros[0];
            Check(vm.ExportMacroCommand.CanExecute(null));
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(vm.IsMacroSessionActive) && !vm.IsMacroSessionActive)
                    idle.TrySetResult();
            };
            vm.MacroPrimaryActionCommand.Execute(null);
            Check(!vm.ImportMacroCommand.CanExecute(null) && !vm.ExportMacroCommand.CanExecute(null));
            await vm.PrepareForExitAsync(TimeSpan.FromSeconds(3));
            await idle.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(!vm.ImportMacroCommand.CanExecute(null) && !vm.ExportMacroCommand.CanExecute(null));
            vm.CancelExitPreparation();
            Check(vm.ImportMacroCommand.CanExecute(null) && vm.ExportMacroCommand.CanExecute(null));
            Equal(0, sender.Batches.Count);
        }
        finally { directory.Delete(recursive: true); }
    }
}
