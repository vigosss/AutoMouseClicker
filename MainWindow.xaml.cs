using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.Macros;
using Ming_AutoClicker.Views.Recordings;
using Ming_AutoClicker.Views.Schedules;
using Ming_AutoClicker.Views.Settings;
using Ming_AutoClicker.Views.Shared;

namespace Ming_AutoClicker
{
    public partial class MainWindow : Window
    {
        private MainViewModel? _viewModel;
        private ScheduleWindow? _schedules;
        private PropertyChangedEventHandler? _propertyChangedHandler;
        private PropertyChangedEventHandler? _autoClickPropertyChangedHandler;
        private HwndSource? _hwndSource;
        private System.Windows.Forms.NotifyIcon? _trayIcon;
        private System.Windows.Forms.ContextMenuStrip? _trayMenu;
        private System.Drawing.Icon? _trayDrawingIcon;
        private bool _allowExit;
        private bool _exitPending;
        private object _contentEnabledValue = DependencyProperty.UnsetValue;
        private bool _viewInitialized;

        public MainWindow()
        {
            InitializeComponent();

            // 显示当前版本号
            var versionString = Assembly.GetEntryAssembly()?
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion ?? "0.0.0";
            var cleanVersion = versionString.Split('+', '-')[0];
            VersionText.Text = $"v{cleanVersion}";

            Loaded += OnLoaded;
            SourceInitialized += OnSourceInitialized;
            Closing += OnClosing;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            InitializeTrayIcon();
            if (_viewInitialized)
                return;
            _viewInitialized = true;

            _viewModel = DataContext as MainViewModel;
            if (_viewModel == null) return;

            // 设置 AutoClickView 的 DataContext
            AutoClickView.DataContext = _viewModel.AutoClickViewModel;
            RecordingPage.DataContext = _viewModel.RecordingPageViewModel;

            // 监听执行状态变化，更新状态指示灯颜色
            _propertyChangedHandler = (s, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.IsExecuting) ||
                    args.PropertyName == nameof(MainViewModel.CurrentTabIndex))
                {
                    Dispatcher.Invoke(() => UpdateStatusIndicator());
                }
            };
            _viewModel.PropertyChanged += _propertyChangedHandler;

