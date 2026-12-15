using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MahApps.Metro.IconPacks;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.AutoClick;
using Ming_AutoClicker.Views.Macros;
using Ming_AutoClicker.Views.Settings;
using Ming_AutoClicker.Views.Shared;
using Ming_AutoClicker.Views.Updates;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static void AddPixelThemeTests(List<(string Name, Func<Task> Run)> tests)
    {
        tests.Add(("Pixel font resources resolve to the bundled Fusion font rather than a system fallback", PixelFontResolution));
        tests.Add(("Pixel main window fits both languages, window sizes and display scales off screen", PixelMainRendering));
        tests.Add(("Click options keep timing fields and background test controls readable at all display scales", PixelClickOptionsRendering));
        tests.Add(("Macro list shows the configured number of runs in each language", PixelMacroRunCounts));
        tests.Add(("Selecting the third macro keeps the scroll position until the user scrolls", PixelMacroListSelectionScroll));
        tests.Add(("Macro list keeps the page background while execution locks its cards", PixelMacroListExecutionBackground));
        tests.Add(("Pixel icons retain their original 24-unit coordinates when rasterized", PixelIconRendering));
        tests.Add(("Pixel settings window renders readable controls without overlapping actions", PixelSettingsRendering));
        tests.Add(("Pixel update and confirmation windows keep localized titles and actions visible", PixelDialogRendering));
    }

    private static Task PixelFontResolution()
    {
        foreach (var resource in new[] { "PixelFontFamily", "PixelMonoFontFamily" })
        {
            var family = (FontFamily)Application.Current.FindResource(resource);
            var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Check(typeface.TryGetGlyphTypeface(out var glyphs), resource + " must resolve to an actual font file.");
            Check(glyphs.FamilyNames.Values.Any(name => name.Contains("Fusion Pixel", StringComparison.OrdinalIgnoreCase)),
                $"{resource} fell back to {string.Join(", ", glyphs.FamilyNames.Values)}.");
            Check(glyphs.FontUri.OriginalString.Contains("fusion-pixel-12px-proportional-zh_hans.ttf", StringComparison.OrdinalIgnoreCase),
                $"{resource} must use the bundled font, got {glyphs.FontUri}.");
            foreach (var character in "像素A0")
                Check(glyphs.CharacterToGlyphMap.ContainsKey(character), $"The pixel font lacks the '{character}' glyph.");
        }
        return Task.CompletedTask;
    }

    private static Task PixelMainRendering()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            foreach (var size in new[] { new Size(680, 520), new Size(820, 620) })
            foreach (var dpi in new[] { 96, 120, 144, 192 })
            {
                LocalizationService.Current.ApplyLanguage(language);
                var locale = language == AppLanguage.English ? "en" : "zh";
                var scenario = $"main {locale} {size.Width} DIP {dpi} DPI";
                // No MainViewModel: its native hooks, storage and playback services are not part
                // of a visual test. Mutable properties support the view's TwoWay bindings.
                var window = new MainWindow
                {
                    Width = size.Width,
                    Height = size.Height,
                    DataContext = new PixelMainData
                    {
                        ExecutionStatus = LocalizationService.Current.GetString("StatusReady"),
                        StatusMessage = language == AppLanguage.English ? "0 macros loaded" : "已加载 0 个宏"
                    }
                };
                try
                {
                    var autoClick = (AutoClickView)window.FindName("AutoClickView");
                    var sender = new FakeInputSender();
                    using var autoClickData = new AutoClickViewModel(new AutoClickService(sender, new InputClock()))
                    {
                        ActiveHotkey = "Ctrl + Alt + Shift + Num 9"
                    };
                    autoClick.DataContext = autoClickData;
                    var root = PixelWindowRoot(window);
                    PixelLayout(root, (int)size.Width, (int)size.Height, dpi);
                    var tabs = (TabControl)window.FindName("MainTabControl");
                    var schedules = (Button)window.FindName("SchedulesButton");
                    var next = (TextBlock)window.FindName("NextScheduleLabel");
                    var heading = Descendants<TextBlock>(root).Single(text => text.Text == "SYSTEM // AUTOMATION DECK");
                    Equal(LocalizationService.Current.GetString("ScheduleManagerTitle"), schedules.Content);
                    PixelCheckRow(new FrameworkElement[] { heading, next, schedules }, root, scenario + " schedule entry");
                    PixelCheckText(next, scenario);
                    PixelCheckInside(schedules, root, scenario + " schedule entry");
                    var tabItems = tabs.Items.Cast<TabItem>().ToArray();
                    Equal(3, tabItems.Length);
                    PixelCheckRow(tabItems, root, scenario + " navigation");
                    foreach (var tab in tabItems)
                    {
                        PixelCheckInside(tab, tabs, scenario + " tab");
                        var label = Descendants<TextBlock>(tab).FirstOrDefault(text => text.Text == tab.Header?.ToString());
                        if (label != null) PixelCheckText(label, scenario + " tab label");
                    }
                    var content = (Grid)window.Content;
                    var footer = content.Children.OfType<Border>().Single(border => Grid.GetRow(border) == 2);
                    PixelCheckInside(autoClick, content, scenario + " page");
                    PixelCheckInside(footer, content, scenario + " status bar");
                    Check(PixelBounds(autoClick, root).Bottom <= PixelBounds(footer, root).Top + .5,
                        scenario + ": the page overlaps the main status bar.");
                    Check(tabItems.Max(tab => PixelBounds(tab, root).Bottom) <= PixelBounds(autoClick, root).Top + .5,
                        scenario + ": the navigation overlaps the selected page.");

                    var autoFooter = (Border)autoClick.FindName("AutoClickFooter");
                    PixelCheckClickPage(autoClick, autoClickData, scenario);
                    Check(Descendants<TextBlock>(footer).Any(text => text.Text == LocalizationService.Current.GetString("StatusReady")),
                        scenario + ": the main status bar must show the execution status.");
                    var footerGrid = (Grid)footer.Child;
                    PixelCheckRow(footerGrid.Children.OfType<FrameworkElement>(), root, scenario + " status items");
                    foreach (var child in footerGrid.Children.OfType<FrameworkElement>())
                        PixelCheckInside(child, footerGrid, scenario + " status item");
                    PixelSave(root, $"pixel-main-{locale}-{size.Width}-{dpi}dpi.png", dpi);
                    var footerBounds = PixelBounds(autoFooter, root);
                    autoClickData.ActiveHotkey = null;
                    root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    root.UpdateLayout();
                    PixelCheckClickFooter(autoClick, autoClickData, scenario + " without hotkey");
                    Equal(footerBounds, PixelBounds(autoFooter, root));
                    autoClickData.ActiveHotkey = "F8";
                    autoClickData.ApplyOptions(DocumentationClickOptions(language == AppLanguage.English) with { X = 1520, Y = 420 });
                    root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    root.UpdateLayout();
                    PixelCheckClickPage(autoClick, autoClickData, scenario + " bound window");
                    var position = (TextBlock)autoClick.FindName("PositionSummary");
                    Equal(LocalizationService.Current.GetString("InputFixed") + " (1520, 420)", position.Text);
                    PixelCheckText(position, scenario, requireFullWidth: true);
                    Equal(footerBounds, PixelBounds(autoFooter, root));
                    Check(!autoClickData.IsRunning && sender.Batches.Count == 0 && sender.Positions.Count == 0);
                    PixelCheckPageFooters(window, tabs, root, footerBounds, dpi, scenario);
                    PixelCheckNeverShown(window);
                }
                finally
                {
                    window.DataContext = null;
                    typeof(MainWindow).GetField("_allowExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(window, true);
                    window.Close();
                }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static void PixelCheckClickPage(AutoClickView view, AutoClickViewModel model, string scenario)
    {
        var settings = (Border)view.FindName("AutoClickSettings");
        var card = (Button)view.FindName("InputOptionsButton");
        var footer = (Border)view.FindName("AutoClickFooter");
        var choices = Descendants<RadioButton>(settings).ToArray();
        Equal(3, choices.Length);
        Equal(1, choices.Count(choice => choice.IsChecked == true));
        PixelCheckRow(choices, view, scenario + " mouse choices");
        PixelCheckInside(settings, view, scenario + " mouse settings");
        PixelCheckPanelContent(settings, scenario + " mouse settings");
        foreach (var choice in choices) PixelCheckInside(choice, settings, scenario + " mouse choice");
        Check(!Descendants<TextBox>(view).Any() && view.FindName("TestClickButton") == null,
            scenario + ": editable timing fields and test clicks belong in the options dialog.");
        Check(PixelParticipates(card) && card.IsEnabled && card.IsHitTestVisible,
            scenario + ": the options card must be an interactive button.");
        Check(PixelBounds(settings, view).Bottom <= PixelBounds(card, view).Top + .5,
            scenario + ": button selection overlaps the summary card.");
        var scroll = Descendants<ScrollViewer>(view).Single();
        PixelCheckInside(scroll, view, scenario + " click settings viewport");
        Check(PixelBounds(scroll, view).Bottom <= PixelBounds(footer, view).Top + .5,
            scenario + ": the settings viewport overlaps the pinned footer.");
        if (model.Options.Window == null)
        {
            Check(scroll.ScrollableHeight < 1, scenario + ": default click settings must fit without scrolling.");
            PixelCheckInside(card, scroll, scenario + " summary card");
        }

        var fields = new[]
        {
            (nameof(model.PositionSummary), model.PositionSummary),
            (nameof(model.IntervalSummary), model.IntervalSummary),
            (nameof(model.CountSummary), model.CountSummary),
            (nameof(model.HoldSummary), model.HoldSummary),
            (nameof(model.ModeSummary), model.ModeSummary),
            (nameof(model.RateSummary), model.RateSummary),
            (nameof(model.TargetSummary), model.TargetSummary),
            (nameof(model.OffsetSummary), model.OffsetSummary)
        };
        var labels = Descendants<TextBlock>(card).ToArray();
        foreach (var (name, expected) in fields)
        {
            var value = labels.Single(text => text.Name == name);
            var visible = name switch
            {
                nameof(model.TargetSummary) => model.Options.Window != null,
                nameof(model.OffsetSummary) => model.Options.OffsetX != 0 || model.Options.OffsetY != 0,
                _ => true
            };
            Equal(visible, PixelParticipates(value));
            if (!visible) continue;
            Check(!string.IsNullOrWhiteSpace(expected), scenario + ": missing " + name);
            Equal(expected, value.Text);
            PixelCheckInside(value, card, scenario + " " + name);
        }
        foreach (var text in Descendants<TextBlock>(view)) PixelCheckText(text, scenario);
        PixelCheckDisjoint(labels.Where(t => t.Text.Length > 0), card, scenario + " summary");
        PixelCheckClickFooter(view, model, scenario);
    }

    private static void PixelCheckClickFooter(AutoClickView view, AutoClickViewModel model, string scenario)
    {
        var footer = (Border)view.FindName("AutoClickFooter");
        var instruction = (TextBlock)view.FindName("AutoClickHotkeyHint");
        var keyboard = Descendants<PackIconPixelartIcons>(footer).Single(icon => icon.Kind == PackIconPixelartIconsKind.Keyboard);
        var toggle = (Button)view.FindName("ToggleClickButton");
        var hasKey = !string.IsNullOrWhiteSpace(model.ActiveHotkey);
        Equal(hasKey, model.HasActiveHotkey);
        PixelCheckInside(footer, view, scenario + " auto-click footer");
        PixelCheckPanelContent(footer, scenario + " auto-click footer");
        Equal(hasKey, PixelParticipates(instruction));
        Equal(hasKey, PixelParticipates(keyboard));
        Equal(!hasKey, PixelParticipates(toggle));
        if (!hasKey)
        {
            Equal(model.ToggleCommand, toggle.Command);
            Equal(LocalizationService.Current.GetString("InputStart"), toggle.Content);
            Check(toggle.IsEnabled, scenario + ": the fallback start button must be enabled.");
            PixelCheckInside(toggle, footer, scenario + " fallback start button");
            foreach (var text in Descendants<TextBlock>(toggle)) PixelCheckText(text, scenario);
            return;
        }
        Equal(model.HotkeyHintText, instruction.Text);
        Check(instruction.Text.Contains(model.ActiveHotkey!, StringComparison.Ordinal), scenario + ": active hotkey missing.");
        PixelCheckInside(instruction, footer, scenario + " auto-click instruction");
        PixelCheckInside(keyboard, footer, scenario + " keyboard");
        PixelCheckRow([keyboard, instruction], footer, scenario + " hotkey hint");
        var hintBounds = Rect.Union(PixelBounds(keyboard, footer), PixelBounds(instruction, footer));
        Check(Math.Abs((hintBounds.Left + hintBounds.Right - footer.ActualWidth) / 2) <= 1 / VisualTreeHelper.GetDpi(footer).DpiScaleX,
            scenario + ": the keyboard icon and hotkey instruction must be centered together.");
    }

    private static void PixelCheckDisjoint(IEnumerable<FrameworkElement> elements, Visual root, string scenario)
    {
        var bounds = elements.Where(PixelParticipates).Select(item => PixelBounds(item, root)).ToArray();
        for (var i = 0; i < bounds.Length; i++)
        for (var j = i + 1; j < bounds.Length; j++)
        {
            var overlap = Rect.Intersect(bounds[i], bounds[j]);
            Check(overlap.Width <= .5 || overlap.Height <= .5,
                $"{scenario}: controls overlap: {bounds[i]} / {bounds[j]}.");
        }
    }

    private static Task PixelClickOptionsRendering()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            foreach (var dpi in new[] { 96, 120, 144, 192 })
            {
                LocalizationService.Current.ApplyLanguage(language);
                var scenario = $"click options {language} {dpi} DPI";
                var sender = new FakeInputSender();
                using var clicks = new AutoClickViewModel(new AutoClickService(sender, new InputClock()));
                clicks.ApplyOptions(DocumentationClickOptions(language == AppLanguage.English));
                var window = new AutoClickOptionsWindow(clicks.Options, clicks);
                try
                {
                    var root = PixelWindowRoot(window);
                    PixelLayout(root, (int)window.Width, (int)window.Height, dpi);
                    PixelCheckClickOptions(window, root, scenario);
                    PixelLayout(root, (int)window.MinWidth, (int)window.MinHeight, dpi);
                    PixelCheckClickOptions(window, root, scenario + " minimum size");

                    var test = (Button)window.FindName("TestClickButton");
                    ((CheckBox)window.FindName("BackgroundMode")).IsChecked = false;
                    ((CheckBox)window.FindName("RandomInterval")).IsChecked = false;
                    root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    root.UpdateLayout();
                    Check(!PixelParticipates(test), scenario + ": foreground input must hide the test button.");
                    var interval = (TextBox)window.FindName("IntervalInput");
                    var rate = (TextBlock)window.FindName("RateLabel");
                    Check(interval.IsEnabled, scenario + ": fixed timing must enable the interval field.");
                    Equal(LocalizationService.Current.Format("InputRate", 10d), rate.Text);
                    ((CheckBox)window.FindName("BackgroundMode")).IsChecked = true;
                    root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    Check(PixelParticipates(test), scenario + ": binding and background mode must restore the test button.");
                    ((Button)window.FindName("UnbindButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    Check(!PixelParticipates(test), scenario + ": unbinding must hide the test button.");
                    Check(!clicks.IsRunning && sender.Batches.Count == 0 && sender.Positions.Count == 0);
                    PixelCheckNeverShown(window);
                }
                finally { window.Close(); }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static void PixelCheckClickOptions(AutoClickOptionsWindow window, FrameworkElement root, string scenario)
    {
        var content = (FrameworkElement)window.Content;
        var viewport = Descendants<ScrollViewer>(content).First();
        var form = (FrameworkElement)viewport.Content;
        var interval = (TextBox)window.FindName("IntervalInput");
        var rate = (TextBlock)window.FindName("RateLabel");
        var test = (Button)window.FindName("TestClickButton");
        Check(PixelParticipates(test) && test.IsEnabled, scenario + ": a background click must offer a test.");
        Equal("100", interval.Text);
        Check(PixelParticipates(interval) && !interval.IsEnabled, scenario + ": random timing must disable the fixed interval.");
        Check(PixelParticipates(rate), scenario + ": missing theoretical rate.");
        Equal(LocalizationService.Current.Format("InputRateRange", 1000d / window.Options.MaximumMs,
            1000d / window.Options.MinimumMs), rate.Text);
        PixelCheckInside(viewport, root, scenario + " viewport");
        Check(viewport.ScrollableWidth < 1, scenario + ": the form must fit the available width.");
        var failures = new List<string>();
        foreach (var box in Descendants<TextBox>(form).Where(PixelParticipates))
            CheckInputValueFits(box, scenario + " " + box.Name, failures);
        Check(failures.Count == 0, string.Join(Environment.NewLine, failures));
        foreach (var text in Descendants<TextBlock>(content)) PixelCheckText(text, scenario);
        var controls = Descendants<FrameworkElement>(form)
            .Where(c => c is Button or TextBox or CheckBox or RadioButton or TextBlock { Parent: Panel, TemplatedParent: null })
            .Where(PixelParticipates).ToArray();
        foreach (var control in controls) PixelCheckInside(control, form, scenario + " " + control.Name);
        PixelCheckDisjoint(controls, form, scenario + " click controls");
        var actions = Descendants<Button>(content)
            .Where(b => !viewport.IsAncestorOf(b) && PixelParticipates(b)).ToArray();
        foreach (var action in actions) PixelCheckInside(action, root, scenario + " dialog button");
        PixelCheckDisjoint(actions.Cast<FrameworkElement>().Append(viewport), root, scenario + " dialog footer");
    }

    private static void PixelCheckPageFooters(MainWindow window, TabControl tabs, FrameworkElement root, Rect autoFooterBounds, int dpi, string scenario)
    {
        tabs.SelectedIndex = 1;
        var macros = (UserControl)window.FindName("MacroListView");
        var profiles = new ObservableCollection<MacroProfile> { new() { Actions = [new WaitAction()] } };
        var idle = new DocumentationMainData(profiles, 1);
        macros.DataContext = idle;
        PixelLayout(root, (int)window.Width, (int)window.Height, dpi);
        var panel = ((Grid)macros.Content).Children.OfType<Border>().Single();
        PixelCheckPanelContent(panel, scenario + " macro controls");
        var list = (ListBox)macros.FindName("MacroListBox");
        Check(PixelBounds(list, root).Bottom < PixelBounds(panel, root).Top,
            scenario + ": the macro list must leave space above the controls.");
        var toolbar = (StackPanel)macros.FindName("MacroToolbar");
        var buttons = toolbar.Children.OfType<Button>().ToArray();
        Sequence(new[] { "MacroCreate", "MacroImport", "MacroExport" }.Select(LocalizationService.Current.GetString),
            buttons.Select(button => (string)button.Content));
        PixelCheckInside(toolbar, macros, scenario + " macro toolbar");
        PixelCheckRow(buttons, root, scenario + " macro toolbar");
        Check(PixelBounds(toolbar, root).Bottom < PixelBounds(list, root).Top,
            scenario + ": macro tools must stay above the list.");
        foreach (var button in buttons)
        {
            PixelCheckInside(button, toolbar, scenario + " macro toolbar button");
            var text = (TextBlock)button.Template.FindName("ButtonContent", button);
            PixelCheckText(text, scenario);
            PixelCheckInside(text, button, scenario + " macro toolbar label");
        }
        var primary = (Button)macros.FindName("MacroPrimaryActionButton");
        Equal(primary, Descendants<Button>(panel).Single());
        var hint = Descendants<TextBlock>(panel).Single(text => text.Text == idle.MacroHotkeyHintText);
        var primaryBounds = PixelBounds(primary, root);
        var toolbarBounds = PixelBounds(toolbar, root);
        Check(Math.Abs(primaryBounds.Right - PixelBounds((FrameworkElement)panel.Child, root).Right) < .5,
            scenario + ": start/stop must stay on the right of the compact footer.");
        foreach (var (state, label) in new[] {
            (idle, "MacroStart"),
            (new DocumentationMainData(profiles, 1) { IsMacroSessionActive = true }, "MacroStop"),
            (new DocumentationMainData(profiles, 1) { IsMacroSessionActive = true, IsMacroStopping = true }, "StatusStopping"),
            (idle, "MacroStart") })
        {
            macros.DataContext = state;
            root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            root.UpdateLayout();
            Equal(primaryBounds, PixelBounds(primary, root));
            Equal(toolbarBounds, PixelBounds(toolbar, root));
            Equal(state.MacroHotkeyHintText, hint.Text);
            Equal(LocalizationService.Current.GetString(label), primary.Content);
            Equal(!state.IsMacroStopping, primary.IsEnabled);
            Check(buttons.All(button => button.IsEnabled == state.IsNotExecuting));
            Equal(state.IsMacroSessionActive ? PackIconPixelartIconsKind.None : PackIconPixelartIconsKind.Play,
                Ming_AutoClicker.Helpers.PixelIcon.GetKind(primary));
            Equal(state.IsMacroSessionActive ? primary.FindResource("StopGlyph") : null,
                Ming_AutoClicker.Helpers.PixelIcon.GetGeometry(primary));
            var caption = (TextBlock)primary.Template.FindName("ButtonContent", primary);
            PixelCheckText(caption, scenario);
            PixelCheckInside(caption, primary, scenario + " macro button text");
            PixelCheckRow(new FrameworkElement[] { hint, primary }, root, scenario + " macro execution controls");
            PixelCheckInside(hint, (FrameworkElement)panel.Child, scenario + " macro hotkey hint");
        }
        var macroBounds = PixelBounds(panel, root);
        Check(macroBounds.Height <= autoFooterBounds.Height
            && Math.Abs(autoFooterBounds.Left - macroBounds.Left) < .5
            && Math.Abs(autoFooterBounds.Right - macroBounds.Right) < .5
            && Math.Abs(autoFooterBounds.Bottom - macroBounds.Bottom) < .5,
            scenario + ": the compact auto-click footer must align with the sides and bottom of the macro footer.");

        tabs.SelectedIndex = 2;
        PixelLayout(root, (int)window.Width, (int)window.Height, dpi);
        var recording = (UserControl)window.FindName("RecordingPage");
        var recordingBounds = PixelBounds((Border)recording.FindName("RecordingFooter"), root);
        Check(recordingBounds.Height > macroBounds.Height
            && Math.Abs(recordingBounds.Left - macroBounds.Left) < .5
            && Math.Abs(recordingBounds.Right - macroBounds.Right) < .5
            && Math.Abs(recordingBounds.Bottom - macroBounds.Bottom) < .5,
            scenario + ": recording and macro footers should share the same side and bottom edges.");
    }

    private static Task PixelMacroRunCounts()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            var macros = new ObservableCollection<MacroProfile>
            {
                new(), new() { LoopCount = 7 }, new() { LoopEnabled = true, LoopCount = 3 }, new() { LoopEnabled = true }
            };
            var view = new MacroListView { DataContext = new DocumentationMainData(macros, 1) };
            var list = (ListBox)view.FindName("MacroListBox");
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            {
                LocalizationService.Current.ApplyLanguage(language);
                CollectionViewSource.GetDefaultView(macros).Refresh();
                list.SelectedItem = macros[^1];
                PixelLayout(view, 644, 500, 96);
                var expected = language == AppLanguage.English
                    ? new[] { "1 run", "1 run", "3 runs", "Unlimited runs" }
                    : new[] { "运行 1 次", "运行 1 次", "运行 3 次", "无限次" };
                for (var i = 0; i < macros.Count; i++)
                {
                    var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
                    var metadata = Descendants<TextBlock>(item).Single(text => text.Name == "MacroMetadata");
                    var count = metadata.Inlines.OfType<Run>().Single(run => run.Name == "MacroRunCount");
                    Equal(expected[i], count.Text);
                    var end = count.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                    Check(!end.IsEmpty && end.Right <= metadata.ActualWidth + .5,
                        $"{language}: '{count.Text}' must fit before the timestamp at minimum window width.");
                }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static Task PixelMacroListSelectionScroll()
    {
        var macros = new ObservableCollection<MacroProfile> { new(), new(), new() };
        var data = new DocumentationMainData(macros, 1);
        var view = new MacroListView { DataContext = data };
        var list = (ListBox)view.FindName("MacroListBox");
        list.Height = 250;
        PixelLayout(view, 784, 400, 96);
        var scroll = (ScrollViewer)list.Template.FindName("PART_ScrollViewer", list);
        var third = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);
        var bounds = PixelBounds(third, list);
        Check(bounds.Top < list.ActualHeight && bounds.Bottom > list.ActualHeight,
            "The third macro must straddle the bottom of the viewport.");
        Equal(0d, scroll.VerticalOffset);

        // Off-screen layout can leave the offset unchanged even if the request escapes the card.
        var itemsPanel = (Panel)VisualTreeHelper.GetParent(third);
        var requestedScroll = false;
        itemsPanel.RequestBringIntoView += (_, _) => requestedScroll = true;
        list.SelectedIndex = 2;
        third.BringIntoView();
        view.UpdateLayout();
        Equal(macros[2], data.SelectedMacro);
        Check(third.IsSelected);
        Check(!requestedScroll, "Selecting a macro must not ask the list to scroll.");
        Equal(0d, scroll.VerticalOffset);

        scroll.LineDown();
        view.UpdateLayout();
        Check(scroll.VerticalOffset > 0, "The macro list must still allow manual scrolling.");
        return Task.CompletedTask;
    }

    private static Task PixelMacroListExecutionBackground()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            LocalizationService.Current.ApplyLanguage(AppLanguage.SimplifiedChinese);
            var macros = new ObservableCollection<MacroProfile>
            {
                new() { Name = "领取奖励", LoopEnabled = true, Actions = [new MouseClickAction(), new WaitAction()] },
                new() { Name = "页面浏览", Actions = [new MouseScrollAction()] }
            };
            var view = new MacroListView();
            var list = (ListBox)view.FindName("MacroListBox");
            var background = (SolidColorBrush)Application.Current.FindResource("BackgroundBrush");
            var host = new Border { Background = background, Child = view };
            foreach (var active in new[] { false, true, false })
            {
                view.DataContext = new DocumentationMainData(macros, 1) { IsMacroSessionActive = active };
                PixelLayout(host, 784, 400, 96);
                Equal(!active, list.IsEnabled);
                Equal(macros[0], list.SelectedItem);
                var selected = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                var actions = Descendants<Button>(selected).ToList();
                Check(actions.Count > 0 && actions.All(button => button.IsEnabled == !active));

                var area = PixelBounds(list, host);
                var lastCard = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(macros.Count - 1);
                var sampleY = (int)area.Bottom - 8;
                Check(sampleY > PixelBounds(lastCard, host).Bottom, "Sample the empty list area below the cards.");
                var pixel = new byte[4];
                PixelBitmap(host, 96).CopyPixels(new Int32Rect((int)area.Left + 24, sampleY, 1, 1), pixel, 4, 0);
                Equal(background.Color, Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]));
                if (active) PixelSave(host, "pixel-macro-running-zh.png", 96);
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static Task PixelIconRendering()
    {
        foreach (var (kind, expected) in new[]
        {
            (PackIconPixelartIconsKind.AddBox, new Rect(3, 3, 18, 18)),
            (PackIconPixelartIconsKind.Close, new Rect(5, 5, 14, 14))
        })
        {
            var icon = new PackIconPixelartIcons();
            icon.BeginInit();
            icon.Kind = kind;
            icon.Foreground = Brushes.White;
            icon.Style = (Style)Application.Current.FindResource(typeof(PackIconPixelartIcons));
            icon.EndInit();
            var host = new Grid();
            host.Children.Add(icon);
            Layout(host, 24, 24);
            icon.ApplyTemplate();
            icon.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            host.UpdateLayout();
            var bitmap = PixelBitmap(host, 96);
            var pixels = new byte[24 * 24 * 4];
            bitmap.CopyPixels(pixels, 24 * 4, 0);
            var points = Enumerable.Range(0, 24 * 24).Where(index => pixels[index * 4 + 3] > 0).ToArray();
            Check(points.Length > 0, $"{kind} must paint visible pixels.");
            var bounds = new Rect(points.Min(index => index % 24), points.Min(index => index / 24),
                points.Max(index => index % 24) - points.Min(index => index % 24) + 1,
                points.Max(index => index / 24) - points.Min(index => index / 24) + 1);
            Equal(expected, bounds);
            PixelSave(host, $"pixel-icon-{kind}.png", 96);
        }
        return Task.CompletedTask;
    }

    private static Task PixelSettingsRendering()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            foreach (var dpi in new[] { 96, 120, 144, 192 })
            {
                LocalizationService.Current.ApplyLanguage(language);
                var locale = language == AppLanguage.English ? "en" : "zh";
                var window = new HotkeySettingsWindow(HotkeyGesture.Default, language,
                    (_, _) => throw new InvalidOperationException("A visual fixture must never save settings."));
                try
                {
                    var root = PixelWindowRoot(window);
                    PixelSetDpi(root, dpi);
                    root.Measure(new Size(window.Width, double.PositiveInfinity));
                    PixelLayout(root, (int)window.Width, (int)Math.Ceiling(root.DesiredSize.Height), dpi);
                    PixelCheckSettingsContent(window, root, $"settings {locale} {dpi} DPI");
                    PixelSave(root, $"pixel-settings-{locale}-{dpi}dpi.png", dpi);
                    PixelCheckNeverShown(window);
                }
                finally { window.Close(); }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static void PixelCheckSettingsContent(HotkeySettingsWindow window, FrameworkElement root, string scenario)
    {
        var content = (FrameworkElement)window.Content;
        var buttons = Descendants<Button>(content).ToArray();
        var logButton = buttons.Single(b => b.Name == "OpenMacroLogsButton");
        var footerButtons = buttons.Where(b => b != logButton).ToArray();
        Equal(3, footerButtons.Length);
        PixelCheckRow(footerButtons, root, scenario + " footer actions");
        Check(PixelBounds(logButton, root).Bottom <= footerButtons.Min(b => PixelBounds(b, root).Top),
            scenario + ": the log button overlaps the footer");
        foreach (var button in buttons) PixelCheckInside(button, root, scenario + " action");
        foreach (var text in Descendants<TextBlock>(content).Where(PixelParticipates))
        {
            PixelCheckInside(text, root, scenario + " label");
            PixelCheckText(text, scenario);
        }
    }

    private static FrameworkElement PixelWindowRoot(Window window)
    {
        window.ApplyTemplate();
        Check(VisualTreeHelper.GetChildrenCount(window) == 1, "The actual window template must materialize off screen.");
        PixelCheckNeverShown(window);
        return (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
    }

    private static Task PixelDialogRendering()
    {
        var originalLanguage = LocalizationService.Current.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            foreach (var dpi in new[] { 96, 120, 144, 192 })
            {
                LocalizationService.Current.ApplyLanguage(language);
                var locale = language == AppLanguage.English ? "en" : "zh";
                using var service = new UpdateService(); // Construction does not make HTTP requests.
                var update = new UpdateWindow(new UpdateCheckResult
                {
                    HasUpdate = true,
                    CurrentVersion = new Version(1, 0, 0),
                    LatestVersion = new Version(1, 1, 0),
                    LatestVersionTag = "v1.1.0",
                    PublishedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    ReleaseNotes = language == AppLanguage.English
                        ? "Clear pixel icons and consistent controls.\nImproved layouts at different display scales."
                        : "统一像素图标与控件外观。\n改善不同显示缩放下的界面布局。"
                }, service);
                try
                {
                    var root = PixelWindowRoot(update);
                    PixelLayout(root, (int)update.Width, (int)update.Height, dpi);
                    PixelCheckWindowLabels(update, root, $"update {locale} {dpi} DPI");
                    var notes = (TextBox)update.FindName("ReleaseNotesText");
                    Check(notes.ViewportHeight >= 24, "Release notes must retain space for readable text.");
                    PixelCheckInside(notes, root, "Update release notes");
                    PixelSave(root, $"pixel-update-{locale}-{dpi}dpi.png", dpi);
                    PixelCheckNeverShown(update);
                }
                finally { update.AllowClose(); }

                var dialog = new DialogWindow(
                    language == AppLanguage.English ? "Delete this recording? This action cannot be undone." : "确定删除这段录制吗？此操作无法撤销。",
                    LocalizationService.Current.GetString("CommonConfirm"), DialogType.Question, DialogButtons.YesNo);
                try
                {
                    var root = PixelWindowRoot(dialog);
                    PixelSetDpi(root, dpi);
                    root.Measure(new Size(dialog.Width, double.PositiveInfinity));
                    PixelLayout(root, (int)dialog.Width, (int)Math.Ceiling(root.DesiredSize.Height), dpi);
                    PixelCheckWindowLabels(dialog, root, $"confirmation {locale} {dpi} DPI");
                    PixelSave(root, $"pixel-dialog-{locale}-{dpi}dpi.png", dpi);
                    PixelCheckNeverShown(dialog);
                }
                finally { dialog.Close(); }
            }
        }
        finally { LocalizationService.Current.ApplyLanguage(originalLanguage); }
        return Task.CompletedTask;
    }

    private static void PixelCheckWindowLabels(Window window, FrameworkElement root, string scenario)
    {
        var content = (FrameworkElement)window.Content;
        foreach (var text in Descendants<TextBlock>(content).Where(PixelParticipates))
        {
            PixelCheckInside(text, root, scenario + " label");
            PixelCheckText(text, scenario);
        }
        var buttons = Descendants<Button>(content).Where(PixelParticipates).ToArray();
        PixelCheckRow(buttons, root, scenario + " actions");
        foreach (var button in buttons) PixelCheckInside(button, root, scenario + " action");
    }

    private static void PixelCheckNeverShown(Window window)
    {
        Check(!window.IsLoaded && !window.IsVisible && new WindowInteropHelper(window).Handle == IntPtr.Zero,
            "Visual tests must not load/show a native window or initialize tray icons and input hooks.");
    }

    private static void PixelLayout(FrameworkElement root, int width, int height, int dpi)
    {
        Layout(root, width, height);
        PixelSetDpi(root, dpi);
        Layout(root, width, height);
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        root.UpdateLayout();
    }

    private static void PixelSetDpi(Visual visual, int dpi)
    {
        while (VisualTreeHelper.GetParent(visual) is Visual parent) visual = parent;
        VisualTreeHelper.SetRootDpi(visual, new DpiScale(dpi / 96d, dpi / 96d));
        PixelInvalidateDpiLayout(visual);
    }

    private static void PixelInvalidateDpiLayout(Visual visual)
    {
        // Off-screen roots have no HwndTarget to invalidate their previously measured templates
        // after SetRootDpi. Remeasure every realized child at the new pixels-per-DIP value.
        if (visual is UIElement element)
        {
            element.InvalidateMeasure();
            element.InvalidateArrange();
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(visual); index++)
            if (VisualTreeHelper.GetChild(visual, index) is Visual child) PixelInvalidateDpiLayout(child);
    }

    private static Rect PixelBounds(FrameworkElement element, Visual root) =>
        element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    private static void PixelCheckInside(FrameworkElement element, FrameworkElement container, string scenario)
    {
        if (element.Visibility == Visibility.Collapsed) return;
        var bounds = PixelBounds(element, container);
        Check(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= -.5 && bounds.Top >= -.5
            && bounds.Right <= container.ActualWidth + .5 && bounds.Bottom <= container.ActualHeight + .5,
            $"{scenario}: {element.GetType().Name} exceeds its {container.RenderSize} container: {bounds}.");
    }

    private static void PixelCheckPanelContent(Border panel, string scenario)
    {
        // Use the same physical-pixel rounding as Border.MeasureOverride. At 125%,
        // two nominal DIPs become 1.6 DIPs; subtracting the nominal values invents clipping.
        var dpi = VisualTreeHelper.GetDpi(panel);
        double Snap(double value, double scale) => panel.UseLayoutRounding ? Math.Round(value * scale) / scale : value;
        var inset = new Thickness(Snap(panel.BorderThickness.Left, dpi.DpiScaleX) + panel.Padding.Left,
            Snap(panel.BorderThickness.Top, dpi.DpiScaleY) + panel.Padding.Top,
            Snap(panel.BorderThickness.Right, dpi.DpiScaleX) + panel.Padding.Right,
            Snap(panel.BorderThickness.Bottom, dpi.DpiScaleY) + panel.Padding.Bottom);
        var available = new Rect(inset.Left, inset.Top, Math.Max(0, panel.ActualWidth - inset.Left - inset.Right),
            Math.Max(0, panel.ActualHeight - inset.Top - inset.Bottom));
        var content = (FrameworkElement)panel.Child;
        // A StackPanel can arrange at its natural size while an ancestor silently clips it.
        // Checking only the outer Border and the page status misses a cropped hotkey frame.
        Check(content.DesiredSize.Width <= available.Width + .5 && content.DesiredSize.Height <= available.Height + .5,
            $"{scenario}: content needs {content.DesiredSize}, but the panel interior is {available.Size}.");
        var tolerantBounds = available;
        tolerantBounds.Inflate(.5, .5);
        Check(tolerantBounds.Contains(PixelBounds(content, panel)),
            $"{scenario}: arranged content extends beyond the padded panel interior.");
        if (content is Panel contentPanel)
            foreach (var child in contentPanel.Children.OfType<FrameworkElement>().Where(PixelParticipates))
                Check(tolerantBounds.Contains(PixelBounds(child, panel)),
                    $"{scenario}: {child.GetType().Name} extends beyond the padded panel interior: {PixelBounds(child, panel)}.");
    }

    private static void PixelCheckRow(IEnumerable<FrameworkElement> items, Visual root, string scenario)
    {
        var bounds = items.Where(item => item.Visibility != Visibility.Collapsed)
            .Select(item => PixelBounds(item, root)).OrderBy(rect => rect.Left).ToArray();
        for (var i = 1; i < bounds.Length; i++)
            Check(bounds[i - 1].Right <= bounds[i].Left + .5,
                $"{scenario}: adjacent controls overlap: {bounds[i - 1]} / {bounds[i]}.");
    }

    private static void PixelCheckText(TextBlock text, string scenario, bool requireFullWidth = false)
    {
        if (!PixelParticipates(text) || string.IsNullOrEmpty(text.Text)) return;
        var measured = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize,
            text.Foreground, null, TextFormattingMode.Display, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        if (text.TextWrapping == TextWrapping.NoWrap && (requireFullWidth || text.TextTrimming == TextTrimming.None))
            Check(measured.WidthIncludingTrailingWhitespace <= text.ActualWidth - text.Padding.Left - text.Padding.Right + 1,
                $"{scenario}: '{text.Text}' needs {measured.WidthIncludingTrailingWhitespace:F2} DIP but has {text.ActualWidth:F2}.");
        Check(text.ActualHeight > 0, scenario + ": a visible text label must have height.");
    }

    private static bool PixelParticipates(FrameworkElement element)
    {
        for (DependencyObject? node = element; node != null && node is not Window; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement visual && visual.Visibility != Visibility.Visible) return false;
        return true;
    }

    private static RenderTargetBitmap PixelBitmap(FrameworkElement root, int dpi)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96d),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96d), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(root);
        return bitmap;
    }

    private static void PixelSave(FrameworkElement root, string filename, int dpi)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(PixelBitmap(root, dpi)));
        var directory = Path.Combine(AppContext.BaseDirectory, "artifacts");
        Directory.CreateDirectory(directory);
        using var output = File.Create(Path.Combine(directory, filename));
        encoder.Save(output);
    }

    private sealed class PixelMainData
    {
        public string NextScheduleText => LocalizationService.Current.Format("ScheduleNextTime", "11-14 08:30:00.123");
        public int CurrentTabIndex { get; set; }
        public bool IsNavigationEnabled => true;
        public bool CanConfigureSettings => true;
        public string ActiveHotkeyDescription => "F8";
        public string MacroHotkeyHintText => LocalizationService.Current.GetString("HotkeyMacroHintDisabled");
        public string ExecutionStatus { get; init; } = "";
        public string StatusMessage { get; init; } = "";
        public int AutoClickCount { get; set; }
    }

}
