using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels;

public partial class MainViewModel
{
    public ICommand ImportMacroCommand { get; private set; } = null!;
    public ICommand ExportMacroCommand { get; private set; } = null!;

    private bool CanUseMacroPackages => !_exitPending && IsNavigationEnabled;

    private void InitializeMacroPackageCommands()
    {
        ImportMacroCommand = new RelayCommand(_ => ImportMacro(), _ => CanUseMacroPackages);
        ExportMacroCommand = new RelayCommand(_ => ExportMacro(), _ => CanUseMacroPackages && SelectedMacro != null);
    }

    private void ImportMacro()
    {
        if (!CanUseMacroPackages) return;
        var strings = LocalizationService.Current;
        try
        {
            var dialog = new OpenFileDialog { Filter = strings.GetString("MacroPackageFilter") };
            if (dialog.ShowDialog() != true || !CanUseMacroPackages) return;

            var packages = new MacroPackageService(_storageService, _screenCaptureService, RecordingPageViewModel.Storage);
            var imported = packages.ImportFromFile(dialog.FileName, Macros);
            foreach (var recording in packages.ImportedRecordings) RecordingPageViewModel.AddImported(recording);
            foreach (var macro in imported) Macros.Add(macro);
            SelectedMacro = imported[0];
            StatusMessage = strings.Format("MacroPackageImported", imported.Count, SelectedMacro.Name);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, strings.GetString("MacroPackageImportError"), MessageBoxImage.Error);
        }
    }

    private void ExportMacro()
    {
        if (!CanUseMacroPackages || SelectedMacro is not { } selected) return;
        var strings = LocalizationService.Current;
        try
        {
            var dialog = new SaveFileDialog
            {
                Filter = strings.GetString("MacroPackageFilter"),
                DefaultExt = ".zip",
                FileName = string.Join("_", selected.Name.Split(Path.GetInvalidFileNameChars())) + ".zip"
            };
            if (dialog.ShowDialog() != true || !CanUseMacroPackages || SelectedMacro != selected) return;

            var packages = new MacroPackageService(_storageService, _screenCaptureService, RecordingPageViewModel.Storage);
            packages.ExportToFile(selected, Macros, dialog.FileName);
            StatusMessage = strings.Format("MacroPackageExported", dialog.SafeFileName);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, strings.GetString("MacroPackageExportError"), MessageBoxImage.Error);
        }
    }
}
