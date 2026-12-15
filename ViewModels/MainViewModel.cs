using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels
{
    /// <summary>
    /// 主窗口 ViewModel - 管理宏列表和执行控制
    /// </summary>
    public partial class MainViewModel : ViewModelBase
    {
        private readonly MacroStorageService _storageService;
        private readonly ScreenCaptureService _screenCaptureService;
        private readonly ImageMatchService _imageMatchService;
        private readonly MacroExecutor _macroExecutor;
        private readonly HotkeyService _hotkeyService;
        private readonly AppSettingsService _appSettingsService;
        private readonly AppSettings _appSettings;

        private MacroProfile? _selectedMacro;
        private enum MacroPhase { Idle, Preparing, Running, Stopping }
        private MacroPhase _macroPhase;
        private string _statusMessage = string.Empty;
        private string _executionStatus = string.Empty;
        private int _currentTabIndex;
        private int _autoClickCount;
        private bool _exitPending;
        private bool _allMacrosLoaded;
        private bool _isShowingMacroStartError;
        private MacroDebugSession? _editorSession;
        private IEnumerable<Recording> SavedRecordings => RecordingPageViewModel.Recordings.Select(item => item.Model);
        private bool CanStartSession() => !AutoClickViewModel.IsEditingOptions && CanStartClickSession();
        private bool CanStartClickSession() => !_exitPending && _schedulePreparation == null &&
            _editorSession == null && !IsAnyAutomationActive;
        private MacroProfile? _runningMacro;
        private CancellationTokenSource? _macroStartCancellation;
        private bool _mainWindowMinimizedForMacro;
        private WindowState _windowStateBeforeMacro = WindowState.Normal;
        private IntPtr _mainWindowHandle;
        private string _activeHotkeyDescription;
        private readonly SemaphoreSlim _targetSwitchGate = new(1, 1);

        #region 属性

        /// <summary>
        /// 鼠标连点 ViewModel
        /// </summary>
        public AutoClickViewModel AutoClickViewModel { get; }
        public RecordingPageViewModel RecordingPageViewModel { get; }

        /// <summary>
        /// 当前选中的 Tab 索引（0=鼠标连点, 1=鼠标宏, 2=录制回放）
        /// </summary>
        public int CurrentTabIndex
        {
            get => _currentTabIndex;
            set
            {
                if (SetProperty(ref _currentTabIndex, value))
                {
                    UpdateExecutionStatus();
                }
            }
        }

        /// <summary>
        /// 宏配置列表
        /// </summary>
        public ObservableCollection<MacroProfile> Macros { get; }

        /// <summary>
        /// 当前选中的宏
        /// </summary>
        public MacroProfile? SelectedMacro
        {
            get => _selectedMacro;
            set
            {
                // Keep the selection on the main macro of the active execution.
                if (IsMacroSessionActive && _runningMacro != null &&
                    value?.Id != _runningMacro.Id)
                {
                    return;
                }

                if (SetProperty(ref _selectedMacro, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// 是否正在执行宏
        /// </summary>
        public bool IsExecuting => _macroPhase == MacroPhase.Running || IsMacroStopping && _macroExecutor.IsRunning;
        public bool IsMacroSessionActive => _macroPhase != MacroPhase.Idle;
        public bool IsMacroStopping => _macroPhase == MacroPhase.Stopping;

        /// <summary>
        /// 是否未在执行宏
        /// </summary>
        public bool IsNotExecuting => !IsMacroSessionActive;

        /// <summary>
        /// 状态消息
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        /// <summary>
        /// 执行状态
        /// </summary>
        public string ExecutionStatus
        {
            get => _executionStatus;
            set => SetProperty(ref _executionStatus, value);
        }

        /// <summary>
        /// 鼠标连点次数（供底部状态栏显示）
        /// </summary>
        public int AutoClickCount
        {
            get => _autoClickCount;
            set => SetProperty(ref _autoClickCount, value);
        }

        /// <summary>
        /// 当前实际注册成功的全局启停热键。
        /// </summary>
        public string ActiveHotkeyDescription
        {
            get => _activeHotkeyDescription;
            private set
            {
                if (SetProperty(ref _activeHotkeyDescription, value))
                    OnPropertyChanged(nameof(MacroHotkeyHintText));
            }
        }

        public string MacroHotkeyHintText => IsMacroStopping
            ? LocalizationService.Current.GetString("StatusSafeStopping")
            : _hotkeyService.IsRegistered
                ? LocalizationService.Current.Format(IsMacroSessionActive ? "HotkeyMacroStopHint" : "HotkeyMacroHint", ActiveHotkeyDescription)
                : LocalizationService.Current.GetString(IsMacroSessionActive ? "HotkeyMacroStopHintDisabled" : "HotkeyMacroHintDisabled");

        public bool CanConfigureSettings => IsNotExecuting && AutoClickViewModel.IsNotRunning && RecordingPageViewModel.IsIdle;
        public bool IsNavigationEnabled => IsNotExecuting && AutoClickViewModel.IsNotRunning && RecordingPageViewModel.IsIdle;

        public HotkeyGesture ConfiguredHotkey => _appSettings.Hotkeys.ToggleExecution.Clone();
        public AppLanguage ConfiguredLanguage => _appSettings.Language;

        /// <summary>
        /// 请求编辑宏事件（由 MainWindow 订阅以切换到编辑器视图）
        /// </summary>
        public event EventHandler<MacroProfile>? EditRequested;

        #endregion

        #region 命令

        public ICommand CreateMacroCommand { get; }
        public ICommand DeleteMacroCommand { get; }
        public ICommand DuplicateMacroCommand { get; }
        public ICommand StartMacroCommand { get; }
        public ICommand MacroPrimaryActionCommand { get; }

        #endregion

        public MainViewModel(
            MacroStorageService storageService,
            ScreenCaptureService screenCaptureService,
            ImageMatchService imageMatchService,
            MacroExecutor macroExecutor,
            HotkeyService hotkeyService,
            AppSettingsService appSettingsService,
            AppSettings appSettings,
            AutoClickService autoClickService,
            RecordingStorageService recordingStorageService,
            IRecordingCaptureService globalHookService,
            PlaybackService playbackService)
        {
            _storageService = storageService ?? throw new ArgumentNullException(nameof(storageService));
            _screenCaptureService = screenCaptureService ?? throw new ArgumentNullException(nameof(screenCaptureService));
            _imageMatchService = imageMatchService ?? throw new ArgumentNullException(nameof(imageMatchService));
            _macroExecutor = macroExecutor ?? throw new ArgumentNullException(nameof(macroExecutor));
            _hotkeyService = hotkeyService ?? throw new ArgumentNullException(nameof(hotkeyService));
            _appSettingsService = appSettingsService ?? throw new ArgumentNullException(nameof(appSettingsService));
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _activeHotkeyDescription = HotkeyGestureHelper.Format(_hotkeyService.CurrentGesture);
            _statusMessage = LocalizationService.Current.GetString("StatusReady");
            _executionStatus = LocalizationService.Current.GetString("StatusNotRunning");

            Macros = new ObservableCollection<MacroProfile>();

            // 初始化鼠标连点 ViewModel
            AutoClickViewModel = new AutoClickViewModel(autoClickService ?? throw new ArgumentNullException(nameof(autoClickService)));
            RecordingPageViewModel = new RecordingPageViewModel(recordingStorageService, globalHookService, playbackService);
            AutoClickViewModel.CanStartSession = CanStartClickSession;
            RecordingPageViewModel.CanStartSession = CanStartSession;
            RecordingPageViewModel.ConvertToMacroRequested += OnConvertToMacro;

            // 订阅鼠标连点状态变化
            AutoClickViewModel.PropertyChanged += OnAutoClickViewModelPropertyChanged;
            RecordingPageViewModel.PropertyChanged += OnRecordingViewModelPropertyChanged;
            RecordingPageViewModel.RecordingDeleted += OnRecordingDeleted;

            // 默认选中第一个 Tab（鼠标连点）
            _currentTabIndex = 0;

            // 初始化命令
            InitializeMacroPackageCommands();
            CreateMacroCommand = new RelayCommand(_ => CreateMacro(), _ => IsNotExecuting);
            DeleteMacroCommand = new RelayCommand(_ => DeleteMacro(), _ => CanDeleteMacro());
            DuplicateMacroCommand = new RelayCommand(_ => DuplicateMacro(), _ => CanDuplicateMacro());
            StartMacroCommand = new RelayCommand(_ => _ = StartMacroAsync(), _ => CanStartMacro());
            MacroPrimaryActionCommand = new RelayCommand(_ => ToggleMacro(), _ => !_exitPending && (CanStartMacro() || CanStopMacro()));

            // 订阅执行器事件
            _macroExecutor.ActionStarted += OnActionStarted;
            _macroExecutor.ActionExecuted += OnActionExecuted;
            _macroExecutor.ExecutionCompleted += OnExecutionCompleted;
            _macroExecutor.StateChanged += OnExecutionStateChanged;

            // 订阅热键事件
            _hotkeyService.HotkeyPressed += OnHotkeyPressed;
            LocalizationService.Current.LanguageChanged += OnLanguageChanged;

            // 加载宏列表
            LoadMacros();
            Schedules = CreateSchedules();

            // 初始化执行状态显示
            UpdateExecutionStatus();
        }

        #region 命令实现

        private void OnConvertToMacro(MacroProfile macro)
        {
            if (!CanStartSession()) return;
            AddMacroCopy(macro);
            SelectedMacro = macro;
            CurrentTabIndex = 1;
            EditRequested?.Invoke(this, macro);
        }

        internal void AddMacroCopy(MacroProfile macro)
        {
            macro.SortOrder = Macros.Count;
            _storageService.Save(macro);
            Macros.Add(macro);
        }

        // Keep the editor attached until its worker has cleaned up outstanding input.
        internal void AttachEditor(MacroEditorViewModel editor)
        {
            editor.Recordings = SavedRecordings.ToArray();
            editor.StopGesture = _hotkeyService.IsRegistered ? ActiveHotkeyDescription : "";
            editor.ScriptCopyRequested += AddMacroCopy;
            _editorSession = editor.Session;
            _editorSession.CreateExecutor = () => new MacroExecutor(_imageMatchService, _screenCaptureService);
            _editorSession.Prepare = snapshot =>
            {
                if (_exitPending || IsAnyAutomationActive || _schedulePreparation != null)
                    throw new InvalidOperationException(LocalizationService.Current.GetString("ScheduleSkipBusy"));
                var library = Macros.Where(m => m.Id != snapshot.Id).Prepend(snapshot);
                if (!MacroExecutionPlan.TryCreate(snapshot, library, _hotkeyService.GetRegisteredHotkeys(),
                    GetHotkeyTargetDescription, out var plan, out var error, SavedRecordings))
                    throw new InvalidOperationException(error);
                return plan;
            };
        }

        internal void DetachEditor(MacroEditorViewModel editor)
        {
            editor.ScriptCopyRequested -= AddMacroCopy;
            editor.Session.Prepare = null;
            editor.Session.CreateExecutor = null;
            _editorSession = null;
        }

        private void CreateMacro()
        {
            var newMacro = new MacroProfile
            {
                Name = LocalizationService.Current.Format("DefaultMacroName", Macros.Count + 1),
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };

            Macros.Add(newMacro);
            SelectedMacro = newMacro;
            SaveAll();

            StatusMessage = LocalizationService.Current.Format("StatusCreatedMacro", newMacro.Name);
            EditRequested?.Invoke(this, newMacro);
        }

        private bool CanDeleteMacro() => SelectedMacro != null && IsNotExecuting;

        private void DeleteMacro()
        {
            if (SelectedMacro == null) return;

            var macroToDelete = SelectedMacro;
            var name = macroToDelete.Name;

            if (ShowConfirm(
                    LocalizationService.Current.Format("DeleteMacroPrompt", name),
                    LocalizationService.Current.GetString("DeleteMacroTitle")))
            {
                if (!_storageService.Delete(macroToDelete.Id))
                {
                    StatusMessage = LocalizationService.Current.Format("StatusDeleteFailed", name);
                    return;
                }

                _hotkeyService.UnregisterTarget($"macro:{macroToDelete.Id}");
                Macros.Remove(macroToDelete);
                CleanupUnusedScreenshotsIfLoaded();
                StatusMessage = LocalizationService.Current.Format("StatusDeletedMacro", name);
            }
        }

        private bool CanDuplicateMacro() => SelectedMacro != null && IsNotExecuting;

        private void DuplicateMacro()
        {
            if (SelectedMacro == null) return;

            var duplicated = SelectedMacro.DeepClone();
            duplicated.Id = Guid.NewGuid().ToString();
            duplicated.Name = SelectedMacro.Name + LocalizationService.Current.GetString("DuplicateMacroSuffix");
            duplicated.CreatedAt = DateTime.Now;
            duplicated.UpdatedAt = DateTime.Now;
            duplicated.Hotkey = null;

            Macros.Add(duplicated);
            SelectedMacro = duplicated;
            SaveAll();
            StatusMessage = LocalizationService.Current.Format("StatusDuplicatedMacro", duplicated.Name);
        }

        private bool CanStartMacro() => CanStartSession() && SelectedMacro != null &&
            !_isShowingMacroStartError && (SelectedMacro.Actions.Count > 0 || !string.IsNullOrWhiteSpace(SelectedMacro.Script));

        private async Task StartMacroAsync()
        {
            if (!CanStartMacro() || SelectedMacro == null) return;

            var sourceMacro = SelectedMacro;
            if (!MacroExecutionPlan.TryCreate(sourceMacro, Macros, _hotkeyService.GetRegisteredHotkeys(),
                    GetHotkeyTargetDescription, out var plan, out var error, SavedRecordings))
            {
                ReportMacroStartError(error);
                return;
            }

            _runningMacro = sourceMacro;
            _macroStartCancellation = new CancellationTokenSource();
            var cancellation = _macroStartCancellation;
            var token = cancellation.Token;
            var started = false;
            SetMacroPhase(MacroPhase.Preparing);

            try
            {
                MinimizeMainWindowForMacro();
                StatusMessage = LocalizationService.Current.Format("StatusPreparingMacro", sourceMacro.Name);

                // 等待主窗口完全隐藏，避免截图或坐标点击命中程序自身。
                await Task.Delay(200, token);
                token.ThrowIfCancellationRequested();

                started = LaunchMacro(sourceMacro, plan);
            }
            catch (OperationCanceledException)
            {
                ExecutionStatus = LocalizationService.Current.GetString("StatusStopped");
                StatusMessage = LocalizationService.Current.GetString("StatusStartCancelled");
            }
            catch (Exception ex)
            {
                ExecutionStatus = LocalizationService.Current.GetString("StatusStartFailed");
                StatusMessage = LocalizationService.Current.Format("StatusStartError", ex.Message);
            }
            finally
            {
                if (ReferenceEquals(_macroStartCancellation, cancellation))
                {
                    _macroStartCancellation.Dispose();
                    _macroStartCancellation = null;
                }
                if (!started) FinishMacroSession();
            }
        }

        private bool LaunchMacro(MacroProfile sourceMacro, MacroExecutionPlan plan)
        {
            ExecutionStatus = LocalizationService.Current.GetString("StatusStarting");
            StatusMessage = LocalizationService.Current.Format("StatusStartingMacro", sourceMacro.Name);
            if (!_macroExecutor.Start(plan))
            {
                StatusMessage = ExecutionStatus = LocalizationService.Current.GetString("StatusStartFailed");
                return false;
            }
            if (_macroPhase == MacroPhase.Preparing) SetMacroPhase(MacroPhase.Running);
            return true;
        }

        private void ReportMacroStartError(string message)
        {
            ExecutionStatus = LocalizationService.Current.GetString("StatusStartFailed");
            StatusMessage = message;
            // Holding the start hotkey can repeat WM_HOTKEY while the dialog runs
            // its nested message loop. Show at most one start-error dialog at a time.
            _isShowingMacroStartError = true;
            try
            {
                ShowMessage(message, ExecutionStatus, MessageBoxImage.Warning);
            }
            finally
            {
                _isShowingMacroStartError = false;
            }
        }

        private bool CanStopMacro() => _macroPhase is MacroPhase.Preparing or MacroPhase.Running;

        private void ToggleMacro()
        {
            if (_exitPending) return;
            if (CanStopMacro()) _ = StopMacroAsync();
            else if (IsNotExecuting) _ = StartMacroAsync();
        }

        private Task StopMacroAsync()
        {
            if (CanStopMacro())
            {
                SetMacroPhase(MacroPhase.Stopping);
                ExecutionStatus = LocalizationService.Current.GetString("StatusStopping");
                StatusMessage = LocalizationService.Current.GetString("StatusSafeStopping");
                _macroStartCancellation?.Cancel();
            }
            return _macroExecutor.StopAsync();
        }

        public void ToggleExecution() => ToggleExecution(HotkeyModifierKeys.None);

        private void ToggleExecution(HotkeyModifierKeys modifiers)
        {
            if (_exitPending) return;
            if (AutoClickViewModel.IsEditingOptions)
            {
                if (AutoClickViewModel.IsRunning) AutoClickViewModel.Toggle();
                return;
            }
            if (_editorSession != null) { _editorSession.Stop(); return; }
            if (_schedulePreparation != null) { _schedulePreparation.Cancel(); return; }
            if (AutoClickViewModel.IsRunning) { AutoClickViewModel.Toggle(); return; }
            if (IsMacroSessionActive) { ToggleMacro(); return; }
            if (!RecordingPageViewModel.IsIdle) { RecordingPageViewModel.Toggle(modifiers); return; }
            if (_currentTabIndex == 0)
            {
                // 鼠标连点 Tab：转发给 AutoClickViewModel
                AutoClickViewModel.Toggle();
            }
            else if (_currentTabIndex == 1)
            {
                ToggleMacro();
            }
            else
            {
                RecordingPageViewModel.Toggle();
            }
        }

        /// <summary>
        /// 根据当前 Tab 更新执行状态显示
        /// </summary>
        private void UpdateExecutionStatus()
        {
            if (_currentTabIndex == 0)
            {
                ExecutionStatus = LocalizationService.Current.GetString(
                    AutoClickViewModel.IsRunning ? "StatusAutoClicking" : "StatusNotRunning");
            }
            else if (_currentTabIndex == 1)
            {
                ExecutionStatus = IsMacroStopping ? LocalizationService.Current.GetString("StatusStopping") : _macroExecutor.State switch
                {
                    MacroExecutionState.Running => LocalizationService.Current.GetString("StatusRunning"),
                    MacroExecutionState.Paused => LocalizationService.Current.GetString("StatusPaused"),
                    MacroExecutionState.Stopped => LocalizationService.Current.GetString("StatusStopped"),
                    MacroExecutionState.Completed => LocalizationService.Current.GetString("StatusCompleted"),
                    _ => LocalizationService.Current.GetString("StatusNotRunning")
                };
            }
            else
            {
                ExecutionStatus = RecordingPageViewModel.StatusLabel;
            }
        }

        public void SaveAll()
        {
            try
            {
                _storageService.SaveMacros(Macros.ToList());
                CleanupUnusedScreenshotsIfLoaded();
                StatusMessage = LocalizationService.Current.GetString("StatusSaved");
            }
            catch (Exception ex)
            {
                StatusMessage = LocalizationService.Current.Format("StatusSaveFailed", ex.Message);
            }
        }

        private void CleanupUnusedScreenshotsIfLoaded()
        {
            if (_allMacrosLoaded && MacroEditorViewModel.TryGetDrafts(_storageService, out var drafts))
                _screenCaptureService.CleanupUnusedScreenshots(Macros.Concat(drafts));
        }

        public async Task PrepareForExitAsync(TimeSpan timeout)
        {
            _exitPending = true;
            Schedules.Stop();
            try
            {
                await Task.WhenAll(StopMacroAsync().WaitAsync(timeout),
                    AutoClickViewModel.StopAsync().WaitAsync(timeout),
                    (_editorSession?.StopAsync() ?? Task.CompletedTask).WaitAsync(timeout),
                    RecordingPageViewModel.PrepareForExitAsync(timeout));
            }
            catch
            {
                CancelExitPreparation();
                throw;
            }
        }

        public void CancelExitPreparation()
        {
            _exitPending = false;
            RecordingPageViewModel.CancelExitPreparation();
            if (_schedulesStarted) Schedules.Start();
            CommandManager.InvalidateRequerySuggested();
        }

        public void LoadMacros()
        {
            _allMacrosLoaded = false;
            try
            {
                var selectedId = SelectedMacro?.Id;
                var macros = _storageService.LoadMacros();
                Macros.Clear();
                foreach (var macro in macros)
                {
                    Macros.Add(macro);
                }
                _allMacrosLoaded = _storageService.LastLoadCompleted;
                SelectedMacro = selectedId == null
                    ? Macros.FirstOrDefault()
                    : Macros.FirstOrDefault(m => m.Id == selectedId) ?? Macros.FirstOrDefault();
                StatusMessage = LocalizationService.Current.Format("StatusLoadedMacros", Macros.Count);
            }
            catch (Exception ex)
            {
                StatusMessage = LocalizationService.Current.Format("StatusLoadFailed", ex.Message);
            }
        }

        #endregion

        #region 事件处理

        private void OnActionStarted(object? sender, MacroExecutionEventArgs e)
        {
            OnUIThread(() => StatusMessage = LocalizationService.Current.Format("StatusMacroStepStarted",
                e.MacroPath, e.ActionIndex + 1, e.Action?.GetDescription()));
        }

        private void OnActionExecuted(object? sender, MacroExecutionEventArgs e)
        {
            OnUIThread(() =>
            {
                if (e.RootMacroId != _runningMacro?.Id &&
                    Macros.FirstOrDefault(m => m.Id == e.RootMacroId) is { } newRoot)
                {
                    _runningMacro = newRoot;
                    SelectedMacro = newRoot;
                }
                var actionDesc = e.Action?.GetDescription() ?? LocalizationService.Current.GetString("ActionUnknown");
                var status = e.Outcome == MacroStepOutcome.Completed && e.Action is not (FlowAction or FindImageAction { SavesResult: true })
                    ? LocalizationService.Current.GetString("StatusSuccess") : e.Message;
                var step = LocalizationService.Current.Format("StatusActionResult", e.ActionIndex + 1, actionDesc, status);
                StatusMessage = LocalizationService.Current.Format("MacroExecutionContext", e.MacroPath, step);
            });
        }

        private void OnExecutionCompleted(object? sender, MacroExecutionEventArgs e)
        {
            OnUIThread(() =>
            {
                ExecutionStatus = LocalizationService.Current.GetString(
                    e.Success ? "StatusCompleted" : "StatusStopped");
                StatusMessage = e.Message;
                FinishMacroSession();
                _scheduledMacroResult?.TrySetResult(e);
            });
        }

        private void FinishMacroSession()
        {
            RestoreRunningMacroSelection();
            RestoreMainWindowAfterMacro();
            _runningMacro = null;
            SetMacroPhase(MacroPhase.Idle);
        }

        private void SetMacroPhase(MacroPhase phase)
        {
            if (_macroPhase == phase) return;
            _macroPhase = phase;
            OnPropertyChanged(nameof(IsExecuting));
            OnPropertyChanged(nameof(IsMacroSessionActive));
            OnPropertyChanged(nameof(IsMacroStopping));
            OnPropertyChanged(nameof(MacroHotkeyHintText));
            OnPropertyChanged(nameof(IsNotExecuting));
            OnPropertyChanged(nameof(CanConfigureSettings));
            OnPropertyChanged(nameof(IsNavigationEnabled));
            CommandManager.InvalidateRequerySuggested();
        }

        private void MinimizeMainWindowForMacro()
        {
            var mainWindow = Application.Current?.MainWindow;
            if (mainWindow == null || mainWindow.WindowState == WindowState.Minimized)
                return;

            _windowStateBeforeMacro = mainWindow.WindowState;
            _mainWindowMinimizedForMacro = true;
            mainWindow.WindowState = WindowState.Minimized;
        }

        private void RestoreMainWindowAfterMacro()
        {
            if (!_mainWindowMinimizedForMacro) return;

            var mainWindow = Application.Current?.MainWindow;
            if (mainWindow != null)
            {
                mainWindow.WindowState = _windowStateBeforeMacro;
                mainWindow.Activate();
            }
            _mainWindowMinimizedForMacro = false;
        }

        private void RestoreRunningMacroSelection()
        {
            if (_runningMacro != null && Macros.Contains(_runningMacro))
                SelectedMacro = _runningMacro;
        }

        private void OnExecutionStateChanged(object? sender, MacroExecutionState state)
        {
            OnUIThread(() =>
            {
                if (IsMacroStopping) return;
                ExecutionStatus = state switch
                {
                    MacroExecutionState.Idle => LocalizationService.Current.GetString("StatusIdle"),
                    MacroExecutionState.Running => LocalizationService.Current.GetString("StatusRunning"),
                    MacroExecutionState.Paused => LocalizationService.Current.GetString("StatusPaused"),
                    MacroExecutionState.Stopped => LocalizationService.Current.GetString("StatusStopped"),
                    MacroExecutionState.Completed => LocalizationService.Current.GetString("StatusCompleted"),
                    _ => LocalizationService.Current.GetString("StatusUnknown")
                };
            });
        }

        private void OnHotkeyPressed(object? sender, HotkeyEventArgs e)
        {
            OnUIThread(() =>
            {
                if (string.IsNullOrEmpty(e.Target)) ToggleExecution(e.Modifiers);
                else if (_editorSession == null && !AutoClickViewModel.IsEditingOptions)
                    _ = SwitchToTargetAsync(e.Target, e.Modifiers);
            });
        }

        private async Task SwitchToTargetAsync(string target, HotkeyModifierKeys modifiers)
        {
            await _targetSwitchGate.WaitAsync();
            try
            {
                if (_exitPending) return;
                if (_schedulePreparation != null)
                {
                    _schedulePreparation.Cancel();
                    return;
                }
                if (IsTargetRunning(target))
                {
                    ToggleExecution();
                    return;
                }

                if (AutoClickViewModel.IsRunning) AutoClickViewModel.Toggle();
                if (CanStopMacro()) _ = StopMacroAsync();
                if (!RecordingPageViewModel.IsIdle) RecordingPageViewModel.Toggle(modifiers);

                var until = DateTime.UtcNow.AddSeconds(5);
                while (IsAnyAutomationActive && DateTime.UtcNow < until)
                    await Task.Delay(50);

                if (IsAnyAutomationActive)
                {
                    StatusMessage = LocalizationService.Current.GetString("AutomationSwitchFailed");
                    return;
                }

                if (target.StartsWith("macro:", StringComparison.Ordinal))
                {
                    var id = target[6..];
                    SelectedMacro = Macros.FirstOrDefault(x => x.Id == id);
                    // Startup marks the target active before the delay; its hotkey can now cancel that delay.
                    if (SelectedMacro != null) _ = StartMacroAsync();
                }
                else if (target.StartsWith("recording:", StringComparison.Ordinal))
                {
                    var id = target[10..];
                    RecordingPageViewModel.SelectedRecording = RecordingPageViewModel.Recordings.FirstOrDefault(x => x.Id == id);
                    if (RecordingPageViewModel.SelectedRecording != null) RecordingPageViewModel.Toggle();
                }
            }
            finally
            {
                _targetSwitchGate.Release();
            }
        }

        private bool IsAnyAutomationActive => AutoClickViewModel.IsRunning || IsMacroSessionActive ||
            !RecordingPageViewModel.IsIdle || _editorSession?.IsRunning == true;

        private bool IsTargetRunning(string target)
        {
            if (target.StartsWith("macro:", StringComparison.Ordinal))
            {
                var rootId = IsExecuting && _macroExecutor.IsRunning ? _macroExecutor.RootMacroId : _runningMacro?.Id;
                return IsMacroSessionActive && rootId == target[6..];
            }

            return target.StartsWith("recording:", StringComparison.Ordinal) &&
                RecordingPageViewModel.IsPlaying &&
                RecordingPageViewModel.SelectedRecording?.Id == target[10..];
        }

        private void OnAutoClickViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AutoClickViewModel.IsRunning))
            {
                OnUIThread(() =>
                {
                    if (_currentTabIndex == 0)
                    {
                        ExecutionStatus = LocalizationService.Current.GetString(
                            AutoClickViewModel.IsRunning ? "StatusAutoClicking" : "StatusNotRunning");
                    }

                    OnPropertyChanged(nameof(CanConfigureSettings));
                    OnPropertyChanged(nameof(IsNavigationEnabled));
                    CommandManager.InvalidateRequerySuggested();
                });
            }
            else if (e.PropertyName == nameof(AutoClickViewModel.StatusText))
            {
                OnUIThread(() =>
                {
                    if (_currentTabIndex == 0)
                        StatusMessage = AutoClickViewModel.StatusText;
                });
            }
            else if (e.PropertyName == nameof(AutoClickViewModel.ClickCount))
            {
                // 使用异步派发，避免高频点击时阻塞 UI 线程
                var snapshot = AutoClickViewModel.ClickCount;
                BeginOnUIThread(() => AutoClickCount = snapshot);
            }
        }

        private void OnRecordingViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RecordingPageViewModel.State))
            {
                OnUIThread(() =>
                {
                    OnPropertyChanged(nameof(IsNavigationEnabled));
                    OnPropertyChanged(nameof(CanConfigureSettings));
                    UpdateExecutionStatus();
                });
            }
            else if (e.PropertyName == nameof(RecordingPageViewModel.StatusLabel) && _currentTabIndex == 2)
                OnUIThread(UpdateExecutionStatus);
        }

        private void OnRecordingDeleted(string id) => _hotkeyService.UnregisterTarget($"recording:{id}");

        #endregion

        #region 热键注册

        public bool RegisterHotkey(IntPtr windowHandle)
        {
            _mainWindowHandle = windowHandle;
            var configured = _appSettings.Hotkeys.ToggleExecution;
            var result = _hotkeyService.TryRegister(windowHandle, configured);
            if (result.Success)
            {
                UpdateActiveHotkeyDescription();
                RegisterItemHotkeys();
                return true;
            }

            var configuredText = HotkeyGestureHelper.Format(configured);
            if (!configured.Equals(HotkeyGesture.Default))
            {
                var fallback = _hotkeyService.TryRegister(windowHandle, HotkeyGesture.Default);
                if (fallback.Success)
                {
                    UpdateActiveHotkeyDescription();
                    RegisterItemHotkeys();
                    StatusMessage = LocalizationService.Current.Format("HotkeyFallback", configuredText);
                    return true;
                }
            }

            UpdateActiveHotkeyDescription();
            StatusMessage = LocalizationService.Current.Format("HotkeyUnavailable", result.Message);
            return false;
        }

        private void RegisterItemHotkeys()
        {
            var failed = false;
            foreach (var macro in Macros.Where(x => x.Hotkey != null)) failed |= !_hotkeyService.RegisterTarget(_mainWindowHandle, $"macro:{macro.Id}", macro.Hotkey!).Success;
            foreach (var recording in RecordingPageViewModel.Recordings.Where(x => x.Model.Hotkey != null)) failed |= !_hotkeyService.RegisterTarget(_mainWindowHandle, $"recording:{recording.Id}", recording.Model.Hotkey!).Success;
            if (failed) StatusMessage = LocalizationService.Current.GetString("ItemHotkeyStartupConflict");
        }

        public HotkeyRegistrationResult SetMacroHotkey(MacroProfile macro, HotkeyGesture? gesture)
        {
            ArgumentNullException.ThrowIfNull(macro);
            if (ValidateHotkeyChange(gesture) is { } failure)
                return failure;

            var target = $"macro:{macro.Id}";
            var previous = macro.Hotkey?.Clone();
            var previousActive = GetRegisteredTargetGesture(target);
            if (!_hotkeyService.UnregisterTarget(target))
                return TargetUnregisterFailed();

            if (gesture != null)
            {
                var result = _hotkeyService.RegisterTarget(_mainWindowHandle, target, gesture);
                if (!result.Success)
                {
                    RestoreTargetHotkey(target, previousActive);
                    return result;
                }
            }

            var previousUpdatedAt = macro.UpdatedAt;
            try
            {
                macro.Hotkey = gesture?.Clone();
                macro.UpdatedAt = DateTime.Now;
                _storageService.Save(macro);
                return HotkeyRegistrationResult.Succeeded();
            }
            catch (Exception ex)
            {
                macro.Hotkey = previous;
                macro.UpdatedAt = previousUpdatedAt;
                RestoreTargetHotkey(target, previousActive);
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SettingsSaveFailed,
                    LocalizationService.Current.Format("HotkeySettingsSaveFailed", ex.Message));
            }
        }

        public HotkeyRegistrationResult SetRecordingHotkey(RecordingItemViewModel item, HotkeyGesture? gesture)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (ValidateHotkeyChange(gesture) is { } failure)
                return failure;

            var target = $"recording:{item.Id}";
            var previous = item.Model.Hotkey?.Clone();
            var previousActive = GetRegisteredTargetGesture(target);
            if (!_hotkeyService.UnregisterTarget(target))
                return TargetUnregisterFailed();

            if (gesture != null)
            {
                var result = _hotkeyService.RegisterTarget(_mainWindowHandle, target, gesture);
                if (!result.Success)
                {
                    RestoreTargetHotkey(target, previousActive);
                    return result;
                }
            }

            try
            {
                item.Model.Hotkey = gesture?.Clone();
                RecordingPageViewModel.Save(item.Model);
                item.Refresh();
                return HotkeyRegistrationResult.Succeeded();
            }
            catch (Exception ex)
            {
                item.Model.Hotkey = previous;
                RestoreTargetHotkey(target, previousActive);
                item.Refresh();
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SettingsSaveFailed,
                    LocalizationService.Current.Format("HotkeySettingsSaveFailed", ex.Message));
            }
        }

        private HotkeyRegistrationResult? ValidateHotkeyChange(HotkeyGesture? gesture)
        {
            if (!CanConfigureSettings)
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SystemError,
                    LocalizationService.Current.GetString("HotkeyStopBeforeSettings"));
            if (_mainWindowHandle == IntPtr.Zero)
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SystemError,
                    LocalizationService.Current.GetString("HotkeyWindowNotReady"));
            if (gesture != null && !HotkeyGestureHelper.TryValidate(gesture, out var error))
                return HotkeyRegistrationResult.Failed(HotkeyRegistrationFailure.InvalidGesture, error);
            return null;
        }

        private HotkeyGesture? GetRegisteredTargetGesture(string target) =>
            _hotkeyService.GetRegisteredHotkeys().FirstOrDefault(hotkey => hotkey.Target == target)?.Gesture;

        private void RestoreTargetHotkey(string target, HotkeyGesture? previousActive)
        {
            if (_hotkeyService.UnregisterTarget(target) && previousActive != null)
                _hotkeyService.RegisterTarget(_mainWindowHandle, target, previousActive);
        }

        private static HotkeyRegistrationResult TargetUnregisterFailed() =>
            HotkeyRegistrationResult.Failed(
                HotkeyRegistrationFailure.SystemError,
                LocalizationService.Current.GetString("HotkeyUnregisterTargetFailed"));

        private string GetHotkeyTargetDescription(string? target)
        {
            if (string.IsNullOrEmpty(target))
                return LocalizationService.Current.GetString("MacroHotkeyTargetGlobal");
            if (target.StartsWith("macro:", StringComparison.Ordinal))
            {
                var id = target[6..];
                var name = Macros.FirstOrDefault(macro => macro.Id == id)?.Name ?? id;
                return LocalizationService.Current.Format("MacroHotkeyTargetMacro", name);
            }
            if (target.StartsWith("recording:", StringComparison.Ordinal))
            {
                var id = target[10..];
                var name = RecordingPageViewModel.Recordings.FirstOrDefault(recording => recording.Id == id)?.Name ?? id;
                return LocalizationService.Current.Format("MacroHotkeyTargetRecording", name);
            }
            return target;
        }

        /// <summary>
        /// 注册并保存设置。注册或保存失败时恢复原有配置。
        /// </summary>
        public HotkeyRegistrationResult TryUpdateSettings(HotkeyGesture gesture, AppLanguage language)
        {
            if (!CanConfigureSettings)
            {
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SystemError,
                    LocalizationService.Current.GetString("HotkeyStopBeforeSettings"));
            }

            if (_mainWindowHandle == IntPtr.Zero)
            {
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SystemError,
                    LocalizationService.Current.GetString("HotkeyWindowNotReady"));
            }

            var previousActive = _hotkeyService.CurrentGesture?.Clone();
            var previousConfigured = _appSettings.Hotkeys.ToggleExecution.Clone();
            var previousLanguage = _appSettings.Language;
            var registration = previousActive?.Equals(gesture) == true
                ? HotkeyRegistrationResult.Succeeded()
                : _hotkeyService.TryRegister(_mainWindowHandle, gesture);
            if (!registration.Success)
            {
                UpdateActiveHotkeyDescription();
                return registration;
            }

            try
            {
                _appSettings.Hotkeys.ToggleExecution = gesture.Clone();
                _appSettings.Language = language;
                _appSettingsService.Save(_appSettings);
            }
            catch (Exception ex)
            {
                _appSettings.Hotkeys.ToggleExecution = previousConfigured;
                _appSettings.Language = previousLanguage;
                if (previousActive != null)
                    _hotkeyService.TryRegister(_mainWindowHandle, previousActive);
                else
                    _hotkeyService.Unregister();

                LocalizationService.Current.ApplyLanguage(previousLanguage);
                UpdateActiveHotkeyDescription();
                return HotkeyRegistrationResult.Failed(
                    HotkeyRegistrationFailure.SettingsSaveFailed,
                    LocalizationService.Current.Format("HotkeySettingsSaveFailed", ex.Message));
            }

            LocalizationService.Current.ApplyLanguage(language);
            UpdateActiveHotkeyDescription();
            StatusMessage = LocalizationService.Current.Format("HotkeyConfigured", ActiveHotkeyDescription);
            return HotkeyRegistrationResult.Succeeded();
        }

        private void UpdateActiveHotkeyDescription()
        {
            var activeHotkey = _hotkeyService.IsRegistered
                ? _hotkeyService.GetCurrentHotkeyDescription()
                : null;
            AutoClickViewModel.ActiveHotkey = activeHotkey;
            RecordingPageViewModel.ActiveHotkey = activeHotkey;
            ActiveHotkeyDescription = activeHotkey ?? LocalizationService.Current.GetString("HotkeyDisabled");
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            OnUIThread(() =>
            {
                UpdateActiveHotkeyDescription();
                OnPropertyChanged(nameof(MacroHotkeyHintText));
                OnPropertyChanged(nameof(NextScheduleText));
                UpdateExecutionStatus();
                StatusMessage = AutoClickViewModel.IsRunning
                    ? AutoClickViewModel.StatusText
                    : LocalizationService.Current.GetString("StatusReady");
                CollectionViewSource.GetDefaultView(Macros).Refresh();
            });
        }

        public void UnregisterHotkey()
        {
            _hotkeyService.Unregister();
            UpdateActiveHotkeyDescription();
        }

        /// <summary>
        /// 处理热键窗口消息（由 MainWindow.WndProc 调用）
        /// 通过 HotkeyService 统一处理，避免重复触发
        /// </summary>
        public void HandleHotkeyMessage(int message, IntPtr wParam, IntPtr lParam)
        {
            _hotkeyService.HandleMessage(message, wParam, lParam);
        }

        #endregion

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeSchedules();
                _macroStartCancellation?.Cancel();
                _macroStartCancellation?.Dispose();
                _macroStartCancellation = null;
                AutoClickViewModel.PropertyChanged -= OnAutoClickViewModelPropertyChanged;
                AutoClickViewModel.Dispose();
                RecordingPageViewModel.Dispose();
                RecordingPageViewModel.PropertyChanged -= OnRecordingViewModelPropertyChanged;
                RecordingPageViewModel.RecordingDeleted -= OnRecordingDeleted;
                RecordingPageViewModel.ConvertToMacroRequested -= OnConvertToMacro;
                _macroExecutor.ActionStarted -= OnActionStarted;
                _macroExecutor.ActionExecuted -= OnActionExecuted;
                _macroExecutor.ExecutionCompleted -= OnExecutionCompleted;
                _macroExecutor.StateChanged -= OnExecutionStateChanged;
                _hotkeyService.HotkeyPressed -= OnHotkeyPressed;
                LocalizationService.Current.LanguageChanged -= OnLanguageChanged;
                SaveAll();
            }
            base.Dispose(disposing);
        }
    }
}
