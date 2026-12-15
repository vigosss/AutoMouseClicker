using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MahApps.Metro.IconPacks;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.Views.Macros;

namespace Ming_AutoClicker.Tests;

internal static partial class Program
{
    private static Task MacroMoreMenu()
    {
        var strings = LocalizationService.Current;
        var original = strings.SelectedLanguage;
        try
        {
            foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
            {
                strings.ApplyLanguage(language);
                using var fixture = new EditorFixture();
                var vm = fixture.ViewModel;
                var view = new MacroEditorView { DataContext = vm };
                Layout(view, 1120, 740);
                var add = GetAddActionMenu(view);
                var button = Descendants<Button>(view).Single(b => Equals(b.Content, strings.GetString("TreeMore")));
                var menu = button.ContextMenu!;
                menu.PlacementTarget = button;
                menu.Visibility = Visibility.Visible;
                menu.ApplyTemplate();
                menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                menu.Arrange(new Rect(new Point(), menu.DesiredSize));
                menu.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                menu.UpdateLayout();
                Check(!menu.IsOpen, "The menu should render off screen.");
                Check(ReferenceEquals(add.Template, menu.Template), "Both editor menus should share the pixel frame.");
                var keys = new[] { "TreeViewScript", "TreeSaveScript", "TreeSimpleExample", "TreeReportExample" };
                var commands = new[] { vm.ViewScriptCommand, vm.SaveScriptCommand, vm.ExampleCommand, vm.ExampleCommand };
                string?[] parameters = [null, null, "Simple", "Report"];
                PackIconPixelartIconsKind[] icons = [PackIconPixelartIconsKind.Code, PackIconPixelartIconsKind.Save,
                    PackIconPixelartIconsKind.Mouse, PackIconPixelartIconsKind.File];
                Equal(keys.Length, menu.Items.Count);
                var surface = ((SolidColorBrush)Application.Current.FindResource("SurfaceBrush")).Color;
                var ink = ((SolidColorBrush)Application.Current.FindResource("TextPrimaryBrush")).Color;
                var bitmap = PixelBitmap(menu, 96);
                PixelSave(menu, $"macro-more-{language}.png", 96);
                var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                Color Pixel(int x, int y)
                {
                    var offset = (y * bitmap.PixelWidth + x) * 4;
                    return Color.FromArgb(pixels[offset + 3], pixels[offset + 2], pixels[offset + 1], pixels[offset]);
                }

                for (int i = 0; i < keys.Length; i++)
                {
                    var item = (MenuItem)menu.Items[i];
                    Equal(strings.GetString(keys[i]), item.Header as string);
                    Check(ReferenceEquals(commands[i], item.Command));
                    Equal(parameters[i], item.CommandParameter as string);
                    var icon = Descendants<PackIconPixelartIcons>(item).Single();
                    Equal(icons[i], icon.Kind);
                    Equal(24d, icon.ActualWidth);
                    Equal(24d, icon.ActualHeight);
                    var bounds = PixelBounds(icon, menu);
                    var x = (int)Math.Round(bounds.Left);
                    var y = (int)Math.Round(bounds.Top);
                    // The stock Windows template paints a light gutter beside the icon.
                    Equal(surface, Pixel(x - 6, y + 12));
                    Equal(surface, Pixel(x + 12, y - 4));
                    Check(Enumerable.Range(0, 24 * 24).Any(p => Pixel(x + p % 24, y + p / 24) == ink),
                        $"Missing visible icon for {item.Header}");
                }
                view.DataContext = null;
            }
        }
        finally { strings.ApplyLanguage(original); }
        return Task.CompletedTask;
    }
}
