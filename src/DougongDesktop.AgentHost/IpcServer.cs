using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using DougongDesktop.Framework;
using DougongDesktop.Ipc;

namespace DougongDesktop.AgentHost;

/// <summary>
/// IPC 服务端：接受一条 UI 连接，处理命令，推送事件。
/// </summary>
/// <remarks>
/// 第一版只允许**一条**控制连接。理由与 SDK 的宿主契约一致：
/// 同一会话只允许一个可写控制者，否则两个窗口会互相覆盖。
/// 第二条连接连上来时明确拒绝，而不是让它以为成功了。
/// </remarks>
public sealed class IpcServer : IAsyncDisposable
{
    private readonly SessionComposer _composer;
    private readonly DshMarketService _dshMarket = new();
    private readonly DshPluginManager _dshPlugins = new();
    private readonly DshSidecarBridge _dshSidecar;
    private Task? _dshStartupReloadTask;
    private readonly ConcurrentDictionary<string, SessionRuntime> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ApprovalResponse>> _pendingApprovals =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<UserQuestionResponse>> _pendingQuestions =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly string _workspace;
    private long _statusSequence;

    private IpcConnection? _client;

    private EngineOptions _options;

    /// <summary>
    /// 权限预设。**全进程只此一份**。
    /// </summary>
    /// <remarks>
    /// <b>唯一准则（SDK 侧 0.1.20 明确要求）：同一个变量既给引擎也给协议层。</b>
    /// 建两份的后果是"界面切了、引擎没变"——那正是假控件。
    /// 所以这里是 readonly 字段，不是每次请求时 new。
    /// </remarks>
    private readonly PermissionPresets _presets;

    /// <summary>
    /// 子 agent 注册表。**全进程只此一份**，理由同上。
    /// </summary>
    /// <remarks>
    /// 建两份会让 <c>subagent/list</c> 永远返回空，而额度照样在烧——
    /// SDK 侧把这列为"唯一失败模式"。
    /// </remarks>
    private readonly SubagentRegistry _subagents;
    private readonly CotTranslationService _cotTranslator = new();
    private readonly VoiceInputService _voiceInput = new();
    private readonly ComputerUseService _computerUse = new();

    public IpcServer(SessionComposer composer, EngineOptions options, string workspace)
    {
        _composer = composer;
        _composer.AttachHandoffSourceLookup(id => _sessions.GetValueOrDefault(id));
        _options = options;
        _workspace = workspace;
        _dshSidecar = new DshSidecarBridge(_dshPlugins, workspace, shellHandler: ExecuteDshPluginShellAsync);
        _composer.AttachDshSidecar(_dshSidecar);
        _composer.AttachDshPluginServices(_dshPlugins, _dshMarket);
        _composer.AttachComputerUseService(_computerUse);
        _composer.AttachAgentPresetChangedCallback(() => _ = NotifyAgentPresetsChangedAsync());
        _composer.AttachNativePluginsChangedCallback(() => _ = NotifyNativePluginsChangedAsync());
        _subagents = SubagentProjection.CreateRegistry(
            maxDepth: options.SubagentMaxDepth,
            maxConcurrent: options.SubagentMaxConcurrency);

        // 从环境变量读初始档位；读不到用交互式（最安全的那档）。
        _presets = PermissionProjection.CreatePresets(ResolveInitialPolicy());

        // 子 agent 生命周期推送：Started + Completed 都推 subagent/updated，
        // 中间的工具轮数变化不推（那是过程，不该漏回主侧）。
        //
        // **回调在注册表的锁内执行，不能同步等待注册表**（SDK 明确警告会死锁）。
        // 所以这里只做一件事：把推送异步投递出去。
        _subagents.Started += handle => PushSubagentUpdate(handle);
        _subagents.Completed += handle => PushSubagentUpdate(handle);
    }

    /// <summary>按环境变量决定初始权限档位。</summary>
    /// <remarks>
    /// <c>DOUGONG_APPROVAL_POLICY=... </c> 取 <see cref="ApprovalPolicy"/> 的成员名。
    /// 认不出就用默认（交互式）——**不猜**：猜错会静默放宽或收紧审批。
    /// </remarks>
    private static ApprovalPolicy ResolveInitialPolicy()
    {
        var raw = Environment.GetEnvironmentVariable("DOUGONG_APPROVAL_POLICY");
        if (string.IsNullOrWhiteSpace(raw)) return ApprovalPolicy.AskOnRisk;

        if (Enum.TryParse<ApprovalPolicy>(raw, ignoreCase: true, out var parsed)) return parsed;

        Console.Error.WriteLine(
            $"[host] DOUGONG_APPROVAL_POLICY={raw} 认不出，用默认 {ApprovalPolicy.AskOnRisk}。" +
            $"可选值：{string.Join(" / ", Enum.GetNames<ApprovalPolicy>())}");
        return ApprovalPolicy.AskOnRisk;
    }

