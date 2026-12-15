using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ming_AutoClicker.Helpers;
using Ming_AutoClicker.Models;
using Ming_AutoClicker.Services;
using Ming_AutoClicker.ViewModels;
using Ming_AutoClicker.Views.Shared;

namespace Ming_AutoClicker.Views.AutoClick;

public partial class AutoClickOptionsWindow : Window
{
    public AutoClickOptions Options { get; private set; }
    private readonly AutoClickViewModel? _vm;
    private WindowBinding? _target;
    private bool _testing;
    private bool _closeRequested;
    private Task? _stopTask;

    public AutoClickOptionsWindow(AutoClickOptions options, AutoClickViewModel? vm = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        };
        Options = options;
        _vm = vm;
        IntervalInput.Text = options.IntervalMs.ToString();
        CountInput.Text = options.Count.ToString();
        HoldInput.Text = options.HoldMs.ToString();
        PrecisionMode.IsChecked = options.HighPrecision;
        CpuMode.IsChecked = !options.HighPrecision;
        FollowMode.IsChecked = !options.FixedPosition;
        FixedMode.IsChecked = options.FixedPosition;
        RandomInterval.IsChecked = options.RandomInterval;
        RandomPosition.IsChecked = options.OffsetX != 0 || options.OffsetY != 0;
        MinimumInput.Text = options.MinimumMs.ToString();
        MaximumInput.Text = options.MaximumMs.ToString();
        RadiusX.Text = options.OffsetX.ToString();
        RadiusY.Text = options.OffsetY.ToString();
        PositionX.Text = options.X.ToString();
        PositionY.Text = options.Y.ToString();
        BackgroundMode.IsChecked = options.Background;
        BindWindow(options.Window);
        SettingsPanel.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnInputChanged));
        SettingsPanel.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnInputChanged));
        SettingsPanel.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnInputChanged));
    }

    private static string Text(string key) => LocalizationService.Current.GetString(key);

    private static bool TryInterval(TextBox input, out int value) =>
        int.TryParse(input.Text, out value) && value is >= 1 and <= 60_000;

    private void OnInputChanged(object sender, RoutedEventArgs e) => RefreshFields();

    private void RefreshFields()
    {
        ErrorLabel.Text = TestResultLabel.Text = "";
        var random = RandomInterval.IsChecked == true;
        IntervalInput.IsEnabled = !random;
        RandomIntervalFields.IsEnabled = random;
        var loc = LocalizationService.Current;
        if (random)
        {
            RateLabel.Text = TryInterval(MinimumInput, out var min) && TryInterval(MaximumInput, out var max) && min <= max
                ? loc.Format("InputRateRange", 1000d / max, 1000d / min) : "—";
        }
        else
        {
            RateLabel.Text = TryInterval(IntervalInput, out var interval)
                ? loc.Format("InputRate", 1000d / interval) : "—";
        }
        var canTest = _target != null && BackgroundMode.IsChecked == true;
        TestClickButton.Visibility = canTest ? Visibility.Visible : Visibility.Collapsed;
        TestClickButton.IsEnabled = canTest && _vm != null;
    }

    private void BindWindow(WindowBinding? target)
    {
        _target = target;
        FollowMode.IsEnabled = target == null;
        BackgroundMode.IsEnabled = UnbindButton.IsEnabled = target != null;
        if (target == null) BackgroundMode.IsChecked = false;
        else FixedMode.IsChecked = true;
        Target.Text = target?.ToString() ?? Text("InputDesktop");
        RefreshFields();
    }

    private void OnBind(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        try
        {
            if (WindowInputService.PickWindow(this) is not { } target) return;
            BindWindow(target);
            // Desktop coordinates must not be silently reused as client coordinates.
            PositionX.Clear();
            PositionY.Clear();
        }
        catch (Exception ex) { ErrorLabel.Text = ex.Message; TestResultLabel.Text = ""; }
    }

    private void OnUnbind(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        BindWindow(null);
        FollowMode.IsChecked = true;
        PositionX.Clear();
        PositionY.Clear();
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        ErrorLabel.Text = TestResultLabel.Text = "";
        try
        {
            using var visibility = CaptureWindowVisibilityScope.HideVisibleWindows(this);
            var picker = new CoordinatePickWindow();
            var x = 0;
            var y = 0;
            picker.CoordinatePicked += (px, py) => (x, y) = (px, py);
            if (picker.ShowDialog() != true) return;
            if (_target != null)
            {
                var point = new WindowTarget(_target).ClientPoint(x, y);
                (x, y) = (point.X, point.Y);
            }
            FixedMode.IsChecked = true;
            PositionX.Text = x.ToString();
            PositionY.Text = y.ToString();
        }
        catch (Exception ex) { ErrorLabel.Text = ex.Message; }
    }

    internal AutoClickOptions ReadOptions() => ReadOptions(test: false);

    private AutoClickOptions ReadOptions(bool test)
    {
        static int Read(TextBox box)
        {
            if (int.TryParse(box.Text, out var value)) return value;
            box.Focus();
            throw new ArgumentException(Text("InputInvalidNumber"));
        }

        var randomTime = RandomInterval.IsChecked == true;
        var randomPosition = !test && RandomPosition.IsChecked == true;
        var fixedPosition = FixedMode.IsChecked == true;
        // A disabled fixed interval may still contain an unfinished edit.
        var interval = randomTime && !TryInterval(IntervalInput, out _)
            ? Options.IntervalMs is >= 1 and <= 60_000 ? Options.IntervalMs : 100
            : Read(IntervalInput);
        var updated = Options with
        {
            IntervalMs = interval,
            Count = Read(CountInput), HoldMs = Read(HoldInput), HighPrecision = PrecisionMode.IsChecked == true,
            RandomInterval = randomTime, MinimumMs = randomTime ? Read(MinimumInput) : Options.MinimumMs,
            MaximumMs = randomTime ? Read(MaximumInput) : Options.MaximumMs,
            OffsetX = randomPosition ? Read(RadiusX) : 0, OffsetY = randomPosition ? Read(RadiusY) : 0,
            FixedPosition = fixedPosition, X = fixedPosition ? Read(PositionX) : 0, Y = fixedPosition ? Read(PositionY) : 0,
            Window = _target, Background = BackgroundMode.IsChecked == true
        };
        if (updated.ValidationError is { } error) throw new ArgumentException(Text(error));
        return test ? updated with { Count = 1, StartDelayMs = 0 } : updated;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_testing || _closeRequested) return;
        TestResultLabel.Text = "";
        try
        {
            Options = ReadOptions();
            DialogResult = true;
        }
        catch (ArgumentException ex) { ErrorLabel.Text = ex.Message; }
    }

    private async void OnTest(object sender, RoutedEventArgs e) => await RunTestAsync();

    internal async Task RunTestAsync()
    {
        if (_testing || _closeRequested || _vm == null || _target == null || BackgroundMode.IsChecked != true) return;
        ErrorLabel.Text = TestResultLabel.Text = "";
        AutoClickOptions test;
        try { test = ReadOptions(test: true); }
        catch (ArgumentException ex) { ErrorLabel.Text = ex.Message; return; }

        _testing = true;
        SettingsPanel.IsEnabled = SaveButton.IsEnabled = false;
        StopTestButton.Visibility = Visibility.Visible;
        StopTestButton.IsEnabled = true;
        try { TestResultLabel.Text = await _vm.TestBackgroundClickAsync(test); }
        catch (OperationCanceledException) { TestResultLabel.Text = Text("InputTestStopped"); }
        catch (Exception ex) { ErrorLabel.Text = ex.Message; }
        finally
        {
            if (_stopTask != null)
            {
                try { await _stopTask; }
                catch (Exception ex) { ErrorLabel.Text = ex.Message; TestResultLabel.Text = ""; }
                _stopTask = null;
            }
            _testing = false;
            StopTestButton.Visibility = Visibility.Collapsed;
            if (_closeRequested)
            {
                // Defer the second Close until the original Closing callback has returned.
                _ = Dispatcher.InvokeAsync(Close);
            }
            else SettingsPanel.IsEnabled = SaveButton.IsEnabled = true;
        }
    }

    private void OnStopTest(object sender, RoutedEventArgs e) => RequestStop();

    private void RequestStop()
    {
        if (!_testing || _stopTask != null) return;
        StopTestButton.IsEnabled = false;
        _stopTask = _vm!.StopAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_testing) return;
        e.Cancel = true;
        _closeRequested = true;
        CancelButton.IsEnabled = false;
        RequestStop();
    }
}
