using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Editor lifetime. Runs a validated snapshot with the application's input services.</summary>
public sealed class MacroDebugSession
{
    private MacroExecutor? _executor;
    private volatile bool _step;
    private bool _debug;
    private Task _active = Task.CompletedTask;
    internal Func<MacroProfile, MacroExecutionPlan>? Prepare { get; set; }
    internal Func<MacroExecutor>? CreateExecutor { get; set; }
    public bool IsRunning => !_active.IsCompleted || _executor != null;
    public bool IsPaused => _executor?.IsPaused == true;
    public event Action<string, string>? Changed;
    public string Variables { get; private set; } = "";
    public static string Generate(MacroProfile profile) => new MacroScript(profile).Source;

    public Task RunAsync(MacroProfile profile, bool debug)
    {
        if (IsRunning || Prepare == null || CreateExecutor == null)
            throw new InvalidOperationException(LocalizationService.Current.GetString("ScheduleSkipBusy"));
        Variables = "";
        var plan = Prepare(profile);
        return _active = RunCoreAsync(plan, debug);
    }

    private async Task RunCoreAsync(MacroExecutionPlan plan, bool debug)
    {
        using var executor = CreateExecutor!();
        _executor = executor;
        _debug = debug;
        _step = false;
        var done = new TaskCompletionSource<MacroExecutionEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        executor.DebugSession = this;
        executor.ActionExecuted += (_, e) => Changed?.Invoke(e.Action?.Id ?? "", $"{e.MacroPath} · {e.ActionIndex + 1}  {e.Message}");
        executor.ExecutionCompleted += (_, e) => done.TrySetResult(e);
        try
        {
            if (!executor.Start(plan)) throw new InvalidOperationException(LocalizationService.Current.GetString("ScheduleSkipBusy"));
            var result = await done.Task;
            if (result.WasCancelled) throw new OperationCanceledException();
            if (!result.Success) throw new InvalidOperationException(result.Message);
        }
        finally
        {
            _executor = null;
        }
    }

    internal void BeforeNode(MacroAction action, ScriptFiber fiber)
    {
        Variables = fiber.Variables;
        if (_step || (_debug && action.Breakpoint))
        {
            var reason = _step ? "TreeStepPaused" : "TreeBreakpointHit";
            _step = false;
            _executor?.Pause();
            Changed?.Invoke(action.Id, LocalizationService.Current.Format(reason, action.GetDescription()));
            return;
        }
        Changed?.Invoke(action.Id, "");
    }

    internal void Snapshot(ScriptFiber fiber) => Variables = fiber.Variables;
    public void Pause() => _executor?.Pause();
    public void Continue() { _step = false; _executor?.Resume(); }
    public void Step() { _step = true; _executor?.Resume(); }
    public void Stop() => _executor?.Stop();
    internal async Task StopAsync()
    {
        var run = _active;
        if (_executor is { } executor) await executor.StopAsync();
        // RunCoreAsync owns the executor until its completion handler and disposal
        // finish. The editor separately reports any failure from this same task.
        await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