    public async Task RunAsync(int port, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(backlog: 1);

        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        EndpointFile.Write(endpoint.Port);

        Console.Error.WriteLine($"[host] 监听 127.0.0.1:{endpoint.Port}，工作区={_workspace}");

        // 恢复上次持久化保存的权限预设（若未显式设置 DOUGONG_APPROVAL_POLICY 环境变量）
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_APPROVAL_POLICY")))
        {
            var savedPreset = ProviderConfigStore.Load()?.PermissionPresetKey;
            if (!string.IsNullOrWhiteSpace(savedPreset))
            {
                try
                {
                    await PermissionProjection.SwitchAsync(_presets, savedPreset, cancellationToken)
                        .ConfigureAwait(false);
                    Console.Error.WriteLine($"[host] 已恢复权限预设：{_presets.CurrentKey}");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[host] 恢复权限预设 {savedPreset} 失败：{ex.Message}");
                }
            }
        }

        try
        {
            await PushStatusAsync(EngineState.Ready, null).ConfigureAwait(false);

            // 启动后台定时任务调度循环（每 30 秒检查到期任务并自动执行）
            using var schedulerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _ = RunScheduledTaskLoopAsync(schedulerCts.Token);
            // 按需加载已启用的 DSH Bundle（无启用项时零额外进程开销）
            _dshStartupReloadTask = _dshSidecar.ReloadAsync(cancellationToken);

            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient tcp;
                try
                {
                    tcp = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // 只允许一条控制连接。第二条拒绝并说明原因。
                if (!await _connectionGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                {
                    Console.Error.WriteLine("[host] 拒绝第二条连接：同一会话只允许一个控制者。");
                    await using (var rejected = IpcConnection.FromStream(tcp.GetStream()))
                    {
                        await rejected.SendAsync(new EngineStatusEvent
                        {
                            Sequence = Interlocked.Increment(ref _statusSequence),
                            State = EngineState.Failed,
                            Detail = "已有一个控制连接，第二个连接被拒绝。",
                        }, CancellationToken.None).ConfigureAwait(false);
                    }
                    tcp.Dispose();
                    continue;
                }

                var connection = IpcConnection.FromStream(tcp.GetStream());
                _client = connection;

                try
                {
                    await connection.ReadLoopAsync(
                        json => HandleAsync(json, connection, cancellationToken),
                        (line, ex) => Console.Error.WriteLine(
                            $"[host] 跳过无法解析的行（{ex.Message}）：{Truncate(line)}"),
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Console.Error.WriteLine("[host] 客户端断开。");
                    _client = null;
                    await connection.DisposeAsync().ConfigureAwait(false);
                    tcp.Dispose();
                    _connectionGate.Release();

                    // 客户端走了：所有等待中的审批与提问立即结案，
                    // 不让它们挂到超时才失败或泄漏挂起任务。
                    foreach (var key in _pendingApprovals.Keys.ToArray())
                    {
                        if (_pendingApprovals.TryRemove(key, out var pendingApproval))
                        {
                            pendingApproval.TrySetResult(
                                new ApprovalResponse(key, ApprovalDecision.Deny, "客户端已断开。"));
                        }
                    }

                    foreach (var key in _pendingQuestions.Keys.ToArray())
                    {
                        if (_pendingQuestions.TryRemove(key, out var pendingQuestion))
                        {
                            pendingQuestion.TrySetResult(
                                new UserQuestionResponse(
                                    key,
                                    [],
                                    Cancelled: true,
                                    CancelReason: "客户端已断开。"));
                        }
                    }
                }
            }
        }
        finally
        {
            listener.Stop();
            EndpointFile.Delete();
        }
    }

    private async Task HandleAsync(
        JsonElement json, IpcConnection connection, CancellationToken cancellationToken)
    {
        ClientCommand? command;
        try
        {
            command = IpcSerializer.ReadCommand(json);
        }
        catch (JsonException ex)
        {
            await SendErrorAsync(connection, $"无法解析命令：{ex.Message}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        catch (NotSupportedException ex)
        {
            // **缺多态判别器时 SDK 抛的是 NotSupportedException，不是 JsonException。**
            // 只捕 JsonException 会让"客户端发来一条没 method 字段的消息"
            // 直接杀掉整个引擎进程——实测踩到：探针按具体类型序列化，
            // 服务端报 "must specify a type discriminator" 后进程退出，
            // 之后所有客户端都连不上。
            //
            // 这类输入是**客户端的问题**，不该升级成引擎致命错误。
            await SendErrorAsync(
                connection,
                $"命令缺少类型判别器（method）：{ex.Message}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (command is null)
        {
            await SendErrorAsync(connection, "命令为空。", cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            switch (command)
            {
                case ListSessionsCommand listCmd:
                    var activeSummaries = _sessions.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value.Summary(),
                        StringComparer.Ordinal);
                    var allSessions = await SessionIndexStore.ListAllAsync(
                        _options.SessionDirectory,
                        _workspace,
                        activeSummaries,
                        cancellationToken).ConfigureAwait(false);
                    await connection.SendAsync(new SessionListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = listCmd.RequestId,
                        Sessions = allSessions,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case CreateSessionCommand create:
                    await CreateSessionAsync(create, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case OpenSessionCommand open:
                    await OpenSessionAsync(open, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case RenameSessionCommand rename:
                    await RenameSessionAsync(rename, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case DeleteSessionCommand del:
                    await DeleteSessionAsync(del, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case BranchMessageCommand point:
                    if (!_sessions.TryGetValue(point.SessionId, out var sourceRuntime))
                    {
                        await SendErrorAsync(connection, "请重新打开源会话后分叉。", cancellationToken,
                            requestId: point.RequestId, reason: CommandFailureReason.Invalid, failedMethod: "session/branch-message");
                        break;
                    }
                    var boundary = await sourceRuntime.ResolveBranchAsync(point, cancellationToken).ConfigureAwait(false);
                    await BranchSessionAsync(new BranchSessionCommand { SessionId = point.SessionId, RequestId = point.RequestId },
                        connection, cancellationToken, boundary).ConfigureAwait(false);
                    break;

                case BranchSessionCommand branch:
                    await BranchSessionAsync(branch, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ImportSessionsCommand importSessions:
                    await HandleImportSessionsAsync(importSessions, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case ExportSessionLogCommand exportLog:
                    await HandleExportSessionLogAsync(exportLog, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case SearchSessionsCommand searchSessions:
                    await HandleSearchSessionsAsync(searchSessions, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case CompactSessionCommand compactCmd:
                    await HandleCompactSessionAsync(compactCmd, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case TranslateTextCommand translateCmd:
                    await HandleTranslateTextAsync(translateCmd, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case GetVoiceStatusCommand getVoiceCmd:
                    await connection.SendAsync(
                        _voiceInput.BuildStatusSnapshot(NextStatusSequence(), getVoiceCmd.RequestId),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case UpdateVoiceConfigCommand updateVoiceCmd:
                    await connection.SendAsync(
                        _voiceInput.UpdateConfig(updateVoiceCmd, NextStatusSequence()),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case PrepareVoiceModelCommand prepareVoiceCmd:
                    _ = Task.Run(async () =>
                    {
                        var finalStatus = await _voiceInput.PrepareSenseVoiceAsync(
                            prepareVoiceCmd.ModelOrigin,
                            NextStatusSequence,
                            prog => connection.SendAsync(prog, CancellationToken.None),
                            prepareVoiceCmd.RequestId,
                            CancellationToken.None).ConfigureAwait(false);
                        await connection.SendAsync(finalStatus, CancellationToken.None).ConfigureAwait(false);
                    }, CancellationToken.None);
                    break;

                case CancelVoicePrepareCommand cancelVoiceCmd:
                    _voiceInput.CancelPrepare();
                    await connection.SendAsync(
                        _voiceInput.BuildStatusSnapshot(NextStatusSequence(), cancelVoiceCmd.RequestId),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case TranscribeVoiceCommand transcribeVoiceCmd:
                    await HandleTranscribeVoiceAsync(transcribeVoiceCmd, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case GetCuaStatusCommand getCuaCmd:
                    await connection.SendAsync(
                        await _computerUse.GetStatusAsync(NextStatusSequence(), getCuaCmd.RequestId, cancellationToken, getCuaCmd.IncludeRunningApps).ConfigureAwait(false),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case OpenCuaPrivacySettingsCommand openCuaCmd:
                    await connection.SendAsync(
                        await _computerUse.OpenPrivacySettingsAsync(openCuaCmd.Pane, NextStatusSequence(), openCuaCmd.RequestId, cancellationToken).ConfigureAwait(false),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case SetCuaAppAuthorizationCommand setCuaAuthCmd:
                    ArgumentException.ThrowIfNullOrWhiteSpace(setCuaAuthCmd.BundleId);
                    if (setCuaAuthCmd.Authorized)
                    {
                        if (!OperatingSystem.IsMacOS())
                            throw new PlatformNotSupportedException("电脑操作仅支持 macOS。");
                        if (ComputerUseService.IsBlockedBundleId(setCuaAuthCmd.BundleId))
                            throw new InvalidOperationException("此应用受保护，无法授权。");
                        _computerUse.GrantAppAuthorization(null, setCuaAuthCmd.BundleId, setCuaAuthCmd.AppName, persistent: true);
                    }
                    else
                        _computerUse.RevokeAppAuthorization(setCuaAuthCmd.BundleId);
                    await connection.SendAsync(
                        await _computerUse.GetStatusAsync(NextStatusSequence(), setCuaAuthCmd.RequestId, cancellationToken).ConfigureAwait(false),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case GetHarnessOverviewCommand getHarness:
                    {
                        var overview = _composer.HarnessMonitor is { } harnessMonitor
                            ? await harnessMonitor.GetOverviewAsync(NextStatusSequence(), getHarness.RequestId, ct: cancellationToken).ConfigureAwait(false)
                            : new HarnessOverviewEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = getHarness.RequestId,
                                Enabled = false,
                                State = "disabled",
                                Error = "Auto Harness 监控未启用（可能设置了 DOUGONG_HARNESS_CAPTURE=0）。",
                            };
                        await connection.SendAsync(overview, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ReviewHarnessCommand reviewHarness:
                    {
                        var overview = _composer.HarnessMonitor is { } harnessMonitor
                            ? await harnessMonitor.ReviewAsync(NextStatusSequence(), reviewHarness, cancellationToken).ConfigureAwait(false)
                            : new HarnessOverviewEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = reviewHarness.RequestId,
                                Enabled = false,
                                State = "disabled",
                                Error = "Auto Harness 监控未启用，无法执行审阅操作。",
                            };
                        await connection.SendAsync(overview, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case SubmitFeedbackCommand feedback:
                    // 反馈只落本地诊断与伴生 .feedback 文件，不进模型历史、不改变会话状态。
                    // 它是产品改进数据，不是 agent 运行的一部分。
                    Console.Error.WriteLine(
                        $"[host] 反馈：{feedback.ItemId} → {feedback.Rating}" +
                        (feedback.Reason is { Length: > 0 } ? $"（{feedback.Reason}）" : ""));
                    if (_composer.HarnessMonitor is { } monitor)
                    {
                        var feedbackSessionId = feedback.SessionId;
                        if (string.IsNullOrWhiteSpace(feedbackSessionId)
                            && feedback.ItemId.StartsWith("session:", StringComparison.Ordinal))
                            feedbackSessionId = feedback.ItemId["session:".Length..];
                        if (string.IsNullOrWhiteSpace(feedbackSessionId) && _sessions.Count == 1)
                            feedbackSessionId = _sessions.Keys.FirstOrDefault();
                        SessionRuntime? liveRuntime = null;
                        if (!string.IsNullOrWhiteSpace(feedbackSessionId))
                            _sessions.TryGetValue(feedbackSessionId, out liveRuntime);
                        await monitor.RecordFeedbackAsync(
                            feedbackSessionId, feedback.ItemId, feedback.Rating, feedback.Reason,
                            liveRuntime, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ListModelsCommand listModels:
                    await connection.SendAsync(BuildModelsEvent() with { RequestId = listModels.RequestId }, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case GetProviderConfigCommand getProvider:
                    await connection.SendAsync(
                        BuildProviderConfigEvent(getProvider.RequestId, saved: false, error: null),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case UpdateProviderConfigCommand updateProvider:
                    await HandleUpdateProviderConfigAsync(updateProvider, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case DeleteProviderProfileCommand deleteProvider:
                    await HandleDeleteProviderProfileAsync(deleteProvider, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case FetchProviderModelsCommand fetchModels:
                    await HandleFetchProviderModelsAsync(fetchModels, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case ListAgentPresetsCommand listPresets:
                    {
                        var (presets, activeId) = AgentPresetStore.Load();
                        await connection.SendAsync(new AgentPresetsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listPresets.RequestId,
                            Presets = presets,
                            ActivePresetId = activeId,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case SaveAgentPresetCommand savePreset:
                    await HandleSaveAgentPresetAsync(savePreset, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case DeleteAgentPresetCommand deletePreset:
                    {
                        var (presets, activeId) = AgentPresetStore.DeleteCustom(deletePreset.Id);
                        await connection.SendAsync(new AgentPresetsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = deletePreset.RequestId,
                            Presets = presets,
                            ActivePresetId = activeId,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ActivateAgentPresetCommand activatePreset:
                    await HandleActivateAgentPresetAsync(activatePreset, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ListDirectoryCommand list:
                    await ListDirectoryAsync(list, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ReadFileCommand readFile:
                    await ReadFileAsync(readFile, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case WriteFileCommand writeFile:
                    await WriteFileAsync(writeFile, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ListPermissionPresetsCommand presets:
                    await connection.SendAsync(new PermissionPresetListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = presets.RequestId,
                        SessionId = presets.SessionId,
                        State = PermissionProjection.ToProtocol(_presets, presets.SessionId),
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case SwitchPermissionPresetCommand sw:
                    await SwitchPermissionAsync(sw, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case ListSubagentsCommand listAgents:
                    await connection.SendAsync(new SubagentsListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = listAgents.RequestId,
                        SessionId = listAgents.SessionId,
                        // 直接读注册表的当前快照。它与工具用的是**同一个实例**，
                        // 所以这里看到的就是引擎实际在跑的那些。
                        Agents = [.. _subagents.Active().Select(SubagentProjection.ToProtocol)],
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case TakeSubagentResultCommand takeResult:
                    await TakeSubagentResultAsync(takeResult, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case CancelSubagentCommand cancelAgent:
                    await CancelSubagentAsync(cancelAgent, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case WatchPermissionPresetsCommand watch:
                    // **单窗口阶段不订阅**：自己切自己收响应就够，再推一帧是多余的。
                    // Dock 浮动窗启用后再打开。这里如实记录，不假装支持也不假装拒绝。
                    Console.Error.WriteLine(
                        $"[host] permission/watch enabled={watch.Enabled}（当前实现不广播）");
                    await connection.SendAsync(new PermissionPresetListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = watch.RequestId,
                        SessionId = watch.SessionId,
                        State = PermissionProjection.ToProtocol(_presets, watch.SessionId),
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case ResyncCommand resync:
                    // 重同步就是"再开一次会话"：回一份带当前序号的全量快照。
                    // 复用 OpenSessionAsync 而不是另写一份，避免两条路径的快照
                    // 字段不一致——那种不一致只有在丢事件后才会暴露。
                    if (resync.SessionId is { Length: > 0 } resyncId)
                    {
                        await OpenSessionAsync(
                            new OpenSessionCommand { RequestId = resync.RequestId, SessionId = resyncId },
                            connection, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // 还没打开会话：回一个基准序号，客户端据此继续判定缺口。
                        await connection.SendAsync(new EngineStatusEvent
                        {
                            Sequence = NextStatusSequence(),
                            State = EngineState.Ready,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case StartTurnCommand start:
                    await StartTurnAsync(start, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case CancelTurnCommand cancel:
                    if (_sessions.TryGetValue(cancel.SessionId, out var toCancel))
                    {
                        toCancel.Cancel();
                    }
                    break;

                case RespondApprovalCommand respond:
                    if (_pendingApprovals.TryRemove(respond.Response.RequestId, out var pending))
                    {
                        pending.TrySetResult(respond.Response);
                    }
                    else
                    {
                        // 重复答复或已过期的答复：不产生第二次授权。
                        Console.Error.WriteLine(
                            $"[host] 忽略未知或重复的审批答复：{respond.Response.RequestId}");
                    }
                    break;

                case RespondUserQuestionCommand answer:
                    if (_pendingQuestions.TryRemove(answer.Response.RequestId, out var pendingQuestion))
                    {
                        pendingQuestion.TrySetResult(answer.Response);
                    }
                    else
                    {
                        Console.Error.WriteLine(
                            $"[host] 忽略未知或重复的用户提问答复：{answer.Response.RequestId}");
                    }
                    break;

                case UpdateGoalCommand goalCmd:
                    if (await EnsureSessionLoadedAsync(goalCmd.SessionId, connection, cancellationToken)
                            .ConfigureAwait(false) is { } goalSession)
                    {
                        var (goalSnap, err) = goalSession.ApplyGoalCommand(goalCmd);
                        await connection.SendAsync(new GoalUpdatedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = goalCmd.RequestId,
                            SessionId = goalCmd.SessionId,
                            Goal = goalSnap,
                            Error = err,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await connection.SendAsync(new GoalUpdatedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = goalCmd.RequestId,
                            SessionId = goalCmd.SessionId,
                            Goal = null,
                            Error = $"会话不存在：{goalCmd.SessionId}",
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ListJobsCommand listJobs:
                    if (await EnsureSessionLoadedAsync(listJobs.SessionId, connection, cancellationToken)
                            .ConfigureAwait(false) is { } listJobsSession)
                    {
                        await connection.SendAsync(new JobsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listJobs.RequestId,
                            SessionId = listJobs.SessionId,
                            Jobs = listJobsSession.ListJobs(),
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await connection.SendAsync(new JobsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listJobs.RequestId,
                            SessionId = listJobs.SessionId,
                            Jobs = [],
                            Error = $"会话不存在：{listJobs.SessionId}",
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ReadJobOutputCommand readJob:
                    if (await EnsureSessionLoadedAsync(readJob.SessionId, connection, cancellationToken)
                            .ConfigureAwait(false) is { } readJobSession)
                    {
                        var (jobInfo, delta) = readJobSession.ReadJobOutput(readJob.JobId, readJob.Cursor);
                        await connection.SendAsync(new JobOutputEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = readJob.RequestId,
                            SessionId = readJob.SessionId,
                            Job = jobInfo,
                            OutputDelta = delta,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await SendErrorAsync(connection, $"会话不存在：{readJob.SessionId}", cancellationToken,
                            requestId: readJob.RequestId, reason: CommandFailureReason.Invalid,
                            failedMethod: "job/read").ConfigureAwait(false);
                    }
                    break;

                case StopJobCommand stopJob:
                    if (await EnsureSessionLoadedAsync(stopJob.SessionId, connection, cancellationToken)
                            .ConfigureAwait(false) is { } stopJobSession)
                    {
                        stopJobSession.StopJob(stopJob.JobId);
                        await connection.SendAsync(new JobsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = stopJob.RequestId,
                            SessionId = stopJob.SessionId,
                            Jobs = stopJobSession.ListJobs(),
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await SendErrorAsync(connection, $"会话不存在：{stopJob.SessionId}", cancellationToken,
                            requestId: stopJob.RequestId, reason: CommandFailureReason.Invalid,
                            failedMethod: "job/stop").ConfigureAwait(false);
                    }
                    break;

                case ListSkillsCommand listSkills:
                    try
                    {
                        if (_composer.NativeAgentExtensions.EnsureFresh())
                            await EvictIdleSessionsAsync().ConfigureAwait(false);
                        var ws = !string.IsNullOrWhiteSpace(listSkills.Workspace) && Directory.Exists(listSkills.Workspace)
                            ? listSkills.Workspace
                            : _workspace;
                        var skills = SessionComposer.DiscoverSkills(ws, _dshSidecar, _composer.NativeAgentExtensions);
                        await connection.SendAsync(new SkillsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listSkills.RequestId,
                            Skills = skills,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await connection.SendAsync(new SkillsListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listSkills.RequestId,
                            Skills = [],
                            Error = ex.Message,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case TaskContextCommand contextCommand:
                    try
                    {
                        var contextSession = await EnsureSessionLoadedAsync(contextCommand.SessionId, connection, cancellationToken).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("请先打开当前会话。");
                        if (contextSession.IsRunning) throw new InvalidOperationException("请等待当前回合结束后再调整上下文。");
                        var contextResult = await (contextSession.TaskContext ?? throw new InvalidOperationException("当前引擎不支持自动上下文。"))
                            .ConfigureAsync(contextCommand, cancellationToken).ConfigureAwait(false);
                        PersistContextPolicy(contextSession);
                        await connection.SendAsync(contextResult with { Sequence = NextStatusSequence() }, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        var unchangedPolicy = _sessions.TryGetValue(contextCommand.SessionId, out var contextOwner)
                            && contextOwner.Workspace == contextCommand.Workspace ? contextOwner.TaskContext?.Policy : null;
                        await connection.SendAsync(new TaskContextEvent { Sequence = NextStatusSequence(), RequestId = contextCommand.RequestId,
                            SessionId = contextCommand.SessionId, Workspace = contextCommand.Workspace, State = "failed", ConfigurationApplied = false,
                            Handoffs = unchangedPolicy?.Handoffs ?? [], ExcludedKeys = unchangedPolicy?.ExcludedKeys ?? [],
                            MaxChars = unchangedPolicy?.MaxChars ?? 8000, Error = "配置未应用：" + ex.Message }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case TaskHandoffCommand handoff:
                    await HandleTaskHandoffAsync(handoff, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ProjectMemoryCommand projectMemory:
                    var projectResult = await _composer.ExecuteProjectMemoryAsync(projectMemory, cancellationToken).ConfigureAwait(false);
                    await connection.SendAsync(projectResult with { Sequence = NextStatusSequence() }, cancellationToken).ConfigureAwait(false);
                    break;

                case ListMemoriesCommand listMem:
                    await HandleListMemoriesAsync(listMem, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case SaveMemoryCommand saveMem:
                    await HandleSaveMemoryAsync(saveMem, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case DeleteMemoryCommand delMem:
                    await HandleDeleteMemoryAsync(delMem, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ListMcpServersCommand listMcp:
                    await connection.SendAsync(new McpServersListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = listMcp.RequestId,
                        Servers = McpServerConfigStore.Load(),
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case SaveMcpServerCommand saveMcp:
                    await HandleSaveMcpServerAsync(saveMcp, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case DeleteMcpServerCommand delMcp:
                    await HandleDeleteMcpServerAsync(delMcp, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ListScheduledTasksCommand listTasks:
                    await connection.SendAsync(new ScheduledTasksListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = listTasks.RequestId,
                        Tasks = ScheduledTaskStore.Load(),
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case SaveScheduledTaskCommand saveTask:
                    await HandleSaveScheduledTaskAsync(saveTask, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case DeleteScheduledTaskCommand delTask:
                    await HandleDeleteScheduledTaskAsync(delTask, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case RunScheduledTaskCommand runTask:
                    await HandleRunScheduledTaskAsync(runTask, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case GetBuiltInPluginsConfigCommand getBuiltInPlugins:
                    await connection.SendAsync(new BuiltInPluginsConfigEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = getBuiltInPlugins.RequestId,
                        Config = BuiltInPluginsConfigStore.ToSnapshot(BuiltInPluginsConfigStore.Current),
                        Saved = false,
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case UpdateBuiltInPluginsConfigCommand updateBuiltInPlugins:
                    await HandleUpdateBuiltInPluginsConfigAsync(updateBuiltInPlugins, connection, cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case ListDshMarketIndexesCommand listMarketIdx:
                    await connection.SendAsync(new DshMarketIndexesListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = listMarketIdx.RequestId,
                        Indexes = _dshMarket.ListIndexes(listMarketIdx.Language),
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case SetDshMarketIndexesCommand setMarketIdx:
                    {
                        var (indexes, setErr) = _dshMarket.SetConfiguredUrls(setMarketIdx.Urls, setMarketIdx.Language);
                        await connection.SendAsync(new DshMarketIndexesListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = setMarketIdx.RequestId,
                            Indexes = indexes,
                            Error = setErr,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case SearchDshMarketCommand searchMarket:
                    {
                        var res = await _dshMarket.SearchAsync(
                            searchMarket,
                            installLookup: _dshPlugins.LookupInstalled,
                            isExempt: _dshPlugins.IsVersionExempt,
                            sequence: NextStatusSequence(),
                            ct: cancellationToken).ConfigureAwait(false);
                        await connection.SendAsync(res, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ReadDshMarketDetailCommand readMarketDetail:
                    {
                        var detail = await _dshMarket.ReadDetailAsync(
                            readMarketDetail,
                            sequence: NextStatusSequence(),
                            ct: cancellationToken).ConfigureAwait(false);
                        await connection.SendAsync(detail, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ListDshBundlesCommand listDshBundles:
                    {
                        if (_dshStartupReloadTask is { IsCompleted: false } startupTask)
                        {
                            try { await startupTask.WaitAsync(cancellationToken).ConfigureAwait(false); }
                            catch { }
                        }
                        var env = await _dshPlugins.ProbeEnvironmentAsync(cancellationToken).ConfigureAwait(false);
                        await connection.SendAsync(new DshBundlesListedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = listDshBundles.RequestId,
                            Bundles = _dshPlugins.ListBundles(listDshBundles.Language),
                            Environment = env,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case InvokeDshRouteCommand invokeRoute:
                    {
                        try
                        {
                            object? bodyObj = null;
                            if (!string.IsNullOrWhiteSpace(invokeRoute.BodyJson))
                            {
                                using var doc = JsonDocument.Parse(invokeRoute.BodyJson);
                                bodyObj = doc.RootElement.Clone();
                            }
                            var res = await _dshSidecar.InvokeRouteAsync(
                                invokeRoute.RoutePath,
                                bodyObj,
                                invokeRoute.HttpMethod,
                                cancellationToken).ConfigureAwait(false);
                            var status = res.TryGetProperty("status", out var st) && st.TryGetInt32(out var code) ? code : 200;
                            var ok = res.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                            var bodyJson = res.TryGetProperty("body", out var bodyEl) ? bodyEl.GetRawText() : null;
                            await connection.SendAsync(new DshRouteResponseEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = invokeRoute.RequestId,
                                RoutePath = invokeRoute.RoutePath,
                                Status = status,
                                Ok = ok,
                                BodyJson = bodyJson,
                            }, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            await connection.SendAsync(new DshRouteResponseEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = invokeRoute.RequestId,
                                RoutePath = invokeRoute.RoutePath,
                                Status = 500,
                                Ok = false,
                                Error = ex.Message,
                            }, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    break;

                case CheckDshBundleVersionsCommand checkVersions:
                    // 后台并行执行 npm 版本查询，避免阻塞 IPC 主读循环
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var evt = await _dshPlugins.CheckBundleVersionsAsync(
                                checkVersions.PackageName,
                                NextStatusSequence(),
                                checkVersions.RequestId,
                                CancellationToken.None).ConfigureAwait(false);
                            await connection.SendAsync(evt, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            await connection.SendAsync(new DshBundleVersionsEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = checkVersions.RequestId,
                                PackageName = checkVersions.PackageName,
                                CheckedAt = DateTimeOffset.Now,
                                NewerVersions = [],
                                Error = ex.Message,
                            }, CancellationToken.None).ConfigureAwait(false);
                        }
                    }, CancellationToken.None);
                    break;

                case InspectDshBundleCommand inspectDsh:
                    {
                        DshBundleInspection info;
                        try
                        {
                            info = await _dshPlugins.InspectAsync(
                                inspectDsh.Spec, inspectDsh.Registry, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            info = new DshBundleInspection(
                                Spec: inspectDsh.Spec,
                                SpecKind: "unknown",
                                Name: null,
                                Version: null,
                                Description: null,
                                IsBundle: false,
                                Registry: inspectDsh.Registry,
                                Compatible: false,
                                EnginesDsh: null,
                                Problem: "inspect-failed",
                                Diagnostic: ex.Message);
                        }
                        await connection.SendAsync(new DshBundleInspectedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = inspectDsh.RequestId,
                            Inspection = info,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case InstallDshBundleCommand installDsh:
                    // 后台执行，避免阻塞 IPC 读循环（否则 CancelDshInstallCommand 收不到）
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var changed = await _dshPlugins.InstallAsync(
                                installDsh,
                                progress => _ = connection.SendAsync(progress, CancellationToken.None),
                                NextStatusSequence,
                                CancellationToken.None).ConfigureAwait(false);
                            if (changed.Changed)
                                await ReloadDshSidecarAndRefreshIdleSessionsAsync(connection, CancellationToken.None, restartSidecar: true).ConfigureAwait(false);
                            var env = await _dshPlugins.ProbeEnvironmentAsync(CancellationToken.None).ConfigureAwait(false);
                            await connection.SendAsync(changed with { Bundles = _dshPlugins.ListBundles(), Environment = env }, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            await connection.SendAsync(new DshBundleChangedEvent
                            {
                                Sequence = NextStatusSequence(),
                                RequestId = installDsh.RequestId,
                                Stage = installDsh.IsUpdate ? "update" : "install",
                                Target = installDsh.Spec,
                                Changed = false,
                                Application = "failed",
                                ErrorCode = "operation-error",
                                Error = ex.Message,
                            }, CancellationToken.None).ConfigureAwait(false);
                        }
                    }, CancellationToken.None);
                    break;

                case CancelDshInstallCommand cancelDshInstall:
                    {
                        var cancelled = _dshPlugins.CancelInstall(cancelDshInstall.TargetRequestId);
                        await connection.SendAsync(new DshBundleChangedEvent
                        {
                            Sequence = NextStatusSequence(),
                            RequestId = cancelDshInstall.RequestId,
                            Stage = "install",
                            Target = cancelDshInstall.TargetRequestId,
                            Changed = false,
                            Application = cancelled ? "cancelled" : "failed",
                            ErrorCode = cancelled ? "cancelled" : "not-running",
                            Error = cancelled ? "正在取消安装…" : "未找到进行中的安装任务。",
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                case ToggleDshBundleCommand toggleDsh:
                    {
                        var changed = await _dshPlugins.ToggleBundleAsync(toggleDsh, NextStatusSequence, cancellationToken)
                            .ConfigureAwait(false);
                        if (changed.Changed)
                            await ReloadDshSidecarAndRefreshIdleSessionsAsync(connection, cancellationToken).ConfigureAwait(false);
                        var env = await _dshPlugins.ProbeEnvironmentAsync(cancellationToken).ConfigureAwait(false);
                        await connection.SendAsync(changed with { Bundles = _dshPlugins.ListBundles(), Environment = env }, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    break;

                case RemoveDshBundleCommand removeDsh:
                    {
                        var changed = await _dshPlugins.RemoveBundleAsync(removeDsh, NextStatusSequence, cancellationToken)
                            .ConfigureAwait(false);
                        if (changed.Changed)
                            await ReloadDshSidecarAndRefreshIdleSessionsAsync(connection, cancellationToken, restartSidecar: true).ConfigureAwait(false);
                        var env = await _dshPlugins.ProbeEnvironmentAsync(cancellationToken).ConfigureAwait(false);
                        await connection.SendAsync(changed with { Bundles = _dshPlugins.ListBundles(), Environment = env }, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    break;

                case SetDshVersionExemptionCommand exemptDsh:
                    {
                        var changed = await _dshPlugins.SetVersionExemptionAsync(exemptDsh, NextStatusSequence, cancellationToken)
                            .ConfigureAwait(false);
                        await connection.SendAsync(changed, cancellationToken).ConfigureAwait(false);
                    }
                    break;

                default:
                    await SendErrorAsync(
                        connection,
                        $"未实现的命令：{command.GetType().Name}",
                        cancellationToken,
                        requestId: command.RequestId,
                        reason: CommandFailureReason.Unsupported,
                        failedMethod: command.GetType().Name)
                        .ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            await SendErrorAsync(
                connection,
                $"{command.GetType().Name} 失败：{ex.Message}",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Failed,
                failedMethod: command.GetType().Name)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 构建模型目录（响应 <see cref="ListModelsCommand"/>）。
    /// </summary>
    /// <remarks>
    /// <b>为什么由宿主算而不是 UI 自己查</b>：模型能力表来自 SDK 的
    /// <c>ProviderCatalog</c>，而 App 层禁止引用 SDK（架构守卫会红）。
    /// 经 IPC 传纯数据，UI 侧再转成 Arc 的 <c>AiModel</c>——分层不破，
    /// UI 也不必知道 SDK 类型。
    /// <para>
    /// <b>当前在用的 provider 必须补进列表</b>：如果用户配的是自建网关
    /// （<c>DOUGONG_PROVIDER_BASE</c> 指向内置 22 家之外），它不在
    /// <c>AllPresets</c> 里。不补的话，用户明明在用，选择器里却找不到它——
    /// 看起来像"配置没生效"，而实际只是列表没列。
    /// </para>
    /// </remarks>
    private ModelsListedEvent BuildModelsEvent()
    {
        var models = new List<ModelInfo>();
        var providers = new List<string>();
        var persistedProfiles = ProviderConfigStore.Load()?.Profiles;

        foreach (var (providerId, preset) in ProviderCatalog.AllPresets
                     .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            providers.Add(providerId);

            // 若用户为该内置提供商自定义了模型目录，则优先采用自定义目录（对齐 dsh）
            if (persistedProfiles is not null
                && persistedProfiles.TryGetValue(providerId, out var savedBuiltIn)
                && savedBuiltIn?.CustomModels is { Count: > 0 } customForBuiltIn)
            {
                foreach (var cm in customForBuiltIn)
                {
                    if (string.IsNullOrWhiteSpace(cm.Id)) continue;
                    models.Add(new ModelInfo(
                        providerId,
                        cm.Id.Trim(),
                        cm.ContextWindow,
                        cm.MaxOutputTokens,
                        cm.SupportsReasoning));
                }
                continue;
            }

            foreach (var m in preset.Models)
            {
                models.Add(new ModelInfo(
                    providerId,
                    m.Id,
                    m.ContextWindow,
                    m.MaxOutputTokens,
                    m.SupportsReasoning,
                    DisplayName: m.DisplayName,
                    SupportsImageInput: m.SupportsImageInput,
                    ReasoningEfforts: m.ReasoningEfforts));
            }
        }

        // 补入所有已保存的自定义/第三方档案模型（优先 CustomModels，兜底 DefaultModel），避免切换后自定义模型消失
        if (persistedProfiles is { Count: > 0 })
        {
            foreach (var (rawId, prof) in persistedProfiles)
            {
                if (string.IsNullOrWhiteSpace(rawId) || prof is null)
                    continue;
                var pid = rawId.Trim().ToLowerInvariant();
                if (ProviderCatalog.AllPresets.ContainsKey(pid) && prof.CustomModels is { Count: > 0 })
                    continue;

                if (prof.CustomModels is { Count: > 0 } customModels)
                {
                    if (!providers.Contains(pid, StringComparer.OrdinalIgnoreCase))
                        providers.Insert(0, pid);

                    foreach (var cm in customModels)
                    {
                        if (string.IsNullOrWhiteSpace(cm.Id)) continue;
                        var mid = cm.Id.Trim();
                        if (models.Any(m => string.Equals(m.ProviderId, pid, StringComparison.OrdinalIgnoreCase)
                                            && string.Equals(m.Id, mid, StringComparison.Ordinal)))
                            continue;

                        models.Insert(0, new ModelInfo(
                            pid,
                            mid,
                            cm.ContextWindow,
                            cm.MaxOutputTokens,
                            cm.SupportsReasoning));
                    }
                }
                else if (!string.IsNullOrWhiteSpace(prof.DefaultModel))
                {
                    if (!providers.Contains(pid, StringComparer.OrdinalIgnoreCase))
                        providers.Insert(0, pid);

                    foreach (var modelId in prof.DefaultModel.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (models.Any(m => string.Equals(m.ProviderId, pid, StringComparison.OrdinalIgnoreCase)
                                            && string.Equals(m.Id, modelId, StringComparison.Ordinal)))
                            continue;

                        var known = ProviderCatalog.FindModelCapabilities(pid, modelId);
                        models.Insert(0, new ModelInfo(
                            pid,
                            modelId,
                            known?.ContextWindow ?? 0,
                            known?.MaxOutputTokens ?? 0,
                            known?.SupportsReasoning ?? false));
                    }
                }
            }
        }

        AddCurrentProviderIfMissing(models, providers);

        return new ModelsListedEvent
        {
            Sequence = NextStatusSequence(),
            Models = models,
            Providers = providers,
            CurrentModelId = _options.Model,
        };
    }

    private ProviderConfigEvent BuildProviderConfigEvent(string? requestId, bool saved, string? error)
    {
        var persisted = ProviderConfigStore.Load();
        var maskedProfiles = ProviderConfigStore.BuildMaskedProfiles(persisted, _options);
        var builtIn = EngineOptions.BuildBuiltInProviders();
        return new ProviderConfigEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = requestId,
            Config = _options.ToSnapshot(_composer.IsConfigured, maskedProfiles, builtIn),
            Saved = saved,
            Error = error,
        };
    }

    private async Task HandleUpdateProviderConfigAsync(
        UpdateProviderConfigCommand cmd,
        IpcConnection connection,
        CancellationToken cancellationToken)
    {
        try
        {
            var current = _options;
            var savedBefore = ProviderConfigStore.Load();

            // 维护多提供商配置档案（按 providerId 索引，互不串用 API Key / BaseUrl）
            var profiles = new Dictionary<string, ProviderConfigStore.PersistedProviderProfile>(
                StringComparer.OrdinalIgnoreCase);
            if (savedBefore?.Profiles is { Count: > 0 } existingProfiles)
            {
                foreach (var (k, v) in existingProfiles)
                {
                    if (!string.IsNullOrWhiteSpace(k) && v is not null)
                        profiles[k.Trim().ToLowerInvariant()] = v;
                }
            }

            var currentProviderId = EngineOptions.ResolveProviderId(current.BaseUrl, current.ProviderId);
            var currentBaseDisplay = string.Equals(current.BaseUrl, "https://invalid.invalid", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : current.BaseUrl;

            // 先把旧版单配置迁移进档案表，避免升级后丢掉原本已保存的提供商
            if (!profiles.ContainsKey(currentProviderId) && !string.IsNullOrWhiteSpace(currentBaseDisplay))
            {
                profiles[currentProviderId] = new ProviderConfigStore.PersistedProviderProfile
                {
                    BaseUrl = currentBaseDisplay,
                    Protocol = EngineOptions.FormatProtocol(current.Protocol),
                    DefaultModel = string.Equals(current.Model, "(未配置)", StringComparison.Ordinal) ? null : current.Model,
                    ApiKey = string.Equals(current.ApiKeySource, "local", StringComparison.Ordinal)
                        ? savedBefore?.ApiKey
                        : null,
                    MessagesPath = current.MessagesPath,
                };
            }

            // 判定本次切换的目标提供商：显式 ProviderId → 显式 BaseUrl 匹配 → 仅传 Model 时反查模型归属提供商 → 当前提供商
            var explicitEndpoint = cmd.BaseUrl is not null;
            string targetProviderId;
            if (!string.IsNullOrWhiteSpace(cmd.ProviderId))
            {
                targetProviderId = cmd.ProviderId.Trim().ToLowerInvariant();
            }
            else if (explicitEndpoint)
            {
                targetProviderId = EngineOptions.ResolveProviderId(cmd.BaseUrl);
            }
            else if (!string.IsNullOrWhiteSpace(cmd.Model))
            {
                var owner = EngineOptions.FindProviderForModel(cmd.Model.Trim());
                targetProviderId = owner ?? currentProviderId;
            }
            else
            {
                targetProviderId = currentProviderId;
            }

            var switchingProvider = !string.Equals(targetProviderId, currentProviderId, StringComparison.OrdinalIgnoreCase);
            profiles.TryGetValue(targetProviderId, out var targetProfile);
            ProviderCatalog.AllPresets.TryGetValue(targetProviderId, out var catalogPreset);

            string nextBase;
            ChatProtocol nextProtocol;
            string? nextKey;
            string nextKeySource;
            string? persistedProfileKey;
            string? nextMessagesPath;

            if (switchingProvider && !explicitEndpoint)
            {
                // 快捷跨提供商切模型（如在 Composer 或模型列表直接点另一家模型）：
                // 优先读取目标提供商已保存档案，否则用内置预设 BaseUrl/Protocol，且绝不串用另一家提供商的密钥。
                nextBase = !string.IsNullOrWhiteSpace(targetProfile?.BaseUrl)
                    ? targetProfile.BaseUrl.Trim()
                    : (catalogPreset?.BaseUrl ?? string.Empty);

                nextProtocol = !string.IsNullOrWhiteSpace(cmd.Protocol)
                    ? EngineOptions.ParseProtocol(cmd.Protocol)
                    : !string.IsNullOrWhiteSpace(targetProfile?.Protocol)
                        ? EngineOptions.ParseProtocol(targetProfile.Protocol)
                        : (catalogPreset?.Protocol ?? ChatProtocol.OpenAiChatCompletions);

                nextMessagesPath = cmd.MessagesPath ?? targetProfile?.MessagesPath;

                if (cmd.ApiKey is { Length: > 0 } suppliedSwitchKey)
                {
                    nextKey = suppliedSwitchKey.Trim();
                    persistedProfileKey = nextKey;
                    nextKeySource = "local";
                }
                else if (!string.IsNullOrWhiteSpace(targetProfile?.ApiKey))
                {
                    nextKey = targetProfile.ApiKey;
                    persistedProfileKey = nextKey;
                    nextKeySource = "local";
                }
                else
                {
                    // 检查环境变量是否恰好指向同一家提供商
                    var envOpts = EngineOptions.FromEnvironment();
                    var envProvider = envOpts is not null
                        ? EngineOptions.ResolveProviderId(envOpts.BaseUrl)
                        : null;
                    if (envOpts is not null
                        && !string.IsNullOrWhiteSpace(envOpts.ApiKey)
                        && string.Equals(envProvider, targetProviderId, StringComparison.OrdinalIgnoreCase))
                    {
                        nextKey = envOpts.ApiKey;
                        persistedProfileKey = null;
                        nextKeySource = "env";
                    }
                    else
                    {
                        await connection.SendAsync(
                            BuildProviderConfigEvent(
                                cmd.RequestId,
                                saved: false,
                                error: $"尚未为提供商「{targetProviderId}」配置 API Key，请先在「设置 → 模型」中选择该提供商并保存密钥。"),
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
            }
            else
            {
                nextBase = cmd.BaseUrl is not null
                    ? cmd.BaseUrl.Trim()
                    : (!string.IsNullOrWhiteSpace(targetProfile?.BaseUrl)
                        ? targetProfile.BaseUrl.Trim()
                        : currentBaseDisplay);

                nextProtocol = cmd.Protocol is not null
                    ? EngineOptions.ParseProtocol(cmd.Protocol)
                    : (!string.IsNullOrWhiteSpace(targetProfile?.Protocol) && switchingProvider
                        ? EngineOptions.ParseProtocol(targetProfile.Protocol)
                        : current.Protocol);

                nextMessagesPath = cmd.MessagesPath is not null
                    ? (string.IsNullOrWhiteSpace(cmd.MessagesPath) ? null : cmd.MessagesPath.Trim())
                    : (switchingProvider ? targetProfile?.MessagesPath : current.MessagesPath);

                if (cmd.ClearApiKey)
                {
                    persistedProfileKey = null;
                    var envOpts = EngineOptions.FromEnvironment();
                    var envMatches = envOpts is not null
                        && string.Equals(
                            EngineOptions.ResolveProviderId(envOpts.BaseUrl),
                            targetProviderId,
                            StringComparison.OrdinalIgnoreCase);
                    var envKey = envMatches ? envOpts!.ApiKey : Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");
                    nextKey = string.IsNullOrWhiteSpace(envKey) ? null : envKey;
                    nextKeySource = string.IsNullOrWhiteSpace(nextKey) ? "none" : "env";
                }
                else if (cmd.ApiKey is { Length: > 0 } suppliedKey)
                {
                    nextKey = suppliedKey.Trim();
                    persistedProfileKey = nextKey;
                    nextKeySource = "local";
                }
                else if (switchingProvider)
                {
                    // 在设置页切换到另一个提供商并点保存（未重新填 Key）：优先取该提供商自己的已保存 Key
                    if (!string.IsNullOrWhiteSpace(targetProfile?.ApiKey))
                    {
                        nextKey = targetProfile.ApiKey;
                        persistedProfileKey = nextKey;
                        nextKeySource = "local";
                    }
                    else
                    {
                        // 也支持对应内置提供商专属环境变量（如 OPENAI_API_KEY / DEEPSEEK_API_KEY / AWS_BEARER_TOKEN_BEDROCK）
                        var providerEnvKey = !string.IsNullOrWhiteSpace(catalogPreset?.ApiKeyName)
                            ? Environment.GetEnvironmentVariable(catalogPreset.ApiKeyName)
                            : null;
                        if (!string.IsNullOrWhiteSpace(providerEnvKey))
                        {
                            nextKey = providerEnvKey;
                            persistedProfileKey = null;
                            nextKeySource = "env";
                        }
                        else
                        {
                            var envOpts = EngineOptions.FromEnvironment();
                            var envMatches = envOpts is not null
                                && string.Equals(
                                    EngineOptions.ResolveProviderId(envOpts.BaseUrl),
                                    targetProviderId,
                                    StringComparison.OrdinalIgnoreCase);
                            nextKey = envMatches ? envOpts!.ApiKey : null;
                            persistedProfileKey = null;
                            nextKeySource = string.IsNullOrWhiteSpace(nextKey) ? "none" : "env";
                        }
                    }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(current.ApiKey))
                    {
                        nextKey = current.ApiKey;
                        persistedProfileKey = targetProfile?.ApiKey ?? savedBefore?.ApiKey;
                        nextKeySource = current.ApiKeySource;
                    }
                    else
                    {
                        var providerEnvKey = !string.IsNullOrWhiteSpace(catalogPreset?.ApiKeyName)
                            ? Environment.GetEnvironmentVariable(catalogPreset.ApiKeyName)
                            : null;
                        if (!string.IsNullOrWhiteSpace(providerEnvKey))
                        {
                            nextKey = providerEnvKey;
                            persistedProfileKey = null;
                            nextKeySource = "env";
                        }
                        else
                        {
                            nextKey = current.ApiKey;
                            persistedProfileKey = targetProfile?.ApiKey ?? savedBefore?.ApiKey;
                            nextKeySource = current.ApiKeySource;
                        }
                    }
                }
            }

            // 若用户在自定义设置里配置了模型目录，但未显式传 Model，则取第一条自定义模型作为默认模型与容量基准
            var sanitizedCustomModels = cmd.CustomModels?
                .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                .Select(m => m with
                {
                    Id = m.Id.Trim(),
                    DisplayName = string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id.Trim() : m.DisplayName.Trim(),
                    ContextWindow = m.ContextWindow > 0 ? m.ContextWindow : 128_000,
                    MaxOutputTokens = m.MaxOutputTokens > 0 ? m.MaxOutputTokens : 8_192,
                })
                .ToList();
            var nextCustomModels = cmd.ResetCustomModels
                ? null
                : (sanitizedCustomModels is { Count: > 0 } ? sanitizedCustomModels : targetProfile?.CustomModels);
            var nextRetryPolicy = !string.IsNullOrWhiteSpace(cmd.RetryPolicy)
                ? cmd.RetryPolicy.Trim()
                : targetProfile?.RetryPolicy;

            var rawModelInput = cmd.Model is not null && !string.IsNullOrWhiteSpace(cmd.Model)
                ? cmd.Model.Trim()
                : (nextCustomModels is { Count: > 0 }
                    ? nextCustomModels[0].Id
                    : (!string.IsNullOrWhiteSpace(targetProfile?.DefaultModel) && switchingProvider
                        ? targetProfile.DefaultModel.Trim()
                        : (string.Equals(current.Model, "(未配置)", StringComparison.Ordinal)
                            ? string.Empty
                            : current.Model)));
            var nextModel = rawModelInput.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? string.Empty;

            var matchedCustom = nextCustomModels?.FirstOrDefault(
                m => string.Equals(m.Id, nextModel, StringComparison.OrdinalIgnoreCase));

            var nextDepth = Math.Clamp(cmd.SubagentMaxDepth ?? current.SubagentMaxDepth, 1, 5);
            var nextConc = Math.Clamp(cmd.SubagentMaxConcurrency ?? current.SubagentMaxConcurrency, 1, 8);

            var hasEndpoint = !string.IsNullOrWhiteSpace(nextBase) && !string.IsNullOrWhiteSpace(nextModel);
            var window = !hasEndpoint
                ? 0
                : (cmd.ContextWindowTokens is > 0
                    ? cmd.ContextWindowTokens.Value
                    : (matchedCustom is { ContextWindow: > 0 }
                        ? matchedCustom.ContextWindow
                        : EngineOptions.ReadContextWindow(nextModel)));
            var maxOut = !hasEndpoint
                ? EngineOptions.RequestOutputReserveTokens
                : (cmd.MaxOutputTokens is > 0
                    ? Math.Min(cmd.MaxOutputTokens.Value, Math.Max(1, window / 4))
                    : (matchedCustom is { MaxOutputTokens: > 0 }
                        ? Math.Min(matchedCustom.MaxOutputTokens, Math.Max(1, window))
                        : EngineOptions.ReadRequestReserve(window)));

            var resolvedProviderId = cmd.IsCustom && !string.IsNullOrWhiteSpace(cmd.ProviderId)
                ? cmd.ProviderId.Trim().ToLowerInvariant()
                : EngineOptions.ResolveProviderId(nextBase, targetProviderId);

            var nextOptions = current with
            {
                ProviderId = resolvedProviderId,
                BaseUrl = string.IsNullOrWhiteSpace(nextBase) ? "https://invalid.invalid" : nextBase,
                Model = string.IsNullOrWhiteSpace(nextModel) ? "(未配置)" : nextModel,
                Protocol = nextProtocol,
                ApiKey = nextKey,
                ApiKeySource = nextKeySource,
                MessagesPath = nextMessagesPath,
                ContextWindowTokens = window,
                MaxOutputTokens = maxOut,
                SubagentMaxDepth = nextDepth,
                SubagentMaxConcurrency = nextConc,
            };

            _composer.Reconfigure(nextOptions);
            _options = nextOptions;

            if (!string.IsNullOrWhiteSpace(nextBase))
            {
                var displayName = !string.IsNullOrWhiteSpace(cmd.DisplayName)
                    ? cmd.DisplayName.Trim()
                    : (!string.IsNullOrWhiteSpace(targetProfile?.DisplayName)
                        ? targetProfile.DisplayName
                        : resolvedProviderId);
                var isCustom = cmd.IsCustom
                    || (targetProfile?.IsCustom ?? false)
                    || !ProviderCatalog.AllPresets.ContainsKey(resolvedProviderId);
                profiles[resolvedProviderId] = new ProviderConfigStore.PersistedProviderProfile
                {
                    DisplayName = displayName,
                    IsCustom = isCustom,
                    BaseUrl = nextBase,
                    Protocol = EngineOptions.FormatProtocol(nextProtocol),
                    DefaultModel = string.IsNullOrWhiteSpace(rawModelInput) ? null : rawModelInput,
                    ApiKey = persistedProfileKey,
                    MessagesPath = nextMessagesPath,
                    RetryPolicy = nextRetryPolicy,
                    CustomModels = nextCustomModels,
                };
            }

            ProviderConfigStore.Save(new ProviderConfigStore.PersistedProviderConfig
            {
                ActiveProviderId = resolvedProviderId,
                BaseUrl = string.IsNullOrWhiteSpace(nextBase) ? null : nextBase,
                Model = string.IsNullOrWhiteSpace(nextModel) ? null : nextModel,
                Protocol = EngineOptions.FormatProtocol(nextProtocol),
                ApiKey = persistedProfileKey,
                MessagesPath = nextMessagesPath,
                ContextWindowTokens = cmd.ContextWindowTokens is > 0 ? cmd.ContextWindowTokens : savedBefore?.ContextWindowTokens,
                MaxOutputTokens = cmd.MaxOutputTokens is > 0 ? cmd.MaxOutputTokens : savedBefore?.MaxOutputTokens,
                SubagentMaxDepth = nextDepth,
                SubagentMaxConcurrency = nextConc,
                PermissionPresetKey = savedBefore?.PermissionPresetKey,
                Profiles = profiles,
            });

            // 释放空闲内存运行时，下次打开或发消息时自动从磁盘 JSONL 重建并绑定新模型/新提供商，
            // 彻底消除“热切换后会话不存在”的问题。
            foreach (var (sid, runtime) in _sessions.ToArray())
            {
                if (!runtime.IsRunning && _sessions.TryRemove(sid, out var removed))
                    await removed.DisposeAsync().ConfigureAwait(false);
            }

            Console.Error.WriteLine(
                $"[host] 提供商配置已更新：provider={resolvedProviderId}, protocol={EngineOptions.FormatProtocol(nextProtocol)}, " +
                $"model={nextOptions.Model}, configured={_composer.IsConfigured}, " +
                $"subagent={nextDepth}/{nextConc}");

            await connection.SendAsync(
                BuildProviderConfigEvent(cmd.RequestId, saved: true, error: null),
                cancellationToken).ConfigureAwait(false);
            await connection.SendAsync(BuildModelsEvent(), cancellationToken).ConfigureAwait(false);
            await connection.SendAsync(new EngineStatusEvent
            {
                Sequence = NextStatusSequence(),
                State = _composer.IsConfigured ? EngineState.Ready : EngineState.Starting,
                ModelName = nextOptions.Model,
                Detail = _composer.IsConfigured ? "模型配置已生效" : "模型尚未配置完整",
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(
                BuildProviderConfigEvent(cmd.RequestId, saved: false, error: ex.Message),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 把当前配置的 provider 补进目录（若它不在内置表里）。
    /// </summary>
    /// <remarks>
    /// <b>先按 BaseUrl 匹配内置 provider</b>：用户可能配的是内置那家的
    /// 另一个端点（例如网页版地址），那时应当归到同一家，而不是变成
    /// 一个新的"custom"。匹配用的是规范化后的 host + 路径前缀比较——
    /// 精确相等太脆（末尾斜杠、大小写、是否带 /v1 都会让它失配）。
    /// <para>
    /// <b>匹配不上就叫 custom</b>：不猜一个看起来像真名的标签。
    /// 猜错比留空更糟——用户会以为自己在用某家服务，而实际上不是。
    /// </para>
    /// <para>
    /// <b>能力数据未知时给 0</b>：<see cref="ModelInfo"/> 的窗口字段
    /// 约定 0 表示未知，UI 应照此显示，不要编一个数。
    /// </para>
    /// </remarks>
    private async Task HandleDeleteProviderProfileAsync(
        DeleteProviderProfileCommand cmd,
        IpcConnection connection,
        CancellationToken cancellationToken)
    {
        try
        {
            var saved = ProviderConfigStore.Load();
            var profiles = new Dictionary<string, ProviderConfigStore.PersistedProviderProfile>(
                StringComparer.OrdinalIgnoreCase);
            if (saved?.Profiles is { Count: > 0 } existing)
            {
                foreach (var (k, v) in existing)
                {
                    if (!string.Equals(k, cmd.ProviderId, StringComparison.OrdinalIgnoreCase) && v is not null)
                        profiles[k] = v;
                }
            }

            var wasActive = string.Equals(
                EngineOptions.ResolveProviderId(_options.BaseUrl, _options.ProviderId),
                cmd.ProviderId,
                StringComparison.OrdinalIgnoreCase);

            var nextActiveId = saved?.ActiveProviderId;
            var nextBase = saved?.BaseUrl;
            var nextModel = saved?.Model;
            var nextProtocol = saved?.Protocol;
            var nextKey = saved?.ApiKey;
            var nextMessagesPath = saved?.MessagesPath;

            if (wasActive)
            {
                var fallback = profiles.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(fallback.Key) && fallback.Value is { } fb)
                {
                    nextActiveId = fallback.Key;
                    nextBase = fb.BaseUrl;
                    nextModel = fb.DefaultModel;
                    nextProtocol = fb.Protocol;
                    nextKey = fb.ApiKey;
                    nextMessagesPath = fb.MessagesPath;
                }
                else
                {
                    nextActiveId = null;
                    nextBase = null;
                    nextModel = null;
                    nextKey = null;
                    nextMessagesPath = null;
                }

                var rebuilt = _options with
                {
                    ProviderId = nextActiveId,
                    BaseUrl = string.IsNullOrWhiteSpace(nextBase) ? "https://invalid.invalid" : nextBase,
                    Model = string.IsNullOrWhiteSpace(nextModel) ? "(未配置)" : nextModel,
                    Protocol = EngineOptions.ParseProtocol(nextProtocol),
                    ApiKey = nextKey,
                    ApiKeySource = string.IsNullOrWhiteSpace(nextKey) ? "none" : "local",
                    MessagesPath = nextMessagesPath,
                };
                _composer.Reconfigure(rebuilt);
                _options = rebuilt;
            }

            ProviderConfigStore.Save(new ProviderConfigStore.PersistedProviderConfig
            {
                ActiveProviderId = nextActiveId,
                BaseUrl = nextBase,
                Model = nextModel,
                Protocol = nextProtocol,
                ApiKey = nextKey,
                MessagesPath = nextMessagesPath,
                ContextWindowTokens = saved?.ContextWindowTokens,
                MaxOutputTokens = saved?.MaxOutputTokens,
                SubagentMaxDepth = saved?.SubagentMaxDepth ?? _options.SubagentMaxDepth,
                SubagentMaxConcurrency = saved?.SubagentMaxConcurrency ?? _options.SubagentMaxConcurrency,
                PermissionPresetKey = saved?.PermissionPresetKey,
                Profiles = profiles,
            });

            await connection.SendAsync(
                BuildProviderConfigEvent(cmd.RequestId, saved: true, error: null),
                cancellationToken).ConfigureAwait(false);
            await connection.SendAsync(BuildModelsEvent(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(
                BuildProviderConfigEvent(cmd.RequestId, saved: false, error: ex.Message),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleFetchProviderModelsAsync(
        FetchProviderModelsCommand cmd,
        IpcConnection connection,
        CancellationToken cancellationToken)
    {
        var pid = cmd.ProviderId?.Trim().ToLowerInvariant();
        try
        {
            var saved = ProviderConfigStore.Load();
            ProviderConfigStore.PersistedProviderProfile? savedProfile = null;
            if (!string.IsNullOrWhiteSpace(pid) && saved?.Profiles is not null)
                saved.Profiles.TryGetValue(pid, out savedProfile);

            ProviderPresetData? preset = null;
            if (!string.IsNullOrWhiteSpace(pid) && ProviderCatalog.AllPresets.TryGetValue(pid, out var foundPreset))
                preset = foundPreset;

            var baseUrl = !string.IsNullOrWhiteSpace(cmd.BaseUrl)
                ? cmd.BaseUrl.Trim()
                : (!string.IsNullOrWhiteSpace(savedProfile?.BaseUrl)
                    ? savedProfile.BaseUrl.Trim()
                    : (preset?.BaseUrl ?? string.Empty));

            if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
            {
                await connection.SendAsync(new ProviderModelsFetchedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = cmd.RequestId,
                    ProviderId = pid,
                    Models = [],
                    Error = "请先填写有效的 API 地址（Base URL）。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var protocol = !string.IsNullOrWhiteSpace(cmd.Protocol)
                ? cmd.Protocol.Trim().ToLowerInvariant()
                : (!string.IsNullOrWhiteSpace(savedProfile?.Protocol)
                    ? savedProfile.Protocol.Trim().ToLowerInvariant()
                    : (preset is not null ? EngineOptions.FormatProtocol(preset.Protocol) : "openai"));

            var apiKey = !string.IsNullOrWhiteSpace(cmd.ApiKey)
                ? cmd.ApiKey.Trim()
                : (!string.IsNullOrWhiteSpace(savedProfile?.ApiKey)
                    ? savedProfile.ApiKey
                    : (!string.IsNullOrWhiteSpace(preset?.ApiKeyName)
                        ? Environment.GetEnvironmentVariable(preset.ApiKeyName)
                        : Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY")));

            var endpoint = baseUrl.TrimEnd('/');
            if (!endpoint.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                endpoint += "/models";

            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, endpoint);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                if (protocol == "anthropic")
                {
                    req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                    req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                }
                else
                {
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                }
            }

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                await connection.SendAsync(new ProviderModelsFetchedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = cmd.RequestId,
                    ProviderId = pid,
                    Models = [],
                    Error = $"获取失败（HTTP {(int)resp.StatusCode}）：请检查 API 地址与密钥是否正确。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var parsed = ParseFetchedModelsJson(body, pid);
            await connection.SendAsync(new ProviderModelsFetchedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                ProviderId = pid,
                Models = parsed,
                Error = parsed.Count == 0 ? "接口未返回任何可用模型。" : null,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new ProviderModelsFetchedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                ProviderId = pid,
                Models = [],
                Error = $"获取可用模型失败：{ex.Message}",
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<ProviderModelEntry> ParseFetchedModelsJson(string json, string? providerId)
    {
        var result = new List<ProviderModelEntry>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        System.Text.Json.JsonElement array;
        if (root.ValueKind == System.Text.Json.JsonValueKind.Array)
            array = root;
        else if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                 && root.TryGetProperty("data", out var dataEl)
                 && dataEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            array = dataEl;
        else if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                 && root.TryGetProperty("models", out var modelsEl)
                 && modelsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            array = modelsEl;
        else
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? idEl.GetString()?.Trim()
                : (item.TryGetProperty("name", out var nameIdEl) && nameIdEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? nameIdEl.GetString()?.Trim()
                    : null);
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;

            var displayName = item.TryGetProperty("display_name", out var dnEl) && dnEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? dnEl.GetString()?.Trim()
                : (item.TryGetProperty("name", out var nEl) && nEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? nEl.GetString()?.Trim()
                    : id);

            var known = !string.IsNullOrWhiteSpace(providerId)
                ? ProviderCatalog.FindModelCapabilities(providerId, id)
                : null;

            var ctx = ReadPositiveInt(item, "context_length", "context_window", "max_context_length")
                      ?? (known?.ContextWindow is > 0 ? known.ContextWindow : 128_000);
            var maxOut = ReadPositiveInt(item, "max_output_tokens", "max_tokens", "max_completion_tokens")
                         ?? (known?.MaxOutputTokens is > 0 ? known.MaxOutputTokens : 8_192);
            var reasoning = known?.SupportsReasoning
                            ?? id.Contains("reason", StringComparison.OrdinalIgnoreCase)
                            || id.Contains("r1", StringComparison.OrdinalIgnoreCase)
                            || id.Contains("thinking", StringComparison.OrdinalIgnoreCase);

            result.Add(new ProviderModelEntry(
                Id: id,
                DisplayName: string.IsNullOrWhiteSpace(displayName) ? id : displayName,
                ContextWindow: ctx,
                MaxOutputTokens: maxOut,
                SupportsTextInput: true,
                SupportsImageInput: false,
                SupportsReasoning: reasoning));
        }

        return result;
    }

    private static int? ReadPositiveInt(System.Text.Json.JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetInt32(out var v) && v > 0)
                return v;
        }
        return null;
    }

    private async Task HandleSaveAgentPresetAsync(
        SaveAgentPresetCommand cmd,
        IpcConnection connection,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(cmd.Preset.Name))
                throw new ArgumentException("预设名称不能为空。");

            var (presets, activeId) = AgentPresetStore.SaveCustom(cmd.Preset);
            await connection.SendAsync(new AgentPresetsListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Presets = presets,
                ActivePresetId = activeId,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var (presets, activeId) = AgentPresetStore.Load();
            await connection.SendAsync(new AgentPresetsListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Presets = presets,
                ActivePresetId = activeId,
                Error = ex.Message,
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleActivateAgentPresetAsync(
        ActivateAgentPresetCommand cmd,
        IpcConnection connection,
        CancellationToken cancellationToken)
    {
        var (presets, activeId) = AgentPresetStore.Activate(cmd.Id);

        // 仅释放尚无对话内容的空闲内存会话，避免切换新会话默认模式时改动已有历史会话锁定的模式
        foreach (var (sid, runtime) in _sessions.ToArray())
        {
            if (!runtime.IsRunning && runtime.Summary().ItemCount == 0 && _sessions.TryRemove(sid, out var removed))
                await removed.DisposeAsync().ConfigureAwait(false);
        }

        await connection.SendAsync(new AgentPresetsListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            Presets = presets,
            ActivePresetId = activeId,
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task NotifyAgentPresetsChangedAsync()
    {
        try
        {
            await EvictIdleSessionsAsync().ConfigureAwait(false);
            var client = _client;
            if (client is null) return;
            var (presets, activeId) = AgentPresetStore.Load();
            await client.SendAsync(new AgentPresetsListedEvent
            {
                Sequence = NextStatusSequence(),
                Presets = presets,
                ActivePresetId = activeId,
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    private async Task NotifyNativePluginsChangedAsync()
    {
        try
        {
            await EvictIdleSessionsAsync().ConfigureAwait(false);
            var client = _client;
            if (client is null) return;
            await client.SendAsync(new SkillsListedEvent
            {
                Sequence = NextStatusSequence(),
                Skills = SessionComposer.DiscoverSkills(_workspace, _dshSidecar, _composer.NativeAgentExtensions),
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    private void AddCurrentProviderIfMissing(List<ModelInfo> models, List<string> providers)
    {
        if (string.IsNullOrWhiteSpace(_options.Model)) return;

        var providerId = MatchProviderByBaseUrl(_options.BaseUrl) ?? "custom";

        if (providers.Contains(providerId, StringComparer.OrdinalIgnoreCase))
        {
            // 内置 provider 已列出，但当前模型可能不在它的模型表里
            // （用户手填了一个该家新增的模型名）。补一条，否则"当前模型"
            // 在选择器里没有对应项，UI 无法高亮。
            EnsureModelListed(models, providerId);
            return;
        }

        providers.Insert(0, providerId);
        EnsureModelListed(models, providerId, _options.ContextWindowTokens, _options.MaxOutputTokens);
    }

    /// <summary>当前模型必须在 <paramref name="models"/> 里出现一次。</summary>
    private void EnsureModelListed(
        List<ModelInfo> models, string providerId,
        int contextWindow = 0, int maxOutput = 0)
    {
        var exists = models.Any(m =>
            string.Equals(m.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m.Id, _options.Model, StringComparison.Ordinal));
        if (exists) return;

        // 先按内置能力表查（内置 provider 的新模型可能有数据）。
        var known = ProviderCatalog.FindModelCapabilities(providerId, _options.Model);

        models.Insert(0, new ModelInfo(
            providerId,
            _options.Model,
            known?.ContextWindow ?? contextWindow,
            known?.MaxOutputTokens ?? maxOutput,
            known?.SupportsReasoning ?? false));
    }

    /// <summary>
    /// 按 BaseUrl 找出内置 provider 的标识；匹配不上返回 null。
    /// </summary>
    /// <remarks>
    /// 比较 host 与路径前缀而不是完整字符串：用户可能配
    /// <c>https://api.deepseek.com/v1</c>，而预设里是
    /// <c>https://api.deepseek.com</c>——完整比较会失配，
    /// 那样每家用内置端点的用户都会多出一个 custom 条目。
    /// </remarks>
    private static string? MatchProviderByBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var target)) return null;

        foreach (var (providerId, preset) in ProviderCatalog.AllPresets)
        {
            if (!Uri.TryCreate(preset.BaseUrl, UriKind.Absolute, out var known)) continue;

            if (!string.Equals(known.Host, target.Host, StringComparison.OrdinalIgnoreCase))
                continue;

            // host 相同还不够：同一域名可能挂多家兼容端点
            //（例如 OpenAI 与 Azure OpenAI 不是同域，但不少网关同域多路径）。
            var knownPath = known.AbsolutePath.TrimEnd('/');
            var targetPath = target.AbsolutePath.TrimEnd('/');

            if (knownPath.Length == 0 || targetPath.StartsWith(knownPath, StringComparison.OrdinalIgnoreCase))
                return providerId;
        }

        return null;
    }

    /// <summary>
    /// 列工作区目录（右栏文件树）。
    /// </summary>
    /// <remarks>
    /// <b>路径必须落在工作区内</b>：右栏是只读浏览，但"只读"不等于"可以读任意位置"。
    /// 越界请求返回错误而不是静默截断——用户需要知道自己的路径被拒了。
    /// <para>
    /// <b>500 条上限</b>：与 <c>list_directory</c> 工具一致。列一万个文件会让
    /// IPC 消息变成几兆、右栏卡住，而用户并不需要一次看到全部。
    /// </para>
    /// </remarks>
    private async Task ListDirectoryAsync(
        ListDirectoryCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        const int maxEntries = 500;

        var relative = command.Path ?? string.Empty;

        try
        {
            var baseWorkspace = !string.IsNullOrWhiteSpace(command.Workspace) && Directory.Exists(command.Workspace)
                ? command.Workspace
                : _workspace;
            var root = Path.GetFullPath(baseWorkspace);
            var target = string.IsNullOrWhiteSpace(relative)
                ? root
                : Path.GetFullPath(Path.Combine(root, relative));

            // 用边界判断而不是 StartsWith("..")：符号链接、大小写、分隔符混用
            // 都能绕过字符串检查
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);

            if (!inside)
            {
                await connection.SendAsync(new DirectoryListedEvent
                {
                    RequestId = command.RequestId,
                    Sequence = NextStatusSequence(),
                    Path = relative,
                    Entries = [],
                    Error = $"路径 '{relative}' 在工作区之外，已拒绝。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!Directory.Exists(target))
            {
                await connection.SendAsync(new DirectoryListedEvent
                {
                    RequestId = command.RequestId,
                    Sequence = NextStatusSequence(),
                    Path = relative,
                    Entries = [],
                    Error = $"目录不存在：{relative}",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var all = new DirectoryInfo(target)
                .EnumerateFileSystemInfos()
                .OrderBy(e => e is DirectoryInfo ? 0 : 1)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var entries = all
                .Take(maxEntries)
                .Select(e => new DirectoryEntry(
                    e.Name,
                    e is DirectoryInfo,
                    e is FileInfo f ? f.Length : 0))
                .ToArray();

            await connection.SendAsync(new DirectoryListedEvent
            {
                RequestId = command.RequestId,
                Sequence = NextStatusSequence(),
                Path = relative,
                Entries = entries,
                Truncated = all.Length > maxEntries
                    ? $"共 {all.Length} 项，只列出前 {maxEntries} 项。"
                    : null,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new DirectoryListedEvent
            {
                RequestId = command.RequestId,
                Sequence = NextStatusSequence(),
                Path = relative,
                Entries = [],
                Error = $"{ex.GetType().Name}: {ex.Message}",
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 只读读取工作区内单个文件供右栏文档预览（P8e E7）。
    /// 与 <see cref="ListDirectoryAsync"/> 共享同一套工作区逃逸边界规则。
    /// </summary>
    private async Task ReadFileAsync(
        ReadFileCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        const int maxTextBytes = 256 * 1024;
        const int maxImageBytes = 5 * 1024 * 1024;

        var relative = command.Path ?? string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(relative))
            {
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = "文件路径为空。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var baseWorkspace = !string.IsNullOrWhiteSpace(command.Workspace) && Directory.Exists(command.Workspace)
                ? command.Workspace
                : _workspace;
            var root = Path.GetFullPath(baseWorkspace);
            var target = Path.GetFullPath(Path.Combine(root, relative));

            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);

            if (!inside)
            {
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = $"路径 '{relative}' 在工作区之外，已拒绝。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!File.Exists(target))
            {
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = $"文件不存在：{relative}",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var info = new FileInfo(target);
            var ext = Path.GetExtension(target).ToLowerInvariant();
            var imageMime = ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                ".ico" => "image/x-icon",
                _ => null,
            };

            if (imageMime is not null)
            {
                if (info.Length > maxImageBytes)
                {
                    await connection.SendAsync(new FileReadEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = command.RequestId,
                        Path = relative,
                        SizeBytes = info.Length,
                        MimeType = imageMime,
                        IsBinary = true,
                        Error = $"图片大小 {info.Length / (1024.0 * 1024.0):0.1} MB，超过 5 MB 预览上限。",
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                }

                var raw = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    SizeBytes = info.Length,
                    Base64Content = Convert.ToBase64String(raw),
                    MimeType = imageMime,
                    IsBinary = false,
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var knownBinaryMime = ext switch
            {
                ".pdf" => "application/pdf",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                ".zip" or ".tar" or ".gz" or ".7z" or ".nupkg" => "application/zip",
                ".dll" or ".exe" or ".dylib" or ".so" or ".pdb" or ".woff2" or ".ttf" => "application/octet-stream",
                _ => null,
            };

            if (OfficeDocumentExtractor.IsSupportedExtension(target)
                && BuiltInPluginsConfigStore.IsExperimentalEnabled("office-preview"))
            {
                var extracted = OfficeDocumentExtractor.TryExtractText(target);
                if (extracted is not null)
                {
                    await connection.SendAsync(new FileReadEvent
                    {
                        Sequence = NextStatusSequence(),
                        RequestId = command.RequestId,
                        Path = relative,
                        SizeBytes = info.Length,
                        TextContent = extracted,
                        MimeType = "text/markdown",
                        IsBinary = false,
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }

            if (knownBinaryMime is not null)
            {
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    SizeBytes = info.Length,
                    MimeType = knownBinaryMime,
                    IsBinary = true,
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var toRead = (int)Math.Min(info.Length, maxTextBytes);
            var buffer = new byte[toRead];
            await using (var fs = File.OpenRead(target))
            {
                var read = 0;
                while (read < toRead)
                {
                    var n = await fs.ReadAsync(buffer.AsMemory(read, toRead - read), cancellationToken)
                        .ConfigureAwait(false);
                    if (n <= 0) break;
                    read += n;
                }

                if (read < toRead)
                    Array.Resize(ref buffer, read);
            }

            // 前 8 KB 含 NUL 字节视作二进制，避免把乱码灌进代码高亮器。
            var probeLen = Math.Min(buffer.Length, 8192);
            var hasNul = Array.IndexOf(buffer, (byte)0, 0, probeLen) >= 0;
            if (hasNul)
            {
                await connection.SendAsync(new FileReadEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    SizeBytes = info.Length,
                    MimeType = "application/octet-stream",
                    IsBinary = true,
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var text = System.Text.Encoding.UTF8.GetString(buffer);
            var mime = ext is ".md" or ".markdown" ? "text/markdown" : "text/plain";

            await connection.SendAsync(new FileReadEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = command.RequestId,
                Path = relative,
                SizeBytes = info.Length,
                TextContent = text,
                MimeType = mime,
                IsBinary = false,
                Truncated = info.Length > maxTextBytes
                    ? $"文件总大小 {info.Length / 1024.0:0.#} KB，预览已截断至前 {maxTextBytes / 1024} KB。"
                    : null,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new FileReadEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = command.RequestId,
                Path = relative,
                Error = $"{ex.GetType().Name}: {ex.Message}",
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 安全写回工作区内单个文本文件（右栏 CodeEditor 轻编辑保存）。
    /// 与 <see cref="ReadFileAsync"/> 共享同一套工作区逃逸边界规则。
    /// </summary>
    private async Task WriteFileAsync(
        WriteFileCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        const int maxWriteBytes = 2 * 1024 * 1024;
        var relative = command.Path ?? string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(relative))
            {
                await connection.SendAsync(new FileSavedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = "文件路径为空。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var baseWorkspace = !string.IsNullOrWhiteSpace(command.Workspace) && Directory.Exists(command.Workspace)
                ? command.Workspace
                : _workspace;
            var root = Path.GetFullPath(baseWorkspace);
            var target = Path.GetFullPath(Path.Combine(root, relative));
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);

            if (!inside)
            {
                await connection.SendAsync(new FileSavedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = $"路径 '{relative}' 在工作区之外，已拒绝保存。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(command.Content ?? string.Empty);
            if (bytes.Length > maxWriteBytes)
            {
                await connection.SendAsync(new FileSavedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = command.RequestId,
                    Path = relative,
                    Error = $"保存内容超过 {maxWriteBytes / (1024 * 1024)} MB 上限。",
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            await File.WriteAllBytesAsync(target, bytes, cancellationToken).ConfigureAwait(false);
            await connection.SendAsync(new FileSavedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = command.RequestId,
                Path = relative,
                SizeBytes = bytes.LongLength,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new FileSavedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = command.RequestId,
                Path = relative,
                Error = $"保存文件失败：{ex.Message}",
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleTaskHandoffAsync(TaskHandoffCommand command, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            if ((command.Content?.SourceSessionId ?? command.SourceSessionId) is { } sourceId
                && _sessions.TryGetValue(sourceId, out var source) && source.IsRunning)
                throw new InvalidOperationException("请先等待或停止原会话的当前回合，再生成交接。");
            if (command.Operation == "resume")
            {
                var id = TaskHandoffService.ResumeSessionId(command);
                if (SessionIndexStore.Exists(_options.SessionDirectory, id))
                {
                    var existing = await EnsureSessionLoadedAsync(id, connection, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("接续会话暂不可用。");
                    string? resumeInput = null;
                    TaskContextEvent? replayContext = null;
                    if (existing.Snapshot().Turns.Count == 0)
                    {
                        if (existing.IsRunning) throw new InvalidOperationException("接续会话正在准备，请等待当前回合。");
                        // A partially created empty session is not evidence that its required context was installed.
                        var replayPlan = await _composer.BuildHandoffResumeAsync(command, ct).ConfigureAwait(false);
                        var context = existing.TaskContext ?? throw new InvalidOperationException("接续会话缺少上下文，请重试。");
                        replayContext = await context.ConfigureHandoffAsync(new TaskContextCommand
                        {
                            RequestId = command.RequestId, SessionId = id, Workspace = replayPlan.Workspace,
                            Handoffs = [replayPlan.ContextLink ?? throw new InvalidOperationException("交接关联不可用。")],
                        }, ct).ConfigureAwait(false);
                        resumeInput = replayPlan.InitialInput;
                        PersistContextPolicy(existing, resumeInput);
                    }
                    await connection.SendAsync(new SessionOpenedEvent
                    {
                        Sequence = NextStatusSequence(), RequestId = command.RequestId, Snapshot = existing.Snapshot(),
                        HandoffInput = resumeInput,
                        LatestUsage = existing.LatestUsageSnapshot(),
                        TurnUsages = existing.TurnUsagesSnapshot(),
                    }, ct).ConfigureAwait(false);
                    if (replayContext is not null)
                        await connection.SendAsync(replayContext with { Sequence = NextStatusSequence() }, ct).ConfigureAwait(false);
                    return;
                }
                var plan = await _composer.BuildHandoffResumeAsync(command, ct).ConfigureAwait(false);
                await CreateSessionAsync(new CreateSessionCommand
                {
                    RequestId = command.RequestId, Workspace = plan.Workspace, Title = plan.Title,
                }, connection, ct, plan.SessionId, plan.InitialInput, plan.ContextLink).ConfigureAwait(false);
            }
            else
            {
                var result = await _composer.ExecuteHandoffAsync(command, ct).ConfigureAwait(false);
                await connection.SendAsync(result with { Sequence = NextStatusSequence() }, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await connection.SendAsync(new TaskHandoffsEvent
            {
                Sequence = NextStatusSequence(), RequestId = command.RequestId,
                Workspace = command.Workspace, Items = [], Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private void PersistContextPolicy(SessionRuntime runtime, string? handoffInput = null)
    {
        var metadata = SessionIndexStore.ReadMetadata(_options.SessionDirectory, runtime.SessionId);
        if (metadata is not null && runtime.TaskContext is not null)
            SessionIndexStore.SaveMetadata(_options.SessionDirectory, metadata with { ContextPolicy = runtime.TaskContext.Policy, HandoffInput = handoffInput ?? metadata.HandoffInput });
    }

    private async Task CreateSessionAsync(
        CreateSessionCommand command, IpcConnection connection, CancellationToken cancellationToken,
        string? fixedSessionId = null, string? handoffInput = null, ContextHandoffReference? handoffLink = null)
    {
        var sessionId = fixedSessionId ?? $"sess-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24];
        var workspace = string.IsNullOrWhiteSpace(command.Workspace) ? _workspace : command.Workspace;
        var title = command.Title ?? "新会话";

        // 审批器要在创建之前交给 composer，而"拒绝并停止"需要拿到运行时才能
        // 取消回合——先有鸡还是先有蛋。用一个延迟赋值的句柄绕开：
        // 审批只会在回合进行中发生，那时 runtime 一定已经赋好值了。
        SessionRuntime? created = null;

        var runtime = await _composer.CreateAsync(
            sessionId, title, workspace,
            CreateApprover(connection, () => created?.Cancel()),
            evt => connection.SendAsync(evt, cancellationToken),
            NextStatusSequence,
            _options.ContextWindowTokens,
            _options.MaxOutputTokens,
            // **同一个实例**：工具用它登记，协议层也用它查询。
            // 传两份会让 subagent/list 永远空而额度照样在烧。
            _subagents,
            cancellationToken,
            askUserQuestion: BuildQuestionAsker(connection), handoffInput: handoffInput).ConfigureAwait(false);

        TaskContextEvent? linkedContext = null;
        try
        {
            if (handoffLink is not null)
            {
                var context = runtime.TaskContext ?? throw new InvalidOperationException("接续会话缺少上下文，请重试。");
                linkedContext = await context.ConfigureHandoffAsync(new TaskContextCommand
                {
                    RequestId = command.RequestId, SessionId = sessionId, Workspace = workspace,
                    Handoffs = [handoffLink],
                }, cancellationToken).ConfigureAwait(false);
                PersistContextPolicy(runtime);
            }
        }
        catch
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        created = runtime;
        _sessions[sessionId] = runtime;

        await connection.SendAsync(new SessionOpenedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = command.RequestId,
            Snapshot = runtime.Snapshot(),
            HandoffInput = handoffInput,
        }, cancellationToken).ConfigureAwait(false);
        if (linkedContext is not null)
            await connection.SendAsync(linkedContext with { Sequence = NextStatusSequence() }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 若会话不在内存但磁盘存在对应的 <c>{sessionId}.jsonl</c>，从磁盘重放恢复并装配运行时。
    /// 解决进程重启或模型热切换释放空闲会话后重开/续聊报“会话不存在”的问题。
    /// </summary>
    private async Task<SessionRuntime?> EnsureSessionLoadedAsync(
        string sessionId, IpcConnection connection, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(sessionId, out var existing))
            return existing;

        if (!SessionIndexStore.Exists(_options.SessionDirectory, sessionId))
            return null;

        var meta = SessionIndexStore.ReadMetadata(_options.SessionDirectory, sessionId);
        var workspace = !string.IsNullOrWhiteSpace(meta?.Workspace) && Directory.Exists(meta.Workspace)
            ? meta.Workspace
            : _workspace;
        var title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta.Title : "历史会话";

        SessionRuntime? loaded = null;
        var runtime = await _composer.CreateAsync(
            sessionId,
            title,
            workspace,
            CreateApprover(connection, () => loaded?.Cancel()),
            evt => connection.SendAsync(evt, cancellationToken),
            NextStatusSequence,
            _options.ContextWindowTokens,
            _options.MaxOutputTokens,
            _subagents,
            cancellationToken,
            askUserQuestion: BuildQuestionAsker(connection)).ConfigureAwait(false);

        loaded = runtime;
        return _sessions.GetOrAdd(sessionId, runtime);
    }

    private async Task PushSessionListAsync(
        IpcConnection connection, string? requestId, CancellationToken cancellationToken)
    {
        var activeSummaries = _sessions.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Summary(),
            StringComparer.Ordinal);
        var allSessions = await SessionIndexStore.ListAllAsync(
            _options.SessionDirectory,
            _workspace,
            activeSummaries,
            cancellationToken).ConfigureAwait(false);
        await connection.SendAsync(new SessionListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = requestId,
            Sessions = allSessions,
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task RenameSessionAsync(
        RenameSessionCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        var title = command.Title?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            await SendErrorAsync(
                connection,
                "会话标题不能为空。",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "session/rename").ConfigureAwait(false);
            return;
        }

        if (_sessions.TryGetValue(command.SessionId, out var active))
        {
            active.Rename(title);
        }
        else if (SessionIndexStore.Exists(_options.SessionDirectory, command.SessionId))
        {
            SessionIndexStore.Rename(_options.SessionDirectory, command.SessionId, title, _workspace);
        }
        else
        {
            await SendErrorAsync(
                connection,
                $"会话不存在：{command.SessionId}",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "session/rename").ConfigureAwait(false);
            return;
        }

        await PushSessionListAsync(connection, command.RequestId, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteSessionAsync(
        DeleteSessionCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(command.SessionId, out var running) && running.IsRunning)
        {
            running.Cancel();
        }

        if (_sessions.TryRemove(command.SessionId, out var removed))
        {
            await removed.DisposeAsync().ConfigureAwait(false);
        }

        SessionIndexStore.Delete(_options.SessionDirectory, command.SessionId);
        await PushSessionListAsync(connection, command.RequestId, cancellationToken).ConfigureAwait(false);
    }

    private async Task BranchSessionAsync(
        BranchSessionCommand command, IpcConnection connection, CancellationToken cancellationToken, MessageBoundary? boundary = null)
    {
        if (!_sessions.ContainsKey(command.SessionId)
            && !SessionIndexStore.Exists(_options.SessionDirectory, command.SessionId))
        {
            await SendErrorAsync(
                connection,
                $"源会话不存在：{command.SessionId}",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "session/branch").ConfigureAwait(false);
            return;
        }

        var newId = $"sess-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24];
        var meta = await SessionIndexStore.BranchAsync(
            _options.SessionDirectory,
            command.SessionId,
            newId,
            command.Title,
            _workspace,
            cancellationToken, boundary, _sessions.GetValueOrDefault(command.SessionId)).ConfigureAwait(false);

        await PushSessionListAsync(connection, null, cancellationToken).ConfigureAwait(false);

        var loaded = await EnsureSessionLoadedAsync(meta.Id, connection, cancellationToken)
            .ConfigureAwait(false);
        if (loaded is not null)
        {
            await connection.SendAsync(new SessionOpenedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = command.RequestId,
                Snapshot = loaded.Snapshot(),
                LatestUsage = loaded.LatestUsageSnapshot(),
                TurnUsages = loaded.TurnUsagesSnapshot(),
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task OpenSessionAsync(
        OpenSessionCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        var runtime = await EnsureSessionLoadedAsync(command.SessionId, connection, cancellationToken)
            .ConfigureAwait(false);
        if (runtime is null)
        {
            await SendErrorAsync(
                connection,
                $"会话不存在：{command.SessionId}",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "session/open").ConfigureAwait(false);
            return;
        }

        await connection.SendAsync(new SessionOpenedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = command.RequestId,
            Snapshot = runtime.Snapshot(),
            LatestUsage = runtime.LatestUsageSnapshot(),
            TurnUsages = runtime.TurnUsagesSnapshot(),
        }, cancellationToken).ConfigureAwait(false);

        await connection.SendAsync(new GoalUpdatedEvent
        {
            Sequence = NextStatusSequence(),
            SessionId = runtime.SessionId,
            Goal = runtime.CurrentGoalSnapshot(),
        }, cancellationToken).ConfigureAwait(false);

        await connection.SendAsync(new JobsListedEvent
        {
            Sequence = NextStatusSequence(),
            SessionId = runtime.SessionId,
            Jobs = runtime.ListJobs(),
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task StartTurnAsync(
        StartTurnCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        if (_composer.NativeAgentExtensions.EnsureFresh())
            await EvictIdleSessionsAsync().ConfigureAwait(false);

        var runtime = await EnsureSessionLoadedAsync(command.SessionId, connection, cancellationToken)
            .ConfigureAwait(false);
        if (runtime is null)
        {
            await SendErrorAsync(
                connection,
                $"会话不存在：{command.SessionId}",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "turn/start").ConfigureAwait(false);
            return;
        }

        if (runtime.IsRunning)
        {
            await SendErrorAsync(
                connection,
                "该会话已有回合在运行。请先取消或等待完成。",
                cancellationToken,
                requestId: command.RequestId,
                reason: CommandFailureReason.Conflict,
                failedMethod: "turn/start")
                .ConfigureAwait(false);
            return;
        }

        await PushStatusAsync(EngineState.Busy, null).ConfigureAwait(false);

        // 回合在后台跑：这条命令不阻塞读循环，否则取消命令永远读不到。
        // 这与 SDK 修过的 "session/prompt 阻塞读循环导致 cancel 无效" 是同一个坑。
        _ = Task.Run(async () =>
        {
            // 回合前后的文件版本快照：右栏"改动" tab 靠它给出真实差异。
            // 在回合开始**之前**拍，因为工具执行期间文件就在变。
            var before = WorkspaceDiff.Capture(runtime.Workspace);

            try
            {
                await runtime.RunTurnAsync(
                    command.Input,
                    evt => connection.SendAsync(evt, CancellationToken.None),
                    cancellationToken,
                    command.UserSkill,
                    command.Attachments).ConfigureAwait(false);
            }
            finally
            {
                await PushWorkspaceChangesAsync(connection, runtime, before, cancellationToken)
                    .ConfigureAwait(false);
                await PushStatusAsync(EngineState.Ready, null).ConfigureAwait(false);
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// 对比快照，把真实差异推给客户端。
    /// </summary>
    /// <remarks>
    /// <b>三处必须写对，否则会静默漏报</b>：
    /// <list type="number">
    /// <item><b>用两份路径的并集重新 Capture</b>：只 Capture 结束时的扫描结果，
    /// 新增文件没有"之前"可比；只 Capture 开始时的清单，新增文件根本不在里面。
    /// 两个方向都漏，所以必须取并集。</item>
    /// <item><b>调用方向是 <c>before.Diff(after)</c></b>：实测反过来会把新增文件
    /// 报成"从审批时存在变为不可见"，方向反了。SDK 的 Diff 语义是
    /// "以调用者为基准，看参数有什么变化"。</item>
    /// <item><b>删除的文件长度会显示 -1</b>：<c>FileVersion.Exists=false</c> 时
    /// 长度是 -1，SDK 的文案会写成"文件长度变化：X（1 → -1）"。
    /// 界面上要能读懂，别让用户以为文件变成 -1 字节。</item>
    /// </list>
    /// <para>
    /// <b>Diff 返回的是变更描述而不是行级差异</b>：<c>FileVersion</c> 只存长度、
    /// 时间、内容哈希，不存原内容——做不到"第几行改成什么"。界面上必须说清。
    /// </para>
    /// </remarks>
    private async Task PushWorkspaceChangesAsync(
        IpcConnection connection, SessionRuntime runtime, WorkspaceDiff.Snapshot before, CancellationToken cancellationToken)
    {
        try
        {
            if (connection.IsClosed) return;
            var changes = WorkspaceDiff.ChangesSince(before);
            var diff = WorkspaceDiff.Describe(changes);
            var files = WorkspaceDiff.DiffFilesSince(before, changes);

            await connection.SendAsync(new WorkspaceChangedEvent
            {
                Sequence = NextStatusSequence(),
                SessionId = runtime.SessionId,
                Diff = diff,
                HasChanges = diff.Length > 0,
                Files = files.Count > 0 ? files : null,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (connection.IsClosed && ex is ObjectDisposedException or IOException)
        {
            // The original client disconnected after TurnCompleted. Never replay the turn.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[host] 推送文件改动失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// <summary>
    /// 推送一条子 agent 状态变化。
    /// </summary>
    /// <remarks>
    /// <b>必须异步投递</b>：本方法由注册表在**锁内**调用，
    /// 里面同步等待注册表的任何方法都会死锁。所以写成即发即忘，
    /// 且自己吞掉异常——推送失败不该影响引擎主流程。
    /// <para>
    /// <b>没有连接就丢弃</b>：单窗口模型下客户端断开后不会有新的观察者，
    /// 攒着再补发没有意义（重新连上时用 <c>subagent/list</c> 拉全量）。
    /// </para>
    /// </remarks>
    private void PushSubagentUpdate(SubagentHandle handle)
    {
        var connection = _client;
        if (connection is null) return;

        _ = Task.Run(async () =>
        {
            try
            {
                // 解析真实的所属 SessionId（不能把 ParentTurnId 冒充 SessionId）
                var resolvedSessionId = ResolveSessionIdForSubagent(handle);
                await connection.SendAsync(new SubagentUpdatedEvent
                {
                    Sequence = NextStatusSequence(),
                    // **推送类事件的 RequestId 必须是 null**（SDK 契约）：
                    // 填一个"最近一次请求"的 id 会让客户端配对到错误的命令。
                    RequestId = null,
                    SessionId = resolvedSessionId,
                    Agent = SubagentProjection.ToProtocol(handle),
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[host] 推送子 agent 状态失败（{handle.Id}）：{ex.Message}");
            }
        });
    }

    private string ResolveSessionIdForSubagent(SubagentHandle handle)
    {
        if (!string.IsNullOrWhiteSpace(handle.ParentTurnId))
        {
            foreach (var (sid, sr) in _sessions)
            {
                if (sr.Turns.Any(t => string.Equals(t.Id, handle.ParentTurnId, StringComparison.Ordinal)))
                    return sid;
            }
        }

        foreach (var (sid, sr) in _sessions)
        {
            if (sr.IsRunning) return sid;
        }

        return _sessions.Keys.FirstOrDefault() ?? string.Empty;
    }

    /// <summary>取一个子 agent 的结果。</summary>
    /// <remarks>
    /// <b>取走即注销</b>：调用 <c>UnregisterAsync</c> 后该子 agent 不再出现在列表里。
    /// 这是 SDK 的语义（结果只能取一次），不是我们加的规则——
    /// 允许重复取会让内存里一直留着已结束的结果。
    /// </remarks>
    private async Task TakeSubagentResultAsync(
        TakeSubagentResultCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var handle = cmd.SubagentId is { Length: > 0 } id ? _subagents.Find(id) : null;
        if (handle?.Result is not { } result)
        {
            var reason = handle is null
                ? $"没有这个子 agent：{cmd.SubagentId}"
                : "该子 agent 还没有结果（仍在运行，或已被取走）。";
            Console.Error.WriteLine($"[host] subagent/result 未命中：{reason}");
            await connection.SendAsync(new SubagentsListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Agents = [.. _subagents.Active().Select(SubagentProjection.ToProtocol)],
                Error = reason,
            }, ct).ConfigureAwait(false);
            return;
        }

        await connection.SendAsync(new SubagentsListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            SessionId = cmd.SessionId,
            Agents = [.. _subagents.Active().Select(SubagentProjection.ToProtocol)],
            Outcome = SubagentProjection.ToProtocol(result),
        }, ct).ConfigureAwait(false);

        await _subagents.UnregisterAsync(result.Id, ct).ConfigureAwait(false);
    }

    /// <summary>取消一个子 agent。</summary>
    /// <remarks>
    /// <b>取消是"请求"不是"立即生效"</b>：置位的是句柄的取消令牌，
    /// 子 agent 在自己的下一个检查点退出。所以这里如实回报当前状态，
    /// 不假装它已经停了。
    /// </remarks>
    private async Task CancelSubagentAsync(
        CancelSubagentCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var handle = cmd.SubagentId is { Length: > 0 } id ? _subagents.Find(id) : null;
        if (handle is null)
        {
            Console.Error.WriteLine($"[host] subagent/cancel 未命中：{cmd.SubagentId}");
            await connection.SendAsync(new SubagentsListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Agents = [.. _subagents.Active().Select(SubagentProjection.ToProtocol)],
                Error = $"没有这个子 agent：{cmd.SubagentId}",
            }, ct).ConfigureAwait(false);
            return;
        }

        Console.Error.WriteLine(
            $"[host] 请求取消子 agent {cmd.SubagentId}" +
            (cmd.Reason is { Length: > 0 } ? $"（{cmd.Reason}）" : ""));

        // 触发取消。句柄会在下一个检查点退出，之后经 Completed 事件回流。
        handle.Cancel();

        await connection.SendAsync(new SubagentsListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            SessionId = cmd.SessionId,
            Agents = [.. _subagents.Active().Select(SubagentProjection.ToProtocol)],
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 切换权限预设。
    /// </summary>
    /// <remarks>
    /// <b>改了预设就真的改审批行为</b>：`_presets` 与 <see cref="CreateApprover"/>
    /// 里 `PresetApprover` 用的是同一个实例，所以下一次工具调用就按新档位裁决。
    /// 这不是"存了个值"，SDK 侧已实测（切到 Never 后审批器不再被问）。
    /// </remarks>
    private async Task SwitchPermissionAsync(
        SwitchPermissionPresetCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            // **SwitchAsync 遇未知键抛异常**（SDK 刻意如此）：
            // 静默无操作会让用户以为切成功了而策略没变——安全方向上是更坏的结果。
            var policy = await PermissionProjection.SwitchAsync(_presets, cmd.Key, ct).ConfigureAwait(false);
            Console.Error.WriteLine($"[host] 权限档位 → {_presets.CurrentKey}（{policy}）");

            // 持久化当前权限预设，重启引擎后自动恢复
            try
            {
                var existing = ProviderConfigStore.Load() ?? new ProviderConfigStore.PersistedProviderConfig();
                ProviderConfigStore.Save(existing with { PermissionPresetKey = _presets.CurrentKey });
            }
            catch (Exception persistEx)
            {
                Console.Error.WriteLine($"[host] 持久化权限预设失败：{persistEx.Message}");
            }
        }
        catch (Exception ex)
        {
            // 失败要说清为什么——"点了没反应"是最难排查的形态。
            // 回给客户端的仍是**真实当前状态**，客户端据此渲染即可。
            Console.Error.WriteLine(
                $"[host] 切换权限到 {cmd.Key} 失败：{ex.GetType().Name}: {ex.Message}。" +
                $"当前仍是 {PermissionProjection.CurrentKey(_presets)}");
        }

        // 无论成败都回当前真实状态：客户端据此渲染，不需要猜
        await connection.SendAsync(new PermissionPresetListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            SessionId = cmd.SessionId,
            State = PermissionProjection.ToProtocol(_presets, cmd.SessionId),
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 建审批器。
    /// </summary>
    /// <param name="connection">IPC 连接，用来把审批推给客户端。</param>
    /// <param name="stopTurn">
    /// "拒绝并停止"时取消回合的动作。为 null 时该档退化为普通拒绝
    /// （审批器会记日志，不让它静默退化）。
    /// </param>
    private IToolApprover CreateApprover(IpcConnection connection, Action? stopTurn = null) =>
        // **层序不能反**（SDK 侧明确要求）：
        //   PermissionPolicyApprover 在外层——它先判"这个工具声明为无访问吗"，
        //     是就直接放行，不再问用户；
        //   PresetApprover 在内层——它按当前预设决定要不要问、怎么问。
        // 反过来写，预设拿不到判断机会，切换就变成空转。
        new PermissionPolicyApprover(
            new PresetApprover(
                BuildIpcApprover(connection, stopTurn),
                _presets));

    private IToolApprover BuildIpcApprover(IpcConnection connection, Action? stopTurn) =>
        new IpcApprover(async (approval, ct) =>
        {
            var pending = new TaskCompletionSource<ApprovalResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            _pendingApprovals[approval.RequestId] = pending;

            await connection.SendAsync(new ApprovalRequestedEvent
            {
                Sequence = NextStatusSequence(),
                Request = approval,
            }, ct).ConfigureAwait(false);

            using var registration = ct.Register(() => pending.TrySetResult(
                new ApprovalResponse(approval.RequestId, ApprovalDecision.Deny, "审批等待被取消。")));

            try
            {
                return await pending.Task.ConfigureAwait(false);
            }
            finally
            {
                _pendingApprovals.TryRemove(approval.RequestId, out _);
            }
        },
        timeout: null,
        stopTurn: _ => stopTurn?.Invoke());

    private Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>> BuildQuestionAsker(
        IpcConnection connection) => async (question, ct) =>
    {
        var pending = new TaskCompletionSource<UserQuestionResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        _pendingQuestions[question.RequestId] = pending;

        await connection.SendAsync(new UserQuestionRequestedEvent
        {
            Sequence = NextStatusSequence(),
            Request = question,
        }, ct).ConfigureAwait(false);

        using var registration = ct.Register(() => pending.TrySetResult(
            new UserQuestionResponse(
                question.RequestId,
                [],
                Cancelled: true,
                CancelReason: "提问等待已取消或超时。")));

        try
        {
            return await pending.Task.ConfigureAwait(false);
        }
        finally
        {
            _pendingQuestions.TryRemove(question.RequestId, out _);
        }
    };

    private Task PushStatusAsync(EngineState state, string? detail)
    {
        var client = _client;
        if (client is null) return Task.CompletedTask;

        var activeModel = string.Equals(_options.Model, "(未配置)", StringComparison.Ordinal)
            ? null
            : _options.Model;

        return client.SendAsync(new EngineStatusEvent
        {
            Sequence = NextStatusSequence(),
            State = state,
            ModelName = activeModel,
            Detail = detail,
        }, CancellationToken.None);
    }

    private Task SendErrorAsync(
        IpcConnection connection,
        string message,
        CancellationToken ct,
        string? requestId = null,
        CommandFailureReason reason = CommandFailureReason.Failed,
        string? failedMethod = null) =>
        connection.SendAsync(new CommandFailedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = requestId,
            Reason = reason,
            Message = message,
            Method = failedMethod,
        }, ct);

    private readonly object _taskStoreGate = new();
    private readonly ConcurrentDictionary<string, byte> _runningScheduledTasks = new(StringComparer.Ordinal);

    private async Task HandleListMemoriesAsync(
        ListMemoriesCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            var ws = !string.IsNullOrWhiteSpace(cmd.Workspace) ? cmd.Workspace : _workspace;
            var items = await _composer.ListMemoriesAsync(ws, ct).ConfigureAwait(false);
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = items,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = [],
                Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleSaveMemoryAsync(
        SaveMemoryCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            var ws = !string.IsNullOrWhiteSpace(cmd.Workspace) ? cmd.Workspace : _workspace;
            var items = await _composer.SaveMemoryAsync(cmd.Key, cmd.Value, cmd.Scope, ws, ct).ConfigureAwait(false);
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = items,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = [],
                Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDeleteMemoryAsync(
        DeleteMemoryCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            var ws = !string.IsNullOrWhiteSpace(cmd.Workspace) ? cmd.Workspace : _workspace;
            var items = await _composer.DeleteMemoryAsync(cmd.ArtifactId, ws, ct).ConfigureAwait(false);
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = items,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new MemoriesListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Items = [],
                Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleSaveMcpServerAsync(
        SaveMcpServerCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(cmd.Server.Name) || string.IsNullOrWhiteSpace(cmd.Server.CommandOrUrl))
                throw new ArgumentException("MCP 服务名称与命令/地址不能为空。");

            var list = McpServerConfigStore.Load().ToList();
            var id = string.IsNullOrWhiteSpace(cmd.Server.Id)
                ? $"mcp-{Guid.NewGuid():N}"[..12]
                : cmd.Server.Id.Trim();
            var normalized = cmd.Server with
            {
                Id = id,
                Name = cmd.Server.Name.Trim(),
                Transport = string.IsNullOrWhiteSpace(cmd.Server.Transport) ? "stdio" : cmd.Server.Transport.Trim().ToLowerInvariant(),
                CommandOrUrl = cmd.Server.CommandOrUrl.Trim(),
            };
            var idx = list.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (idx >= 0) list[idx] = normalized;
            else list.Add(normalized);

            McpServerConfigStore.Save(list);
            await EvictIdleSessionsAsync().ConfigureAwait(false);
            await connection.SendAsync(new McpServersListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Servers = list,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new McpServersListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Servers = McpServerConfigStore.Load(),
                Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDeleteMcpServerAsync(
        DeleteMcpServerCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var list = McpServerConfigStore.Load()
            .Where(s => !string.Equals(s.Id, cmd.Id, StringComparison.Ordinal))
            .ToList();
        McpServerConfigStore.Save(list);
        await EvictIdleSessionsAsync().ConfigureAwait(false);
        await connection.SendAsync(new McpServersListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            Servers = list,
        }, ct).ConfigureAwait(false);
    }

    private async Task EvictIdleSessionsAsync()
    {
        foreach (var (sid, runtime) in _sessions.ToArray())
        {
            if (!runtime.IsRunning && _sessions.TryRemove(sid, out var removed))
                await removed.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleUpdateBuiltInPluginsConfigAsync(
        UpdateBuiltInPluginsConfigCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var current = BuiltInPluginsConfigStore.Load();
        var (updated, error) = BuiltInPluginsConfigStore.ApplyUpdate(current, cmd);
        if (error is not null || updated is null)
        {
            await connection.SendAsync(new BuiltInPluginsConfigEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Config = BuiltInPluginsConfigStore.ToSnapshot(current),
                Saved = false,
                Error = error ?? "内置插件配置校验失败。",
            }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            BuiltInPluginsConfigStore.Save(updated);
            var snapshot = BuiltInPluginsConfigStore.ToSnapshot(updated);

            // 同步子智能体限额到当前引擎选项（开启智能体团队协作时保障并行额度 ≥ 4），并释放空闲会话运行时让配置立即热生效
            var effectiveConcurrency = snapshot.AgentTeamEnabled == true
                ? Math.Max(snapshot.Subagent.MaxActive, 4)
                : snapshot.Subagent.MaxActive;
            _options = _options with
            {
                SubagentMaxDepth = snapshot.Subagent.MaxDepth,
                SubagentMaxConcurrency = effectiveConcurrency,
            };
            foreach (var (sid, runtime) in _sessions.ToArray())
            {
                if (!runtime.IsRunning && _sessions.TryRemove(sid, out var removed))
                    await removed.DisposeAsync().ConfigureAwait(false);
            }

            var enabledExpCount = snapshot.ExperimentalFlags?.Count(kv => kv.Value) ?? 0;
            Console.Error.WriteLine(
                $"[host] 内置插件配置已更新：subagent={snapshot.Subagent.MaxDepth}/{snapshot.Subagent.MaxActive} " +
                $"defaultModel={snapshot.Subagent.DefaultModel ?? "(继承)"}, " +
                $"web={snapshot.WebSearch.SearchProvider}({snapshot.WebSearch.SearchCount})/{snapshot.WebSearch.FetchProvider}, " +
                $"agentLoop={snapshot.AgentLoop.MaxParallelToolCalls}, " +
                $"shell={snapshot.Shell.TimeoutMs}ms/{snapshot.Shell.MaxOutputBytes}B, " +
                $"experimentalEnabled={enabledExpCount}");

            await connection.SendAsync(new BuiltInPluginsConfigEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Config = snapshot,
                Saved = true,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new BuiltInPluginsConfigEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Config = BuiltInPluginsConfigStore.ToSnapshot(current),
                Saved = false,
                Error = $"保存内置插件配置失败：{ex.Message}",
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleImportSessionsAsync(
        ImportSessionsCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        if (!BuiltInPluginsConfigStore.IsExperimentalEnabled("chat-import"))
        {
            await connection.SendAsync(new SessionsImportedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                ImportedCount = 0,
                SessionIds = [],
                Error = "请先在「插件 → 实验性功能」中开启「会话导入」。",
            }, ct).ConfigureAwait(false);
            return;
        }

        var ws = !string.IsNullOrWhiteSpace(cmd.Workspace) && Directory.Exists(cmd.Workspace)
            ? cmd.Workspace
            : _workspace;
        var (ids, err) = await ChatZipImporter.ImportFromZipAsync(
            cmd.ZipPath, _options.SessionDirectory, ws, ct).ConfigureAwait(false);

        await connection.SendAsync(new SessionsImportedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            ImportedCount = ids.Count,
            SessionIds = ids,
            Error = err,
        }, ct).ConfigureAwait(false);

        if (ids.Count > 0)
            await PushSessionListAsync(connection, null, ct).ConfigureAwait(false);
    }

    private async Task HandleCompactSessionAsync(
        CompactSessionCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        _sessions.TryGetValue(cmd.SessionId, out var session);

        if (session is null)
        {
            await connection.SendAsync(new SessionCompactedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Applied = false,
                Error = $"当前未打开会话 {cmd.SessionId}，请先发送消息或打开会话后再执行 /compact。",
            }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            var result = await session.CompactNowAsync(cmd.RequestId, cmd.Instruction, ct).ConfigureAwait(false);
            await connection.SendAsync(result, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new SessionCompactedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Applied = false,
                Error = $"手动压缩上下文失败：{ex.Message}",
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleTranslateTextAsync(
        TranslateTextCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        if (!BuiltInPluginsConfigStore.IsExperimentalEnabled("cot-translation"))
        {
            await connection.SendAsync(new TextTranslatedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                ItemId = cmd.ItemId,
                TargetLanguage = cmd.TargetLanguage,
                Error = "实验性插件「思考过程机器翻译」尚未开启。",
            }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            var res = await _cotTranslator.TranslateAsync(
                text: cmd.Text,
                targetLanguage: cmd.TargetLanguage,
                provider: cmd.Provider,
                sessionId: cmd.SessionId,
                llmFallback: (chunk, lang, token) => _composer.TranslateWithActiveModelAsync(chunk, lang, token),
                cancellationToken: ct).ConfigureAwait(false);

            await connection.SendAsync(new TextTranslatedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                ItemId = cmd.ItemId,
                TranslatedText = res.TranslatedText,
                Provider = res.Provider,
                TargetLanguage = res.TargetLanguage,
                FromCache = res.FromCache,
                Error = res.Ok ? null : (res.Error ?? "翻译失败。"),
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new TextTranslatedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                ItemId = cmd.ItemId,
                TargetLanguage = cmd.TargetLanguage,
                Error = $"思考过程翻译失败：{ex.Message}",
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleTranscribeVoiceAsync(
        TranscribeVoiceCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        if (!BuiltInPluginsConfigStore.IsExperimentalEnabled("voice-input"))
        {
            await connection.SendAsync(new VoiceTranscribedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Error = "实验性插件「语音输入」尚未开启。",
            }, ct).ConfigureAwait(false);
            return;
        }

        var result = await _voiceInput.TranscribeAsync(cmd, NextStatusSequence(), ct).ConfigureAwait(false);
        await connection.SendAsync(result, ct).ConfigureAwait(false);
    }

    private async Task HandleSearchSessionsAsync(
        SearchSessionsCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var query = cmd.Query?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            await connection.SendAsync(new SessionsSearchedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Query = string.Empty,
                Hits = [],
                HasMore = false,
            }, ct).ConfigureAwait(false);
            return;
        }

        var maxHits = Math.Clamp(cmd.Limit, 1, 100);
        var merged = new List<DougongDesktop.Ipc.SessionSearchHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // 先检索内存中已打开的活跃会话（其磁盘 JSONL 由单写者句柄独占锁定，直接查内存不漏命中）
        foreach (var runtime in _sessions.Values)
        {
            ct.ThrowIfCancellationRequested();
            string? snippet = null;
            foreach (var turn in runtime.Turns)
            {
                foreach (var item in turn.Items)
                {
                    snippet = item switch
                    {
                        UserMessageItem u => SessionIndexStore.ExtractContextSnippet(u.Text, query),
                        AssistantMessageItem a => SessionIndexStore.ExtractContextSnippet(a.Text, query),
                        ToolCallItem t => SessionIndexStore.ExtractContextSnippet(t.ResultText, query),
                        _ => null,
                    };
                    if (snippet is not null) break;
                }
                if (snippet is not null) break;
            }
            if (snippet is not null && seen.Add(runtime.SessionId))
                merged.Add(new DougongDesktop.Ipc.SessionSearchHit(runtime.SessionId, snippet));
        }

        var (diskHits, diskHasMore) = await SessionIndexStore.SearchContentAsync(
            _options.SessionDirectory, query, maxHits, ct).ConfigureAwait(false);
        var hasMore = diskHasMore;
        foreach (var hit in diskHits)
        {
            if (!seen.Add(hit.SessionId)) continue;
            if (merged.Count >= maxHits)
            {
                hasMore = true;
                break;
            }
            merged.Add(hit);
        }

        await connection.SendAsync(new SessionsSearchedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            Query = query,
            Hits = merged.Take(maxHits).ToArray(),
            HasMore = hasMore || merged.Count > maxHits,
        }, ct).ConfigureAwait(false);
    }

    private async Task HandleExportSessionLogAsync(
        ExportSessionLogCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var safeId = cmd.SessionId?.Trim() ?? string.Empty;
        var wantJsonl = string.Equals(cmd.Format, "jsonl", StringComparison.OrdinalIgnoreCase);
        var defaultName = wantJsonl ? $"{safeId}.jsonl" : $"session-{safeId}.zip";
        if (string.IsNullOrWhiteSpace(safeId)
            || safeId.Contains('/') || safeId.Contains('\\') || safeId.Contains("..", StringComparison.Ordinal))
        {
            await connection.SendAsync(new SessionLogExportedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = safeId,
                FileName = wantJsonl ? "session.jsonl" : "session.zip",
                Error = "无效的会话标识。",
            }, ct).ConfigureAwait(false);
            return;
        }

        var hasLive = _sessions.TryGetValue(safeId, out var liveRuntime);
        var path = SessionIndexStore.JsonlPath(_options.SessionDirectory, safeId);
        if (!hasLive && !File.Exists(path))
        {
            await connection.SendAsync(new SessionLogExportedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = safeId,
                FileName = defaultName,
                Error = "当前会话尚未写入磁盘日志文件。",
            }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            (byte[] zipBytes, int entryCount, string mainJsonl) exported;
            try
            {
                exported = await SessionIndexStore.ExportSessionZipAsync(
                    _options.SessionDirectory, safeId, ct).ConfigureAwait(false);
            }
            catch (IOException) when (hasLive && liveRuntime is not null)
            {
                // 活动会话的 JsonlAgentStore 持有单写者独占锁时，从实时会话快照导出完整 ZIP
                exported = await SessionIndexStore.ExportLiveTurnsZipAsync(
                    _options.SessionDirectory, safeId, liveRuntime.Turns, ct).ConfigureAwait(false);
            }
            catch (FileNotFoundException) when (hasLive && liveRuntime is not null)
            {
                exported = await SessionIndexStore.ExportLiveTurnsZipAsync(
                    _options.SessionDirectory, safeId, liveRuntime.Turns, ct).ConfigureAwait(false);
            }

            if (wantJsonl)
            {
                await connection.SendAsync(new SessionLogExportedEvent
                {
                    Sequence = NextStatusSequence(),
                    RequestId = cmd.RequestId,
                    SessionId = safeId,
                    FileName = $"{safeId}.jsonl",
                    Content = exported.mainJsonl,
                }, ct).ConfigureAwait(false);
                return;
            }

            await connection.SendAsync(new SessionLogExportedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = safeId,
                FileName = $"session-{safeId}.zip",
                Content = exported.mainJsonl,
                ZipBase64 = Convert.ToBase64String(exported.zipBytes),
                ArchiveEntryCount = exported.entryCount,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new SessionLogExportedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                SessionId = safeId,
                FileName = defaultName,
                Error = $"读取 Session 日志失败：{ex.Message}",
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleSaveScheduledTaskAsync(
        SaveScheduledTaskCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(cmd.Task.Name) || string.IsNullOrWhiteSpace(cmd.Task.Prompt))
                throw new ArgumentException("任务名称与执行提示词不能为空。");

            List<ScheduledTaskInfo> updated;
            lock (_taskStoreGate)
            {
                updated = [.. ScheduledTaskStore.Load()];
                var id = string.IsNullOrWhiteSpace(cmd.Task.Id)
                    ? $"task-{Guid.NewGuid():N}"[..13]
                    : cmd.Task.Id.Trim();
                var normalized = cmd.Task with
                {
                    Id = id,
                    Name = cmd.Task.Name.Trim(),
                    Prompt = cmd.Task.Prompt.Trim(),
                    Workspace = string.IsNullOrWhiteSpace(cmd.Task.Workspace) ? _workspace : cmd.Task.Workspace.Trim(),
                    IntervalMinutes = Math.Clamp(cmd.Task.IntervalMinutes, 1, 10080),
                };
                var idx = updated.FindIndex(t => string.Equals(t.Id, id, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    var latest = updated[idx];
                    updated[idx] = normalized with { LastRunAt = latest.LastRunAt,
                        LastRunSessionId = latest.LastRunSessionId, LastStatus = latest.LastStatus };
                }
                else updated.Add(normalized);
                ScheduledTaskStore.Save(updated);
            }

            await connection.SendAsync(new ScheduledTasksListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Tasks = updated,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await connection.SendAsync(new ScheduledTasksListedEvent
            {
                Sequence = NextStatusSequence(),
                RequestId = cmd.RequestId,
                Tasks = ScheduledTaskStore.Load(),
                Error = ex.Message,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDeleteScheduledTaskAsync(
        DeleteScheduledTaskCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        List<ScheduledTaskInfo> updated;
        lock (_taskStoreGate)
        {
            updated = [.. ScheduledTaskStore.Load()
                .Where(t => !string.Equals(t.Id, cmd.Id, StringComparison.Ordinal))];
            ScheduledTaskStore.Save(updated);
        }

        await connection.SendAsync(new ScheduledTasksListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            Tasks = updated,
        }, ct).ConfigureAwait(false);
    }

    private async Task HandleRunScheduledTaskAsync(
        RunScheduledTaskCommand cmd, IpcConnection connection, CancellationToken ct)
    {
        var task = ScheduledTaskStore.Load()
            .FirstOrDefault(t => string.Equals(t.Id, cmd.Id, StringComparison.Ordinal));
        if (task is null)
        {
            await SendErrorAsync(
                connection,
                $"定时任务不存在：{cmd.Id}",
                ct,
                requestId: cmd.RequestId,
                reason: CommandFailureReason.Invalid,
                failedMethod: "task/run").ConfigureAwait(false);
            return;
        }

        _ = Task.Run(() => ExecuteScheduledTaskAsync(task, CancellationToken.None));
        await connection.SendAsync(new ScheduledTasksListedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = cmd.RequestId,
            Tasks = ScheduledTaskStore.Load(),
        }, ct).ConfigureAwait(false);
    }

    private async Task RunScheduledTaskLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!_composer.IsConfigured) continue;
                var now = DateTimeOffset.Now;
                var dueTasks = ScheduledTaskStore.Load()
                    .Where(t => t.Enabled
                        && (t.LastRunAt is null
                            ? (t.FirstRunAt is null || now >= t.FirstRunAt.Value)
                            : now - t.LastRunAt.Value >= TimeSpan.FromMinutes(Math.Max(1, t.IntervalMinutes))))
                    .ToArray();

                foreach (var task in dueTasks)
                    _ = Task.Run(() => ExecuteScheduledTaskAsync(task, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主退出时正常结束调度循环
        }
    }

    private async Task ExecuteScheduledTaskAsync(ScheduledTaskInfo task, CancellationToken ct)
    {
        if (!_runningScheduledTasks.TryAdd(task.Id, 0)) return;
        try
        {
            if (!_composer.IsConfigured)
            {
                UpdateTaskRunRecord(task.Id, DateTimeOffset.Now, null, "跳过：模型未配置");
                await BroadcastScheduledTasksAsync().ConfigureAwait(false);
                return;
            }

            var sessionId = $"sess-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24];
            var workspace = !string.IsNullOrWhiteSpace(task.Workspace) && Directory.Exists(task.Workspace)
                ? task.Workspace
                : _workspace;
            var title = $"[定时] {task.Name}";

            UpdateTaskRunRecord(task.Id, DateTimeOffset.Now, sessionId, "运行中");
            await BroadcastScheduledTasksAsync().ConfigureAwait(false);

            SessionRuntime? created = null;
            var approver = _client is { } activeConn
                ? CreateApprover(activeConn, () => created?.Cancel())
                : new PermissionPolicyApprover(new PresetApprover(new DenyAllApprover(), _presets));

            var runtime = await _composer.CreateAsync(
                sessionId,
                title,
                workspace,
                approver,
                evt => _client is { } c ? c.SendAsync(evt, CancellationToken.None) : Task.CompletedTask,
                NextStatusSequence,
                _options.ContextWindowTokens,
                _options.MaxOutputTokens,
                _subagents,
                ct).ConfigureAwait(false);

            created = runtime;
            _sessions[sessionId] = runtime;

            if (_client is { } connBefore)
                await PushSessionListAsync(connBefore, null, CancellationToken.None).ConfigureAwait(false);

            await runtime.RunTurnAsync(
                task.Prompt,
                evt => _client is { } c ? c.SendAsync(evt, CancellationToken.None) : Task.CompletedTask,
                ct).ConfigureAwait(false);

            var status = runtime.Turns.LastOrDefault()?.Status switch
            {
                TurnStatus.Completed => "已完成",
                TurnStatus.Cancelled => "已取消",
                _ => "失败，请查看执行会话",
            };
            UpdateTaskRunRecord(task.Id, DateTimeOffset.Now, sessionId, status);
            await BroadcastScheduledTasksAsync().ConfigureAwait(false);
            if (_client is { } connAfter)
                await PushSessionListAsync(connAfter, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[host] 定时任务 {task.Name} 执行失败：{ex.Message}");
            UpdateTaskRunRecord(task.Id, DateTimeOffset.Now, null, $"失败：{ex.Message}");
            await BroadcastScheduledTasksAsync().ConfigureAwait(false);
        }
        finally
        {
            _runningScheduledTasks.TryRemove(task.Id, out _);
        }
    }

    private void UpdateTaskRunRecord(string taskId, DateTimeOffset runAt, string? sessionId, string status)
    {
        lock (_taskStoreGate)
        {
            var list = ScheduledTaskStore.Load().ToList();
            var idx = list.FindIndex(t => string.Equals(t.Id, taskId, StringComparison.Ordinal));
            if (idx < 0) return;
            list[idx] = list[idx] with
            {
                LastRunAt = runAt,
                LastRunSessionId = sessionId ?? list[idx].LastRunSessionId,
                LastStatus = status,
            };
            ScheduledTaskStore.Save(list);
        }
    }

    private Task BroadcastScheduledTasksAsync()
    {
        var conn = _client;
        if (conn is null) return Task.CompletedTask;
        return conn.SendAsync(new ScheduledTasksListedEvent
        {
            Sequence = NextStatusSequence(),
            Tasks = ScheduledTaskStore.Load(),
        }, CancellationToken.None);
    }

    /// <summary>无客户端连接时定时任务遇到需审批操作自动按拒绝处理，绝不静默越权。</summary>
    private sealed class DenyAllApprover : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(
            ToolApprovalRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ToolApprovalDecision.Deny("定时任务后台运行无在线审批客户端，已拒绝高风险操作。"));
    }

    private long NextStatusSequence() => Interlocked.Increment(ref _statusSequence);

    private static string Truncate(string line) =>
        line.Length <= 120 ? line : line[..120] + "…";

    /// <summary>
    /// M4 安全代理：DSH Sidecar 插件发来的反向 <c>ctx.shell.exec</c> 请求必须同时通过工作区边界检查与权限档位裁决（fail-closed）。
    /// </summary>
    private async Task<object> ExecuteDshPluginShellAsync(
        string command, string cwd, int timeoutMs, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("命令不能为空。");

        var root = Path.GetFullPath(_workspace);
        var targetCwd = string.IsNullOrWhiteSpace(cwd) ? root : Path.GetFullPath(cwd);
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetCwd.Equals(root, StringComparison.OrdinalIgnoreCase)
            && !targetCwd.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"拒绝在工作区之外执行 DSH 插件命令：{cwd}");
        }

        // 只读权限档位下绝不放行任何 Shell 执行（fail-closed）
        if (string.Equals(_presets.CurrentKey, "read-only", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("当前处于只读权限档位，已拒绝 DSH 插件的 Shell 执行请求。");

        var shellBin = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
        var shellArgs = OperatingSystem.IsWindows() ? new[] { "/c", command } : new[] { "-c", command };
        var res = await ProcessDshPackageRunner.Instance.RunAsync(
            shellBin,
            shellArgs,
            targetCwd,
            null,
            TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 1000, 120_000)),
            ct).ConfigureAwait(false);

        return new { exitCode = res.ExitCode, output = res.Output, timedOut = res.TimedOut };
    }

    private async Task ReloadDshSidecarAndRefreshIdleSessionsAsync(
        IpcConnection connection,
        CancellationToken ct,
        bool restartSidecar = false)
    {
        await _dshSidecar.ReloadAsync(ct, restartProcess: restartSidecar).ConfigureAwait(false);

        // 热重载：释放空闲会话，使其下次发言立即绑定最新的 DSH 插件工具与系统提示词
        foreach (var (sid, runtime) in _sessions.ToArray())
        {
            if (!runtime.IsRunning && _sessions.TryRemove(sid, out var removed))
                await removed.DisposeAsync().ConfigureAwait(false);
        }

        try
        {
            await connection.SendAsync(new SkillsListedEvent
            {
                Sequence = NextStatusSequence(),
                Skills = SessionComposer.DiscoverSkills(_workspace, _dshSidecar, _composer.NativeAgentExtensions),
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        await _dshSidecar.DisposeAsync().ConfigureAwait(false);
        _dshMarket.Dispose();
        _connectionGate.Dispose();
    }
}
