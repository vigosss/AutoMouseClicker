using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Schedules;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddScheduleWindowTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Schedule editor validates four frequencies and saves independent playback settings", ScheduleEditorFields));
        tests.Add(("Schedule editor warns only about other enabled tasks and prioritizes errors", ScheduleEditorSkipNotice));
        tests.Add(("Schedule windows render in both languages and track task and target changes", ScheduleWindowsLayout));
        tests.Add(("Schedule results stay inline and show detailed, colour-coded tooltips", ScheduleResultDisplay));
    }

    private static async Task ScheduleEditorSkipNotice()
    {
        using var fixture = new ScheduleFixture();
        var service = fixture.Service;
        var current = fixture.At(fixture.Clock.Now.AddHours(1)) with { Frequency = ScheduleFrequency.Daily };
        var other = fixture.At(fixture.Clock.Now.AddSeconds(1));
        var macro = new MacroProfile { Id = current.TargetId, Name = "Sample" };
        var create = new ScheduleEditorWindow([macro], [], service: service);
        var edit = new ScheduleEditorWindow([macro], [], current, service);
        try
        {
            var createText = (TextBlock)create.FindName("ValidationText");
            var editText = (TextBlock)edit.FindName("ValidationText");
            Equal(Visibility.Collapsed, createText.Visibility);
            service.Save(current);
            Equal(Visibility.Visible, createText.Visibility);
            Equal(Visibility.Collapsed, editText.Visibility);
            service.Save(other with { Enabled = false });
            Equal(Visibility.Collapsed, editText.Visibility);
            service.Save(other);
            Equal(Visibility.Visible, editText.Visibility);
            Equal(LocalizationService.Current.GetString("ScheduleEditorSkipNotice"), editText.Text);
            Equal((Brush)edit.FindResource("TextSecondaryBrush"), editText.Foreground);
            service.SetAllDisabled(true);
            Equal(Visibility.Collapsed, createText.Visibility);
            Equal(Visibility.Collapsed, editText.Visibility);
            service.SetAllDisabled(false);
            Equal(Visibility.Visible, editText.Visibility);

            ((TextBox)create.FindName("NameInput")).Text = "";
            ((Button)create.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            service.ExecuteAsync = (_, _, _) => Task.FromResult(new ScheduleResult(ScheduleResultKind.Skipped, "editing"));
            service.Start();
            await fixture.Clock.Advance(1000);
            Check(!service.Tasks.Single(t => t.Id == other.Id).Enabled);
            Equal(Visibility.Collapsed, editText.Visibility);
            service.SetAllDisabled(true);
            Equal(Visibility.Visible, createText.Visibility);
            Equal(LocalizationService.Current.GetString("ScheduleEditorNameRequired"), createText.Text);
            Equal((Brush)create.FindResource("DangerBrush"), createText.Foreground);
            PixelCheckNeverShown(create);
            PixelCheckNeverShown(edit);
        }
        finally { create.Close(); edit.Close(); }
    }

    private static Task ScheduleEditorFields()
    {
        using var fixture = new RecordingPageFixture();
        var recordings = fixture.ViewModel.Recordings;
        var macro = new MacroProfile { Name = "Macro", Actions = [new WaitAction()] };
        var editor = new ScheduleEditorWindow([macro], recordings);
        try
        {
            T Field<T>(string name) where T : FrameworkElement => (T)editor.FindName(name);
            var target = Field<ComboBox>("TargetBox");
            var time = Field<ScheduleTimePicker>("TimePicker");
            var panel = Field<UniformGrid>("WeekdaysPanel");
            var days = panel.Children.Cast<ToggleButton>().ToArray();
            Equal(7, days.Length);
            Equal(DayOfWeek.Monday, days[0].Tag);
            Equal(DayOfWeek.Sunday, days[6].Tag);
            Equal(Visibility.Collapsed, panel.Visibility);
            Check(!editor.TryGetTask(out _, out _));
            target.SelectedIndex = 0;
            time.Value = new DateTime(2000, 1, 1);
            Check(!editor.TryGetTask(out _, out _));
            time.Value = new DateTime(2099, 2, 28, 23, 15, 38, 9);
            Check(editor.TryGetTask(out var once, out var error), error);
            Equal(macro.Id, once.TargetId);
            Equal(ScheduleFrequency.Once, once.Frequency);
            Equal(9, once.LocalTime.Millisecond);
            Field<RadioButton>("HourlyChoice").IsChecked = true;
            Equal(ScheduleFrequency.Hourly, time.Frequency);
            Check(editor.TryGetTask(out var hourly, out error), error);
            Equal(ScheduleFrequency.Hourly, hourly.Frequency);
            Equal(0, hourly.LocalTime.Hour);
            Field<RadioButton>("DailyChoice").IsChecked = true;
            Check(editor.TryGetTask(out var daily, out error), error);
            Equal(23, daily.LocalTime.Hour);
            Equal(ScheduleFrequency.Daily, daily.Frequency);
            Field<RadioButton>("WeeklyChoice").IsChecked = true;
            Equal(Visibility.Visible, panel.Visibility);
            Equal(1, days.Count(day => day.IsChecked == true));
            foreach (var day in days) day.IsChecked = false;
            Check(!editor.TryGetTask(out _, out error));
            Equal(LocalizationService.Current.GetString("ScheduleEditorChooseDay"), error);
            days[1].IsChecked = days[2].IsChecked = days[3].IsChecked = true;
            Field<RadioButton>("DailyChoice").IsChecked = true;
            Equal(Visibility.Collapsed, panel.Visibility);
            Check(editor.TryGetTask(out var nonweekly, out _) && nonweekly.Weekdays == null);
            Field<RadioButton>("WeeklyChoice").IsChecked = true;
            Field<RadioButton>("RecordingChoice").IsChecked = true;
            Equal(Visibility.Visible, Field<Expander>("PlaybackSettings").Visibility);
            Check(!editor.TryGetTask(out _, out _));
            target.SelectedIndex = 1;
            Check(editor.TryGetTask(out var weekly, out error), error);
            Equal(ScheduleFrequency.Weekly, weekly.Frequency);
            Equal(DayOfWeek.Tuesday, weekly.LocalTime.DayOfWeek);
            Sequence(new[] { DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday }, weekly.GetWeekdays());
            Equal(time.Value.TimeOfDay, weekly.LocalTime.TimeOfDay);
            Equal(recordings[1].Id, weekly.TargetId);
            Equal(1d, weekly.Playback.SpeedFactor);
            Equal(1, weekly.Playback.LoopCount);
            Field<Slider>("SpeedInput").Value = 2.5;
            Field<TextBox>("LoopInput").Text = "0";
            Check(!editor.TryGetTask(out _, out _));
            Field<CheckBox>("InfiniteChoice").IsChecked = true;
            Field<TextBox>("IntervalInput").Text = "350";
            Check(editor.TryGetTask(out var custom, out error), error);
            Equal(2.5, custom.Playback.SpeedFactor);
            Equal(-1, custom.Playback.LoopCount);
            Equal(350, custom.Playback.LoopInterval);
            Equal(1d, fixture.ViewModel.SpeedFactor);
            Equal(1, weekly.Playback.LoopCount);
            PixelCheckNeverShown(editor);
        }
        finally { editor.Close(); }
        return Task.CompletedTask;
    }

    private static Task ScheduleResultDisplay()
    {
        var original = LocalizationService.Current.SelectedLanguage;
        var path = Path.Combine(Path.GetTempPath(), $"schedule-results-{Guid.NewGuid():N}.json");
        using var service = new ScheduleService(path);
        var macro = new MacroProfile { Name = "Sample" };
        var cases = new[]
        {
            (ScheduleResultKind.Completed, "StatusCompleted", "SuccessBrush"),
            (ScheduleResultKind.Stopped, "StatusStopped", "TextSecondaryBrush"),
            (ScheduleResultKind.Skipped, "ScheduleResultSkipped", "WarningBrush"),
            (ScheduleResultKind.Failed, "ScheduleResultFailed", "DangerBrush")
        };
        try
        {
            foreach (var language in new[] { AppLanguage.SimplifiedChinese, AppLanguage.English })
            {
                LocalizationService.Current.ApplyLanguage(language);
                var strings = LocalizationService.Current;
                bool chinese = language == AppLanguage.SimplifiedChinese;
                var skipped = chinese ? "电脑已锁屏或桌面不可用。" : "the desktop was locked or unavailable.";
                var failure = chinese
                    ? "未找到指定的图像。请确认目标窗口位于前台，并检查窗口位置和显示缩放比例。"
                    : "The image could not be found. Check the target window's position and the display scale.";
                foreach (var (kind, key, _) in cases)
                    service.Save(new ScheduledTask
                    {
                        Id = kind.ToString(), Name = kind.ToString(), TargetId = macro.Id, LastResultKind = kind,
                        LastResult = kind switch
                        {
                            ScheduleResultKind.Skipped => strings.GetString("ScheduleSkipDesktop"),
                            ScheduleResultKind.Failed => strings.Format("ScheduleRunError", failure),
                            _ => strings.GetString(key)
                        },
                        Frequency = ScheduleFrequency.Weekly, Weekdays = [DayOfWeek.Tuesday, DayOfWeek.Thursday],
                        LocalTime = new DateTime(2030, 12, 1, 11, 12, 13, 375)
                    });
                var window = new ScheduleWindow([macro], [], service);
                try
                {
                    var root = PixelWindowRoot(window);
                    var grid = (DataGrid)window.FindName("TaskGrid");
                    foreach (int dpi in new[] { 96, 144, 192 })
                    {
                        PixelLayout(root, (int)window.Width, (int)window.Height, dpi);
                        for (int i = 0; i < cases.Length; i++)
                        {
                            var (kind, key, brush) = cases[i];
                            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(i);
                            var status = grid.Columns[5].GetCellContent(row);
                            var toggle = Descendants<CheckBox>(status).Single();
                            var result = Descendants<TextBlock>(status).Single(t => t.Name == "ResultText");
                            Equal(LocalizationService.Current.GetString(key), result.Text);
                            Equal((Brush)window.FindResource(brush), result.Foreground);
                            PixelCheckRow([toggle, result], root, "inline status");
                            PixelCheckInside(result, status, "inline result");
                            PixelCheckText(result, "inline result");
                            var a = PixelBounds(toggle, root);
                            var b = PixelBounds(result, root);
                            Check(Math.Abs(a.Top + a.Height / 2 - b.Top - b.Height / 2) <= 1);
                            bool showsDetail = kind is ScheduleResultKind.Skipped or ScheduleResultKind.Failed;
                            Equal(showsDetail, ToolTipService.GetIsEnabled(result));
                            if (!showsDetail) continue;
                            Equal(400, ToolTipService.GetInitialShowDelay(result));
                            var tip = (ToolTip)result.ToolTip;
                            tip.PlacementTarget = result;
                            // Off-screen tooltips lack a popup host to resize them when the bindings resolve.
                            PixelSetDpi(tip, dpi);
                            tip.Measure(new Size(420, double.PositiveInfinity));
                            tip.Arrange(new Rect(tip.DesiredSize));
                            tip.UpdateLayout();
                            tip.Arrange(new Rect(tip.DesiredSize));
                            tip.UpdateLayout();
                            Equal(result.Foreground, tip.BorderBrush);
                            var clip = VisualTreeHelper.GetClip(tip);
                            Check(clip == null || clip.Bounds.Contains(new Rect(tip.RenderSize)),
                                $"Tooltip of size {tip.RenderSize} clipped to {clip?.Bounds}.");
                            var blocks = ((StackPanel)tip.Content).Children.OfType<TextBlock>().ToArray();
                            Equal(result.Text, blocks[0].Text);
                            var text = blocks[1];
                            PixelCheckInside(text, tip, "result reason");
                            Equal(kind == ScheduleResultKind.Skipped ? skipped : failure, text.Text);
                            Equal(TextWrapping.Wrap, text.TextWrapping);
                            Check(text.ActualWidth <= 360);
                            if (kind == ScheduleResultKind.Failed) Check(text.ActualHeight > 24);
                            if (dpi == 96) PixelSave(tip, $"schedule-{kind}-{(chinese ? "zh" : "en")}.png", dpi);
                        }
                    }
                    PixelCheckNeverShown(window);
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            LocalizationService.Current.ApplyLanguage(original);
            File.Delete(path);
        }
        return Task.CompletedTask;
    }

    private static Task ScheduleWindowsLayout()
    {
        var language = LocalizationService.Current.SelectedLanguage;
        using var fixture = new RecordingPageFixture();
        var recordings = fixture.ViewModel.Recordings;
        var path = Path.Combine(Path.GetTempPath(), $"schedule-ui-{Guid.NewGuid():N}.json");
        using var service = new ScheduleService(path);
        var task = new ScheduledTask
        {
            Name = new string('A', 180), Target = ScheduleTarget.Recording, TargetId = recordings[0].Id,
            Frequency = ScheduleFrequency.Weekly, LocalTime = new DateTime(2030, 11, 27, 12, 32, 45, 123),
            Playback = new PlaybackOptions { SpeedFactor = 1.5, LoopCount = 3, LoopInterval = 1000 }
        };
        try
        {
            foreach (var locale in new[] { AppLanguage.SimplifiedChinese, AppLanguage.English })
            {
                LocalizationService.Current.ApplyLanguage(locale);
                var macros = new ObservableCollection<MacroProfile>();
                var window = new ScheduleWindow(macros, recordings, service);
                var editor = new ScheduleEditorWindow(macros, recordings, task);
                try
                {
                    Check(window.FindName("PauseNotice") == null);
                    var grid = (DataGrid)window.FindName("TaskGrid");
                    Equal(0, grid.Items.Count);
                    service.Save(task);
                    Equal(1, grid.Items.Count);
                    var toggle = (CheckBox)window.FindName("DisableAll");
                    toggle.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    Check(service.AllDisabled && service.Tasks.Single().Enabled);
                    service.SetAllDisabled(false);
                    Equal(false, toggle.IsChecked == true);
                    Check(editor.TryGetTask(out var restored, out var error), error);
                    Equal(task.Id, restored.Id);
                    Equal(task.TargetId, restored.TargetId);
                    Equal(task.LocalTime.DayOfWeek, restored.LocalTime.DayOfWeek);
                    Equal(task.LocalTime.TimeOfDay, restored.LocalTime.TimeOfDay);
                    Equal(task.Playback.LoopInterval, restored.Playback.LoopInterval);
                    var listRoot = PixelWindowRoot(window);
                    var editorRoot = PixelWindowRoot(editor);
                    foreach (int dpi in new[] { 96, 144 })
                    {
                        PixelLayout(listRoot, (int)window.Width, (int)window.Height, dpi);
                        PixelCheckInside(grid, listRoot, "schedule list");
                        Equal(7, grid.Columns.Count);
                        Equal(LocalizationService.Current.GetString("ScheduleListName"), grid.Columns[0].Header);
                        PixelSetDpi(editorRoot, dpi);
                        editorRoot.Measure(new Size(editor.Width, double.PositiveInfinity));
                        PixelLayout(editorRoot, (int)editor.Width, (int)Math.Ceiling(editorRoot.DesiredSize.Height), dpi);
                        foreach (string name in new[] { "TimePicker", "WeekdaysPanel", "IntervalInput", "ConfirmButton" })
                            PixelCheckInside((FrameworkElement)editor.FindName(name), editorRoot, "schedule editor " + name);
                        var days = ((UniformGrid)editor.FindName("WeekdaysPanel")).Children.Cast<ToggleButton>().ToArray();
                        PixelCheckRow(days, editorRoot, "weekly days");
                        var selected = days.Single(day => day.IsChecked == true);
                        Equal(task.LocalTime.DayOfWeek, selected.Tag);
                        Equal((Brush)editor.FindResource("PrimaryBrush"), selected.Background);
                        Equal((Brush)editor.FindResource("PrimaryLightBrush"), selected.BorderBrush);
                        selected.IsChecked = false;
                        Equal((Brush)editor.FindResource("SurfaceBrush"), selected.Background);
                        Equal((Brush)editor.FindResource("BorderLightBrush"), selected.BorderBrush);
                        selected.IsChecked = true;
                        var focus = new Control { Style = selected.FocusVisualStyle };
                        focus.ApplyTemplate();
                        var outline = Descendants<Border>(focus).Single();
                        Equal((Brush)editor.FindResource("PrimaryLightBrush"), outline.BorderBrush);
                    }
                    var item = recordings[0];
                    item.Model.Name = $"Rename {locale}";
                    item.Refresh();
                    PixelLayout(listRoot, (int)window.Width, (int)window.Height, 96);
                    Check(Descendants<TextBlock>(grid).Any(block => block.Text == item.Name));
                    var enable = Descendants<CheckBox>(grid).Single();
                    enable.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    Check(!service.Tasks.Single().Enabled);
                    recordings.RemoveAt(0);
                    PixelLayout(listRoot, (int)window.Width, (int)window.Height, 96);
                    Check(Descendants<TextBlock>(grid).Any(block =>
                        block.Text == LocalizationService.Current.GetString("ScheduleListMissing")));
                    recordings.Insert(0, item);
                    service.Delete(task.Id);
                    Equal(0, grid.Items.Count);
                    PixelCheckNeverShown(window);
                    PixelCheckNeverShown(editor);
                }
                finally { editor.Close(); window.Close(); }
            }
        }
        finally
        {
            LocalizationService.Current.ApplyLanguage(language);
            File.Delete(path);
        }
        return Task.CompletedTask;
    }
}
