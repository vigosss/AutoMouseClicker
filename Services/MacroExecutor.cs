using System.Drawing;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services
{
    /// <summary>
    /// 宏执行状态
    /// </summary>
    public enum MacroExecutionState
    {
        Idle,
        Running,
        Paused,
        Stopped,
        Completed
    }

    public enum MacroStepOutcome
    {
        Completed,
        Started,
        Skipped,
        RoundEnded,
        Failed
    }

    /// <summary>
    /// 宏执行事件参数
    /// </summary>
    public class MacroExecutionEventArgs : EventArgs
    {
        public string RootMacroId { get; set; } = string.Empty;
        public string MacroName { get; set; } = string.Empty;
        public string MacroPath { get; set; } = string.Empty;
        public MacroStepOutcome Outcome { get; set; }
        public int RoundNumber { get; init; } = 1;
        public bool WasCancelled { get; internal set; }
        internal long StartedTimestamp { get; } = System.Diagnostics.Stopwatch.GetTimestamp();

        internal MacroExecutionEventArgs WithResult(MacroStepOutcome outcome, string message,
            MatchResult? matchResult = null, string? rootMacroId = null)
        {
            var result = (MacroExecutionEventArgs)MemberwiseClone();
            result.Outcome = outcome;
            result.Success = outcome is MacroStepOutcome.Completed or MacroStepOutcome.Skipped or MacroStepOutcome.RoundEnded;
            result.Message = message;
            result.MatchResult = matchResult ?? MatchResult;
            result.RootMacroId = rootMacroId ?? RootMacroId;
            return result;
        }

        /// <summary>
        /// 当前执行的动作
        /// </summary>
        public MacroAction? Action { get; set; }

        /// <summary>
        /// 动作索引
        /// </summary>
        public int ActionIndex { get; set; }

        /// <summary>
        /// 执行结果
        /// </summary>
        public bool Success { get; set; }

        /// <summary>
        /// 结果消息
        /// </summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 找图或找色步骤的匹配结果
        /// </summary>
        public MatchResult? MatchResult { get; set; }
    }

    /// <summary>
    /// 宏执行器 - 负责执行宏配置中的动作序列
    /// </summary>
    public partial class MacroExecutor : IDisposable
    {
        private readonly ImageMatchService _imageMatchService;
        private readonly ColorSearchService _colorSearchService;
        private readonly MacroInputService _inputService;
        internal MacroDebugSession? DebugSession { get; set; }
        internal IClickClock? WaitClock { get; init; }
        private volatile PlaybackService? _playback;
        
        private Task? _executionTask;
        private CancellationTokenSource? _cancellationTokenSource;
        private readonly object _lockObject = new();
        
        private volatile MacroProfile? _currentProfile;
        private volatile MacroProfile? _rootProfile;
        private volatile bool _isPaused;
        private bool _disposed;

        /// <summary>
        /// 当前执行状态
        /// </summary>
        public MacroExecutionState State { get; private set; } = MacroExecutionState.Idle;

        /// <summary>
        /// 是否正在运行
        /// </summary>
        public bool IsRunning => State is MacroExecutionState.Running or MacroExecutionState.Paused;

        /// <summary>
        /// 是否已暂停
        /// </summary>
        public bool IsPaused => _isPaused;

        /// <summary>
        /// 当前执行的宏配置
        /// </summary>
        public MacroProfile? CurrentProfile => _currentProfile;
        public string? RootMacroId => _rootProfile?.Id;

        /// <summary>
        /// 当前执行的动作索引
        /// </summary>
        public int CurrentActionIndex { get; private set; }

        /// <summary>
        /// 已完成的循环次数
        /// </summary>
        public int CompletedLoopCount { get; private set; }

        /// <summary>
        /// 动作执行完成事件
        /// </summary>
        public event EventHandler<MacroExecutionEventArgs>? ActionExecuted;
        public event EventHandler<MacroExecutionEventArgs>? ActionStarted;

        /// <summary>
        /// 宏执行完成事件
        /// </summary>
        public event EventHandler<MacroExecutionEventArgs>? ExecutionCompleted;

        /// <summary>
        /// 状态变更事件
        /// </summary>
        public event EventHandler<MacroExecutionState>? StateChanged;

        /// <summary>
        /// 找图匹配超时时间（毫秒）
        /// </summary>
        public int FindImageTimeoutMs { get; set; } = 30000;

        /// <summary>
        /// 找图检查间隔（毫秒）
        /// </summary>
        public int FindImageIntervalMs { get; set; } = 200;

        public MacroExecutor(ImageMatchService imageMatchService, ScreenCaptureService screenCaptureService,
            MacroInputService? inputService = null, ColorSearchService? colorSearchService = null)
        {
            _imageMatchService = imageMatchService ?? throw new ArgumentNullException(nameof(imageMatchService));
            ArgumentNullException.ThrowIfNull(screenCaptureService);
            _colorSearchService = colorSearchService ?? new ColorSearchService(new DesktopImageFrameSource(screenCaptureService));
            _inputService = inputService ?? new MacroInputService();
        }

        /// <summary>
        /// 启动宏执行
        /// </summary>
        /// <param name="profile">宏配置</param>
        /// <returns>是否启动成功</returns>
        public bool Start(MacroProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!MacroExecutionPlan.TryPrepare(profile, [profile], [], _ => string.Empty, out var plan, out var failure))
            {
                OnExecutionCompleted(failure);
                return false;
            }
            return Start(plan);
        }

        public bool Start(MacroExecutionPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            lock (_lockObject)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_executionTask != null && !_executionTask.IsCompleted)
                {
                    return false;
                }

                _cancellationTokenSource?.Dispose();
                _rootProfile = _currentProfile = plan.Entry;
                _cancellationTokenSource = new CancellationTokenSource();
                var cancellationToken = _cancellationTokenSource.Token;
                _isPaused = false;
                CurrentActionIndex = 0;
                CompletedLoopCount = 0;

                SetState(MacroExecutionState.Running);
                // Always enter ExecuteAsync so an immediate stop still publishes completion.
                _executionTask = Task.Run(() => ExecuteAsync(plan, cancellationToken));
                return true;
            }
        }

        /// <summary>
        /// 停止宏执行
        /// </summary>
        public void Stop() => _ = StopAsync();

        internal Task StopAsync()
        {
            lock (_lockObject)
            {
                if (IsRunning)
                    _cancellationTokenSource?.Cancel();
                return _executionTask ?? Task.CompletedTask;
            }
        }

        /// <summary>
        /// 暂停宏执行
        /// </summary>
        public void Pause()
        {
            lock (_lockObject)
            {
                if (State != MacroExecutionState.Running)
                {
                    return;
                }

                _isPaused = true;
                _playback?.PausePlayback();
                SetState(MacroExecutionState.Paused);
            }
        }

        /// <summary>
        /// 恢复宏执行
        /// </summary>
        public void Resume()
        {
            lock (_lockObject)
            {
                if (State != MacroExecutionState.Paused)
                {
                    return;
                }

                _isPaused = false;
                _playback?.ResumePlayback();
                SetState(MacroExecutionState.Running);
            }
        }

        /// <summary>
        /// 切换暂停/恢复状态
        /// </summary>
        public void TogglePause()
        {
            if (IsPaused)
            {
                Resume();
            }
            else if (IsRunning)
            {
                Pause();
            }
        }


        // Each invocation owns a Lua coroutine, local match results and timers. A call
        // suspends its caller; a jump replaces the entire invocation stack.
        private async Task ExecuteAsync(MacroExecutionPlan plan, CancellationToken token)
        {
            var strings = LocalizationService.Current;
            var root = plan.Entry;
            var stack = new List<ExecutionFrame>();
            var last = new MacroExecutionEventArgs
            {
                RootMacroId = root.Id, MacroName = MacroExecutionPlan.DisplayName(root),
                MacroPath = MacroExecutionPlan.DisplayName(root), Success = true
            };
            var output = new FlowInput(_inputService.Sender);
            using var vision = new MacroVision(_imageMatchService, _colorSearchService);
            MacroExecutionEventArgs? earlyEnd = null;
            try
            {
                using var timer = WaitClock == null ? new ClickClock(token) : null;
                var clock = WaitClock ?? timer!;
                // Compile every reachable target before the first input, including branches
                // not taken in the first iteration. Nothing runs during compilation.
                var programs = new Dictionary<string, MacroScript>();
                var firstRun = new Dictionary<string, ScriptFiber>();
                foreach (var profile in plan.Profiles)
                {
                    token.ThrowIfCancellationRequested();
                    var source = programs[profile.Id] = new MacroScript(profile);
                    try { firstRun[profile.Id] = new ScriptFiber(source); }
                    catch (MoonSharp.Interpreter.InterpreterException ex)
                    {
                        last.MacroName = last.MacroPath = MacroExecutionPlan.DisplayName(profile);
                        last.ActionIndex = source.NodeForError(ex.DecoratedMessage ?? ex.Message) ?? 0;
                        last.Action = source.Nodes.ElementAtOrDefault(last.ActionIndex);
                        throw;
                    }
                }
                ExecutionFrame Create(MacroProfile profile)
                {
                    var fiber = firstRun.Remove(profile.Id, out var prepared) ? prepared : new ScriptFiber(programs[profile.Id]);
                    var frame = new ExecutionFrame(profile, fiber, plan);
                    fiber.Resolve = frame.Resolve;
                    return frame;
                }
                stack.Add(Create(root));
                while (true)
                {
                    await WaitForResumeAsync(token);
                    var frame = stack[^1];
                    _currentProfile = frame.Profile;
                    var request = frame.Fiber.Next(token);
                    if (request == null)
                    {
                        if (!frame.Fiber.Done) continue; // Instruction budget elapsed.
                        DebugSession?.Snapshot(frame.Fiber);
                        if (stack.Count > 1)
                        {
                            stack.RemoveAt(stack.Count - 1);
                            var caller = stack[^1];
                            _currentProfile = caller.Profile;
                            CurrentActionIndex = caller.StartedCall!.ActionIndex;
                            last = caller.StartedCall.WithResult(MacroStepOutcome.Completed,
                                caller.StartedCall.Action!.GetDescription());
                            caller.StartedCall = null;
                            OnActionExecuted(last);
                            continue;
                        }

                        CompletedLoopCount++;
                        if (!root.LoopEnabled || root.LoopCount > 0 && CompletedLoopCount >= root.LoopCount)
                        {
                            var message = strings.Format(earlyEnd == null ? "ExecutorCompleted" : "ExecutorCompletedEarly",
                                CompletedLoopCount);
                            last = earlyEnd == null ? last.WithResult(MacroStepOutcome.Completed, message)
                                : earlyEnd.WithResult(MacroStepOutcome.RoundEnded,
                                    strings.Format("MacroExecutionContext", earlyEnd.MacroPath, message));
                            break;
                        }
                        output.ReleaseAll();
                        vision.Unlock();
                        if (root.LoopIntervalMs > 0) await Task.Delay(root.LoopIntervalMs, token);
                        stack[0] = Create(root);
                        earlyEnd = null;
                        continue;
                    }

                    var (index, action, args) = request.Value;
                    CurrentActionIndex = index;
                    last = new MacroExecutionEventArgs
                    {
                        RootMacroId = root.Id,
                        MacroName = MacroExecutionPlan.DisplayName(frame.Profile),
                        MacroPath = string.Join(" → ", stack.Select(item => MacroExecutionPlan.DisplayName(item.Profile))),
                        RoundNumber = CompletedLoopCount + 1,
                        ActionIndex = index, Action = action, Outcome = MacroStepOutcome.Started
                    };
                    DebugSession?.BeforeNode(action, frame.Fiber);
                    ActionStarted?.Invoke(this, last);
                    await WaitForResumeAsync(token);
                    if (action is ExecuteMacroAction transfer)
                    {
                        var target = plan.GetTarget(transfer);
                        if (transfer.Mode == MacroTransferMode.Call)
                        {
                            if (stack.Any(f => f.Profile.Id == target.Id))
                                throw new InvalidOperationException(strings.Format("MacroCallCycle", last.MacroPath));
                            frame.StartedCall = last;
                            stack.Add(Create(target));
                            continue;
                        }

                        output.ReleaseAll();
                        vision.Unlock();
                        stack.Clear();
                        stack.Add(Create(target));
                        _rootProfile = _currentProfile = root = target;
                        CompletedLoopCount = CurrentActionIndex = 0;
                        earlyEnd = null;
                        last = last.WithResult(MacroStepOutcome.Completed, transfer.GetDescription(), rootMacroId: target.Id);
                        OnActionExecuted(last);
                        await Task.Delay(10, token);
                        continue;
                    }

                    var result = await ExecuteNodeAsync(plan, frame, action, args, output, vision, clock, token);
                    token.ThrowIfCancellationRequested();
                    var outcome = result.Success ? MacroStepOutcome.Completed : MacroStepOutcome.Failed;
                    var detail = result.Message;
                    if (!result.Success && result.MatchResult is { } match &&
                        (match.IsOrdinaryMiss || match.FailureReason == MatchFailureReason.TargetChanged ||
                         action is FindImageAction && match.TimeoutKind == MatchTimeoutKind.WaitDeadline))
                    {
                        var behavior = action switch
                        {
                            FindImageAction image => image.NotFoundBehavior,
                            FindColorAction color => color.NotFoundBehavior,
                            _ => ImageNotFoundBehavior.Stop
                        };
                        if (behavior == ImageNotFoundBehavior.SkipStep)
                        {
                            outcome = MacroStepOutcome.Skipped;
                            detail = strings.Format("ExecutorStepSkippedReason", detail);
                        }
                        else if (behavior == ImageNotFoundBehavior.EndRound)
                        {
                            outcome = MacroStepOutcome.RoundEnded;
                            detail = strings.Format("ExecutorRoundEndedReason", detail);
                        }
                    }
                    last = last.WithResult(outcome, detail, result.MatchResult);
                    OnActionExecuted(last);
                    if (outcome == MacroStepOutcome.Failed)
                    {
                        var message = strings.Format("ExecutorStepFailed", last.ActionIndex + 1, detail);
                        last = last.WithResult(outcome, strings.Format("MacroExecutionContext", last.MacroPath, message));
                        break;
                    }
                    if (action is FlowAction { Kind: FlowKind.Stop }) break;
                    if (outcome == MacroStepOutcome.RoundEnded)
                    {
                        earlyEnd = last;
                        stack.RemoveRange(1, stack.Count - 1);
                        stack[0].StartedCall = null;
                        stack[0].Fiber.Done = true;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                last = last.WithResult(MacroStepOutcome.Failed, strings.GetString("ExecutorCancelled"));
            }
            catch (Exception ex)
            {
                var error = ex.Message;
                if (ex is MoonSharp.Interpreter.InterpreterException scriptError)
                {
                    error = scriptError.DecoratedMessage ?? error;
                    if (stack.Count > 0 && stack[^1].Fiber.Program.NodeForError(error) is int index)
                    {
                        last.ActionIndex = index;
                        last.Action = stack[^1].Fiber.Program.Nodes[index];
                    }
                }
                var message = strings.Format("ExecutorStepFailed", last.ActionIndex + 1, strings.Format("ExecutorError", error));
                last = last.WithResult(MacroStepOutcome.Failed, strings.Format("MacroExecutionContext", last.MacroPath, message));
            }
            finally
            {
                try { output.ReleaseAll(); }
                catch (Exception ex) { last = last.WithResult(MacroStepOutcome.Failed, ex.Message); }
            }
            Finish(last, token);
        }
        private async Task WaitForResumeAsync(CancellationToken cancellationToken)
        {
            while (_isPaused)
                await Task.Delay(100, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        private void Finish(MacroExecutionEventArgs result, CancellationToken cancellationToken)
        {
            MacroExecutionState finalState;
            bool cancelled;
            lock (_lockObject)
            {
                // Order the final transition with Stop/Pause. A stop accepted while
                // the last step finishes must still report a cancelled session.
                cancelled = cancellationToken.IsCancellationRequested;
                finalState = result.Success && !cancelled ? MacroExecutionState.Completed : MacroExecutionState.Stopped;
                State = finalState;
                _isPaused = false;
            }
            if (cancelled)
            {
                result = result.WithResult(MacroStepOutcome.Failed, LocalizationService.Current.GetString("ExecutorCancelled"));
                result.WasCancelled = true;
            }
            StateChanged?.Invoke(this, finalState);
            OnExecutionCompleted(result);
        }

        /// <summary>
        /// 执行单个动作
        /// </summary>
        private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteActionAsync(
            MacroAction action, Dictionary<string, Point> positions, CancellationToken cancellationToken)
        {
            try
            {
                switch (action)
                {
                    case FindImageAction findImageAction:
                        return await ExecuteFindImageActionAsync(findImageAction, cancellationToken);

                    case MouseClickAction mouseClickAction:
                        return await ExecuteMouseClickActionAsync(mouseClickAction, positions, cancellationToken);

                    case MouseScrollAction mouseScrollAction:
                        await _inputService.ScrollAsync(mouseScrollAction, cancellationToken);
                        return (true, mouseScrollAction.GetDescription(), null);

                    case KeyPressAction keyPressAction:
                        await _inputService.PressKeyAsync(keyPressAction, cancellationToken);
                        return (true, keyPressAction.GetDescription(), null);

                    default:
                        return (false, LocalizationService.Current.Format("ActionUnknownType", action.Type), null);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (false, LocalizationService.Current.Format("ExecutorActionError", ex.Message), null);
            }
        }

        /// <summary>
        /// 执行找图动作
        /// </summary>
        private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteFindImageActionAsync(FindImageAction action, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(action.ImagePath))
            {
                return (false, LocalizationService.Current.GetString("ExecutorEmptyImagePath"), null);
            }

            action = action.Clone();
            var matchResult = await _imageMatchService.WaitForImageAsync(
                action, cancellationToken, FindImageTimeoutMs, FindImageIntervalMs,
                verifyBeforeReturn: true);

            // FindImage 是同步 CPU 操作，停止请求可能发生在匹配过程中。
            // 匹配返回后必须再次检查，绝不能在已停止的情况下操作鼠标。
            cancellationToken.ThrowIfCancellationRequested();

            if (!matchResult.Found)
            {
                var strings = LocalizationService.Current;
                var reason = string.IsNullOrWhiteSpace(matchResult.ErrorMessage)
                    ? strings.GetMatchFailureText(matchResult.FailureReason)
                    : matchResult.ErrorMessage;
                if (matchResult.HasCandidate)
                {
                    if (matchResult.FailureReason == MatchFailureReason.BelowThreshold)
                        reason = strings.GetString("MatchBelowThreshold");
                    reason = strings.Format("ExecutorImageNotFound", reason, matchResult.Similarity);
                }
                return (false, reason, matchResult);
            }

            return await ExecuteMatchedPointActionAsync(action.Operation, matchResult, action.HoldDurationMs, cancellationToken);
        }

        private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteFindColorActionAsync(
            FindColorAction action, Dictionary<string, Point> positions, CancellationToken cancellationToken, MacroVision? vision = null)
        {
            var strings = LocalizationService.Current;
            var save = action.Operation == ColorOperation.SavePosition;
            // A later failed search for the same variable must invalidate its previous point.
            var name = save ? action.VariableName.Trim() : string.Empty;
            if (save) positions.Remove(name);

            var result = vision?.IsLocked == true ? await vision.SearchColorAsync(action, cancellationToken, !save)
                : await _colorSearchService.WaitForColorAsync(action, cancellationToken, verifyBeforeReturn: !save);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.Found)
            {
                var message = result.IsOrdinaryMiss ? strings.Format("ExecutorColorNotFound", action.TargetColor)
                    : string.IsNullOrWhiteSpace(result.ErrorMessage) ? strings.GetMatchFailureText(result.FailureReason)
                    : result.ErrorMessage;
                return (false, message, result);
            }
            if (save)
            {
                positions[name] = new Point(result.ClickX, result.ClickY);
                return (true, strings.Format("ExecutorPositionSaved", name, result.ClickX, result.ClickY), result);
            }
            return await ExecuteMatchedPointActionAsync(action.Operation.ToString(), result, action.HoldDurationMs, cancellationToken);
        }

        private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteMatchedPointActionAsync(
            string operation, MatchResult matchResult, int holdDurationMs, CancellationToken cancellationToken)
        {
            var clickX = matchResult.ClickX;
            var clickY = matchResult.ClickY;

            cancellationToken.ThrowIfCancellationRequested();

            switch (operation.ToLowerInvariant())
            {
                case "click":
                    cancellationToken.ThrowIfCancellationRequested();
                    await _inputService.ClickAsync(clickX, clickY, false, cancellationToken, holdDurationMs);
                    await Task.Delay(50, cancellationToken); // 短暂延迟确保点击生效
                    return (true, LocalizationService.Current.Format("ExecutorClicked", clickX, clickY), matchResult);

                case "rightclick":
                    cancellationToken.ThrowIfCancellationRequested();
                    await _inputService.ClickAsync(clickX, clickY, true, cancellationToken, holdDurationMs);
                    await Task.Delay(50, cancellationToken);
                    return (true, LocalizationService.Current.Format("ExecutorRightClicked", clickX, clickY), matchResult);

                case "moveto":
                    _inputService.MoveTo(clickX, clickY, cancellationToken);
                    return (true, LocalizationService.Current.Format("ExecutorMovedTo", clickX, clickY), matchResult);

                default:
                    return (false, LocalizationService.Current.Format("ExecutorUnknownOperation", operation), matchResult);
            }
        }

        /// <summary>
        /// 执行等待动作
        /// </summary>
        private static async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteWaitActionAsync(
            WaitAction action, IClickClock clock, CancellationToken cancellationToken)
        {
            if (action.WaitSeconds <= 0)
            {
                return (true, LocalizationService.Current.GetString("ExecutorZeroWait"), null);
            }

            // Keep fractional millisecond delays from converted recordings. Yield the
            // worker during long waits and only use the precise timer for the tail.
            var duration = action.WaitSeconds * 1000;
            var deadline = clock.Milliseconds + duration;
            if (duration > 32) await Task.Delay((int)duration - 16, cancellationToken);
            clock.WaitUntil(deadline, true, cancellationToken);
            return (true, LocalizationService.Current.Format("ExecutorWaited", action.WaitSeconds), null);
        }

        /// <summary>
        /// 执行鼠标点击位置动作
        /// </summary>
        private async Task<(bool Success, string Message, MatchResult? MatchResult)> ExecuteMouseClickActionAsync(
            MouseClickAction action, Dictionary<string, Point> positions, CancellationToken cancellationToken)
        {
            int x = action.X;
            int y = action.Y;
            if (action.PositionSource == ClickPositionSource.Variable)
            {
                if (!positions.TryGetValue(action.VariableName.Trim(), out var point))
                    return (false, LocalizationService.Current.Format("ExecutorPositionMissing", action.VariableName), null);
                x = point.X;
                y = point.Y;
            }

            cancellationToken.ThrowIfCancellationRequested();

            switch (action.Operation.ToLower())
            {
                case "click":
                    cancellationToken.ThrowIfCancellationRequested();
                    await _inputService.ClickAsync(x, y, false, cancellationToken, action.HoldDurationMs);
                    await Task.Delay(50, cancellationToken);
                    return (true, LocalizationService.Current.Format("ExecutorClicked", x, y), null);

                case "rightclick":
                    cancellationToken.ThrowIfCancellationRequested();
                    await _inputService.ClickAsync(x, y, true, cancellationToken, action.HoldDurationMs);
                    await Task.Delay(50, cancellationToken);
                    return (true, LocalizationService.Current.Format("ExecutorRightClicked", x, y), null);

                default:
                    return (false, LocalizationService.Current.Format("ExecutorUnknownOperation", action.Operation), null);
            }
        }

        /// <summary>
        /// 设置执行状态
        /// </summary>
        private void SetState(MacroExecutionState newState)
        {
            if (State != newState)
            {
                State = newState;
                StateChanged?.Invoke(this, newState);
                System.Diagnostics.Debug.WriteLine($"宏执行状态变更: {newState}");
            }
        }

        /// <summary>
        /// 触发动作执行完成事件
        /// </summary>
        protected virtual void OnActionExecuted(MacroExecutionEventArgs e)
        {
            ActionExecuted?.Invoke(this, e);
        }

        /// <summary>
        /// 触发宏执行完成事件
        /// </summary>
        protected virtual void OnExecutionCompleted(MacroExecutionEventArgs e)
        {
            ExecutionCompleted?.Invoke(this, e);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            lock (_lockObject)
            {
                if (_disposed)
                    return;

                _disposed = true;
            }

            Stop();

            // 清理事件订阅
            ActionStarted = null;
            ActionExecuted = null;
            ExecutionCompleted = null;
            StateChanged = null;

            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }
}