            // 监听 AutoClickViewModel 的运行状态
            _autoClickPropertyChangedHandler = (s, args) =>
            {
                if (args.PropertyName == nameof(AutoClickViewModel.IsRunning))
                {
                    Dispatcher.Invoke(() => UpdateStatusIndicator());
                }
            };
            _viewModel.AutoClickViewModel.PropertyChanged += _autoClickPropertyChangedHandler;
            _viewModel.RecordingPageViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(RecordingPageViewModel.State)) Dispatcher.Invoke(UpdateStatusIndicator);
            };

            // 初始化宏列表视图事件
            MacroListView.RequestEdit += OnRequestEdit;
            MacroListView.RequestHotkey += OnMacroHotkey;
            _viewModel.RecordingPageViewModel.HotkeyRequested += OnRecordingHotkey;
            _viewModel.RecordingPageViewModel.OptimizeRequested += OnOptimizeRecording;
            _viewModel.RecordingPageViewModel.RenameRequested += OnRenameRecording;

            // 订阅 ViewModel 的编辑请求事件
            _viewModel.EditRequested += OnRequestEdit;

            // 注册全局热键
            var hwnd = new WindowInteropHelper(this).Handle;
            _viewModel.RegisterHotkey(hwnd);
            _viewModel.StartSchedules(() => _schedules?.IsEditing == true ||
                ComponentDispatcher.IsThreadModal || !Helpers.Win32Api.IsWindowEnabled(hwnd));
        }

        private void OnSchedulesClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null || _exitPending) return;
            if (_schedules == null)
            {
                _schedules = new ScheduleWindow(_viewModel, _viewModel.Schedules) { Owner = this };
                _schedules.Closed += (_, _) => _schedules = null;
                _schedules.Show();
            }
            else
            {
                if (_schedules.WindowState == WindowState.Minimized)
                    _schedules.WindowState = WindowState.Normal;
                _schedules.Activate();
            }
        }

        /// <summary>
        /// 更新状态指示灯颜色
        /// </summary>
        private void UpdateStatusIndicator()
        {
            if (_viewModel == null) return;

            bool isRunning;
            if (_viewModel.CurrentTabIndex == 0)
            {
                isRunning = _viewModel.AutoClickViewModel.IsRunning;
            }
            else if (_viewModel.CurrentTabIndex == 1)
            {
                isRunning = _viewModel.IsExecuting;
            }
            else
            {
                isRunning = _viewModel.RecordingPageViewModel.State != RecordingState.Idle;
            }

            StatusIndicator.Fill = isRunning
                ? FindResource("SuccessBrush") as SolidColorBrush ?? new SolidColorBrush(Colors.LimeGreen)
                : FindResource("TextDisabledBrush") as SolidColorBrush ?? new SolidColorBrush(Colors.Gray);
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _hwndSource?.AddHook(WndProc);
        }

        /// <summary>
        /// 窗口消息处理 - 转发热键消息给 ViewModel
        /// </summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Helpers.Win32Api.WM_HOTKEY)
            {
                if (_viewModel != null)
                {
                    if (!_exitPending)
                        _viewModel.HandleHotkeyMessage(msg, wParam, lParam);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            // 移除 WndProc 钩子
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }

            // 取消事件订阅
            if (_viewModel != null && _propertyChangedHandler != null)
            {
                _viewModel.PropertyChanged -= _propertyChangedHandler;
            }
            if (_viewModel != null && _autoClickPropertyChangedHandler != null)
            {
                _viewModel.AutoClickViewModel.PropertyChanged -= _autoClickPropertyChangedHandler;
            }

            MacroListView.RequestEdit -= OnRequestEdit;
            MacroListView.RequestHotkey -= OnMacroHotkey;
            if (_viewModel != null)
            {
                _viewModel.EditRequested -= OnRequestEdit;
                _viewModel.RecordingPageViewModel.HotkeyRequested -= OnRecordingHotkey;
                _viewModel.RecordingPageViewModel.OptimizeRequested -= OnOptimizeRecording;
                _viewModel.RecordingPageViewModel.RenameRequested -= OnRenameRecording;
            }

            _viewModel?.UnregisterHotkey();
            _viewModel?.Dispose();

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _trayMenu = null;
            _trayDrawingIcon?.Dispose();
            _trayDrawingIcon = null;
        }

        private void InitializeTrayIcon()
        {
            if (_trayIcon != null)
                return;

            _trayDrawingIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            _trayMenu = new System.Windows.Forms.ContextMenuStrip();

            var showItem = new System.Windows.Forms.ToolStripMenuItem(
                LocalizationService.Current.GetString("TrayShow"));
            showItem.Click += (_, _) => Dispatcher.Invoke(RestoreFromTray);

            var exitItem = new System.Windows.Forms.ToolStripMenuItem(
                LocalizationService.Current.GetString("TrayExit"));
            exitItem.Click += (_, _) => Dispatcher.Invoke(ExitFromTray);

            _trayMenu.Items.Add(showItem);
            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = _trayDrawingIcon ?? System.Drawing.SystemIcons.Application,
                Text = LocalizationService.Current.GetString("AppTitle"),
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        }

        private void OnClosing(object? sender, CancelEventArgs e)
        {
            if (_allowExit)
                return;

            e.Cancel = true;
            _schedules?.Close();
            ShowInTaskbar = false;
            Hide();
            _trayIcon?.ShowBalloonTip(
                1800,
                LocalizationService.Current.GetString("AppTitle"),
                LocalizationService.Current.GetString("TrayMinimized"),
                System.Windows.Forms.ToolTipIcon.Info);
        }

        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        internal async Task<bool> TryPrepareExitAsync()
        {
            if (_exitPending) return false;
            _exitPending = true;
            if (Content is UIElement content)
            {
                // The effective value can be false while a modal update window
                // disables its owner. Preserve the root's local value instead.
                _contentEnabledValue = content.ReadLocalValue(UIElement.IsEnabledProperty);
                content.IsEnabled = false;
            }
            try
            {
                if (_viewModel != null)
                    await _viewModel.PrepareForExitAsync(TimeSpan.FromSeconds(5));
                return true;
            }
            catch (Exception)
            {
                CancelExitPreparation();
                Dialog.ShowError(LocalizationService.Current.GetString("ExitCleanupFailed"),
                    LocalizationService.Current.GetString("TrayExit"));
                return false;
            }
        }

        internal void CancelExitPreparation()
        {
            if (!_exitPending) return;
            _exitPending = false;
            _viewModel?.CancelExitPreparation();
            if (Content is UIElement content)
            {
                if (_contentEnabledValue == DependencyProperty.UnsetValue)
                    content.ClearValue(UIElement.IsEnabledProperty);
                else
                    content.SetValue(UIElement.IsEnabledProperty, _contentEnabledValue);
            }
        }

        private async void ExitFromTray()
        {
            if (!await TryPrepareExitAsync()) return;
            _allowExit = true;
            if (_trayIcon != null)
                _trayIcon.Visible = false;
            Close();
            Application.Current.Shutdown();
        }

        private void OnMacroHotkey(object? sender, MacroProfile macro) => ShowItemHotkey(macro.Hotkey, g => _viewModel!.SetMacroHotkey(macro,g));
        private void OnRecordingHotkey(RecordingItemViewModel item) => ShowItemHotkey(item.Model.Hotkey, g => _viewModel!.SetRecordingHotkey(item,g));
        private void OnRenameRecording(RecordingItemViewModel item)
        {
            var dialog = new RenameRecordingWindow(item.Name) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            if (!_viewModel!.RecordingPageViewModel.TryRename(item, dialog.ResultName, out var error))
                Dialog.ShowError(error, LocalizationService.Current.GetString("RecordingRenameTitle"));
        }
        private void OnOptimizeRecording(RecordingItemViewModel item)
        {
            var window = new OptimizeWindow(item.Model) { Owner = this };
            if (window.ShowDialog() == true && window.Result != null)
            {
                item.Model.Name = window.Result.Name;
                item.Model.Actions = window.Result.Actions;
                _viewModel!.RecordingPageViewModel.Save(item.Model);
                _viewModel.RecordingPageViewModel.OnRecordingOptimized(item);
            }
        }
        private void ShowItemHotkey(HotkeyGesture? current, Func<HotkeyGesture?, HotkeyRegistrationResult> save)
        {
            var dialog=new ItemHotkeyWindow(current){Owner=this};if(dialog.ShowDialog()!=true)return;var result=save(dialog.Result);if(!result.Success)Dialog.ShowWarning(result.Message,LocalizationService.Current.GetString("ItemHotkeyUnavailableTitle"));
        }

        private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
        {
            var viewModel = DataContext as MainViewModel ?? _viewModel;
            if (viewModel == null)
                return;

            var dialog = new HotkeySettingsWindow(
                viewModel.ConfiguredHotkey,
                viewModel.ConfiguredLanguage,
                viewModel.TryUpdateSettings,
                App.RunLog)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }

        /// <summary>
        /// 切换到编辑器视图（以弹窗方式）
        /// </summary>
        private void OnRequestEdit(object? sender, MacroProfile macro)
        {
            if (_viewModel == null) return;

            // 深拷贝，避免编辑时污染原始数据
            var macroClone = macro.DeepClone();

            // 创建编辑器 ViewModel
            var editorViewModel = new MacroEditorViewModel(
                App.StorageService!,
                App.ScreenCaptureService!,
                App.ImageMatchService!,
                macroClone,
                _viewModel.Macros);

            // 创建编辑器弹窗
            var editorWindow = new Window
            {
                Title = LocalizationService.Current.Format("EditorWindowTitle", macro.Name),
                Style = FindResource("PixelWindow") as Style,
                Width = Math.Min(1120, SystemParameters.WorkArea.Width),
                Height = Math.Min(740, SystemParameters.WorkArea.Height),
                MinWidth = 700,
                MinHeight = 500,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResize,
                Background = FindResource("BackgroundBrush") as Brush ?? Brushes.White
            };

            var editorView = new MacroEditorView
            {
                DataContext = editorViewModel
            };

            editorWindow.Content = editorView;

            // 处理保存请求
            editorView.RequestSave += (s, editedMacro) =>
            {
                // Keep the draft and editor open if the atomic save fails.
                App.StorageService!.Save(editedMacro);
                var original = _viewModel.Macros.FirstOrDefault(m => m.Id == editedMacro.Id);
                if (original != null)
                {
                    original.Name = editedMacro.Name;
                    original.Script = editedMacro.Script;
                    original.LoopEnabled = editedMacro.LoopEnabled;
                    original.LoopCount = editedMacro.LoopCount;
                    original.LoopIntervalMs = editedMacro.LoopIntervalMs;
                    original.UpdatedAt = editedMacro.UpdatedAt;

                    original.Actions.Clear();
                    foreach (var action in editedMacro.Actions)
                    {
                        original.Actions.Add(action.Clone());
                    }
                }

                editorWindow.Close();
            };

            // 处理关闭请求
            editorView.RequestClose += (s, e) =>
            {
                editorWindow.Close();
            };

            bool stoppingEditor = false;
            editorWindow.Closing += async (_, args) =>
            {
                if (!editorViewModel.Session.IsRunning) return;
                args.Cancel = true;
                if (stoppingEditor) return;
                stoppingEditor = true;
                await editorViewModel.Session.StopAsync();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                stoppingEditor = false;
                if (editorWindow.IsVisible) editorWindow.Close();
            };

            // 窗口关闭时清理
            editorWindow.Closed += (s, e) =>
            {
                if (editorView.DataContext is IDisposable disposable)
                {
                    disposable.Dispose();
                }
                _viewModel.LoadMacros();
            };

            _viewModel.AttachEditor(editorViewModel);
            try { editorWindow.ShowDialog(); }
            finally { _viewModel.DetachEditor(editorViewModel); }
        }
    }
}
