using System.Diagnostics;
using System.Windows.Input;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.ViewModels
{
    /// <summary>
    /// 鼠标连点 ViewModel - 管理连点设置和状态
    /// </summary>
    public class AutoClickViewModel : ViewModelBase
    {
        private readonly AutoClickService _autoClickService;

        private string? _activeHotkey;
        private AutoClickOptions _options = new();
        private AutoClickOptions? _testOptions;
        public Func<bool>? CanStartSession { get; set; }
        public AutoClickOptions Options => _options;
        internal bool IsEditingOptions { get; set; }
        private static LocalizationService Strings => LocalizationService.Current;

        public void ApplyOptions(AutoClickOptions options)
        {
            if (IsRunning) return;
            if (options.ValidationError is { } error)
            {
                StatusText = Strings.GetString(error);
                return;
            }
            SelectedButton = options.Button;
            _options = options;
            OnPropertyChanged(nameof(Options));
            RefreshSummary();
        }

        public string PositionSummary => Options.FixedPosition
            ? $"{Strings.GetString("InputFixed")} ({Options.X}, {Options.Y})"
            : Strings.GetString("InputFollow");
        public string IntervalSummary => Options.RandomInterval
            ? $"{Options.MinimumMs}–{Options.MaximumMs} ms" : $"{Options.IntervalMs} ms";
        public string CountSummary => Options.Count == 0 ? Strings.GetString("InputUnlimited") : Options.Count.ToString();
        public string HoldSummary => $"{Options.HoldMs} ms";
        public string ModeSummary => Strings.GetString(Options.HighPrecision ? "InputPrecision" : "InputCpu");
        public string RateSummary => Options.RandomInterval
            ? Strings.Format("InputRateValueRange", 1000d / Options.MaximumMs, 1000d / Options.MinimumMs)
            : Strings.Format("InputRateValue", 1000d / Options.IntervalMs);
        public string TargetSummary => Options.Window == null ? "" :
            $"{Strings.GetString(Options.Background ? "InputBackground" : "InputTargetTitle")} · {Options.Window.Title}";
        public string OffsetSummary => Options.OffsetX == 0 && Options.OffsetY == 0 ? "" :
            $"{Strings.GetString("InputRandomPosition")} · X ±{Options.OffsetX}  Y ±{Options.OffsetY} px";
        public string Summary => Strings.Format("InputSummary",
            string.Join(" · ", new[] { TargetSummary, PositionSummary, OffsetSummary }.Where(value => value.Length > 0)),
            Options.Count == 0 ? "∞" : Options.Count.ToString(), Options.HoldMs, IntervalSummary, ModeSummary);

        private void RefreshSummary()
        {
            OnPropertyChanged(nameof(PositionSummary));
            OnPropertyChanged(nameof(IntervalSummary));
            OnPropertyChanged(nameof(CountSummary));
            OnPropertyChanged(nameof(HoldSummary));
            OnPropertyChanged(nameof(ModeSummary));
            OnPropertyChanged(nameof(RateSummary));
            OnPropertyChanged(nameof(TargetSummary));
            OnPropertyChanged(nameof(OffsetSummary));
            OnPropertyChanged(nameof(Summary));
        }

        private bool _isRunning;
        private string _statusText = string.Empty;
        private int _clickCount;
        private long _lastCountUpdate;
        private const int ClickCountUpdateIntervalMs = 100;

        #region 属性

        /// <summary>
        /// 选中的鼠标按钮：left, middle, right
        /// </summary>
        public string SelectedButton
        {
            get => Options.Button;
            set
            {
                if (!IsRunning && Options.Button != value)
                {
                    _options = Options with { Button = value };
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Options));
                    OnPropertyChanged(nameof(HotkeyHintText));
                    OnPropertyChanged(nameof(IsLeftButton));
                    OnPropertyChanged(nameof(IsMiddleButton));
                    OnPropertyChanged(nameof(IsRightButton));
                }
            }
        }

        /// <summary>
        /// 是否选中左键
        /// </summary>
        public bool IsLeftButton
        {
            get => Options.Button == "left";
            set { if (value) SelectedButton = "left"; OnPropertyChanged(); }
        }

        /// <summary>
        /// 是否选中中键
        /// </summary>
        public bool IsMiddleButton
        {
            get => Options.Button == "middle";
            set { if (value) SelectedButton = "middle"; OnPropertyChanged(); }
        }

        /// <summary>
        /// 是否选中右键
        /// </summary>
        public bool IsRightButton
        {
            get => Options.Button == "right";
            set { if (value) SelectedButton = "right"; OnPropertyChanged(); }
        }

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (SetProperty(ref _isRunning, value))
                {
                    OnPropertyChanged(nameof(IsNotRunning));
                    OnPropertyChanged(nameof(HotkeyHintText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// 是否未在连点
        /// </summary>
        public bool IsNotRunning => !_isRunning;

        public bool HasActiveHotkey => !string.IsNullOrWhiteSpace(_activeHotkey);

        internal string? ActiveHotkey
        {
            get => _activeHotkey;
            set
            {
                if (!SetProperty(ref _activeHotkey, value)) return;
                OnPropertyChanged(nameof(HasActiveHotkey));
                OnPropertyChanged(nameof(HotkeyHintText));
            }
        }

        /// <summary>
        /// 快捷键提示文本
        /// </summary>
        public string HotkeyHintText => HasActiveHotkey
            ? Strings.Format(IsRunning ? "AutoClickStopHint" : "AutoClickStartHint",
                ActiveHotkey!, GetButtonName(SelectedButton))
            : string.Empty;

        /// <summary>
        /// 状态文本
        /// </summary>
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        /// <summary>
        /// 已点击次数
        /// </summary>
        public int ClickCount
        {
            get => _clickCount;
            set => SetProperty(ref _clickCount, value);
        }

        #endregion

        #region 命令

        public ICommand ToggleCommand { get; }
        public Task StopAsync() => _autoClickService.StopAsync();

        #endregion

        public AutoClickViewModel(AutoClickService autoClickService)
        {
            _autoClickService = autoClickService ?? throw new ArgumentNullException(nameof(autoClickService));
            _statusText = LocalizationService.Current.GetString("StatusReady");

            ToggleCommand = new RelayCommand(_ =>
            {
                if (IsRunning) Stop();
                else Start(manual: true);
            }, _ => IsRunning || (!IsEditingOptions && CanStartSession?.Invoke() != false));

            // 订阅服务事件
            _autoClickService.RunningStateChanged += OnRunningStateChanged;
            _autoClickService.ClickCountChanged += OnClickCountChanged;
            LocalizationService.Current.LanguageChanged += OnLanguageChanged;
        }

        /// <summary>
        /// 切换连点开始/停止
        /// </summary>
        public void Toggle()
        {
            if (IsRunning)
            {
                Stop();
            }
            else
            {
                Start();
            }
        }

        private void Start(bool manual = false)
        {
            if (IsRunning || IsEditingOptions || CanStartSession?.Invoke() == false) return;
            var options = Options;
            if (options.ValidationError is { } error)
            {
                StatusText = Strings.GetString(error);
                return;
            }
            // Manual startup leaves time to reposition the pointer or return focus
            // to a bound foreground window when the hotkey is unavailable.
            if (manual && (!options.FixedPosition || options.Window != null && !options.Background))
                options = options with { StartDelayMs = 1500 };
            StatusText = options.StartDelayMs > 0
                ? Strings.GetString(options.Window == null ? "InputStarting" : "InputActivate") : Summary;
            if (!_autoClickService.Start(options))
                StatusText = Strings.GetString("StatusStartFailed");
        }

        /// <summary>Send one background click from the dialog draft without applying it.</summary>
        public async Task<string> TestBackgroundClickAsync(AutoClickOptions options)
        {
            if (IsRunning || _testOptions != null || CanStartSession?.Invoke() == false)
                throw new InvalidOperationException(Strings.GetString("InputTestBusy"));
            if (!options.Background || options.Window == null)
                throw new InvalidOperationException(Strings.GetString("InputChooseWindow"));
            var test = options with { Count = 1, StartDelayMs = 0, OffsetX = 0, OffsetY = 0 };
            if (test.ValidationError is { } error) throw new ArgumentException(Strings.GetString(error));
            _testOptions = test;
            try
            {
                if (!_autoClickService.Start(test))
                    throw new InvalidOperationException(Strings.GetString("StatusStartFailed"));
                // A short test can finish before the first await. Publish its final state
                // here so the dialog can immediately retry, even after a failed click.
                try { await _autoClickService.Completion; }
                finally { UpdateStoppedState(); }
                if (_autoClickService.Failure is { } failure)
                    throw new InvalidOperationException(failure.Message, failure);
                if (_autoClickService.ClickCount != 1) throw new OperationCanceledException();
                return StatusText;
            }
            finally { _testOptions = null; }
        }

        private void Stop()
        {
            _autoClickService.Stop();
            StatusText = LocalizationService.Current.GetString("AutoClickStopping");
        }

        private string GetButtonName(string button) => button switch
        {
            "left" => LocalizationService.Current.GetString("MouseButtonLeft"),
            "middle" => LocalizationService.Current.GetString("MouseButtonMiddle"),
            "right" => LocalizationService.Current.GetString("MouseButtonRight"),
            _ => button
        };

        #region 事件处理

        private void OnRunningStateChanged(object? sender, bool isRunning)
        {
            if (!isRunning && _testOptions != null) return;
            BeginOnUIThread(() =>
            {
                if (isRunning)
                {
                    IsRunning = true;
                    ClickCount = 0;
                    Interlocked.Exchange(ref _lastCountUpdate, Stopwatch.GetTimestamp());
                }
                else UpdateStoppedState();
            });
        }

        private void UpdateStoppedState()
        {
            IsRunning = false;
            ClickCount = _autoClickService.ClickCount;
            StatusText = _autoClickService.Failure?.Message ?? (_testOptions != null
                ? ClickCount == 1 ? Strings.Format("InputTestSent", _testOptions.Window!.Title) : Strings.GetString("InputTestStopped")
                : Options.Background && ClickCount > 0
                    ? Strings.Format("InputSent", Options.Window?.Title, ClickCount)
                    : Strings.Format("InputStopped", ClickCount, _autoClickService.AverageIntervalMs));
        }

        private void OnClickCountChanged(object? sender, int count)
        {
            // 节流：每隔 ClickCountUpdateIntervalMs 毫秒更新一次 UI
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastCountUpdate)).TotalMilliseconds >= ClickCountUpdateIntervalMs)
            {
                Interlocked.Exchange(ref _lastCountUpdate, Stopwatch.GetTimestamp());
                BeginOnUIThread(() =>
                {
                    if (!IsRunning) return;
                    ClickCount = count;
                    if (_testOptions == null) StatusText = Summary;
                });
            }
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            OnUIThread(() =>
            {
                OnPropertyChanged(nameof(HotkeyHintText));
                RefreshSummary();
                StatusText = IsRunning
                    ? Summary
                    : ClickCount > 0
                        ? LocalizationService.Current.Format("StatusStoppedClicks", ClickCount)
                        : LocalizationService.Current.GetString("StatusReady");
            });
        }

        #endregion

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _autoClickService.RunningStateChanged -= OnRunningStateChanged;
                _autoClickService.ClickCountChanged -= OnClickCountChanged;
                LocalizationService.Current.LanguageChanged -= OnLanguageChanged;
                _autoClickService.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
