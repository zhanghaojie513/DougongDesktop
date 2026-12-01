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
    private readonly ConcurrentDictionary<string, SessionRuntime> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ApprovalResponse>> _pendingApprovals =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<UserQuestionResponse>> _pendingQuestions =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly string _workspace;
    private long _statusSequence;

    private IpcConnection? _client;

    private readonly EngineOptions _options;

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
    private readonly SubagentRegistry _subagents = new(maxDepth: 3, maxConcurrent: 4);

    public IpcServer(SessionComposer composer, EngineOptions options, string workspace)
    {
        _composer = composer;
        _options = options;
        _workspace = workspace;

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

        try
        {
            await PushStatusAsync(EngineState.Ready, null).ConfigureAwait(false);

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

                    // 客户端走了：所有等待中的审批立即按"拒绝"结案，
                    // 不让它们挂到超时才失败。
                    foreach (var pending in _pendingApprovals)
                    {
                        pending.Value.TrySetResult(
                            new ApprovalResponse(pending.Key, ApprovalDecision.Deny, "客户端已断开。"));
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
            command = json.Deserialize<ClientCommand>(DesktopProtocol.Json);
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
                case ListSessionsCommand:
                    await connection.SendAsync(new SessionListedEvent
                    {
                        Sequence = NextStatusSequence(),
                        Sessions = [.. _sessions.Values
                            .Select(s => s.Summary())
                            .OrderByDescending(s => s.UpdatedAt)],
                    }, cancellationToken).ConfigureAwait(false);
                    break;

                case CreateSessionCommand create:
                    await CreateSessionAsync(create, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case OpenSessionCommand open:
                    await OpenSessionAsync(open, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case SubmitFeedbackCommand feedback:
                    // 反馈只落本地诊断，不进模型历史、不改变会话状态。
                    // 它是产品改进数据，不是 agent 运行的一部分。
                    Console.Error.WriteLine(
                        $"[host] 反馈：{feedback.ItemId} → {feedback.Rating}" +
                        (feedback.Reason is { Length: > 0 } ? $"（{feedback.Reason}）" : ""));
                    break;

                case ListModelsCommand:
                    await connection.SendAsync(BuildModelsEvent(), cancellationToken)
                        .ConfigureAwait(false);
                    break;

                case ListDirectoryCommand list:
                    await ListDirectoryAsync(list, connection, cancellationToken).ConfigureAwait(false);
                    break;

                case ReadFileCommand readFile:
                    await ReadFileAsync(readFile, connection, cancellationToken).ConfigureAwait(false);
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
                    if (_sessions.TryGetValue(goalCmd.SessionId, out var goalSession))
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
                    if (_sessions.TryGetValue(listJobs.SessionId, out var listJobsSession))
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
                    if (_sessions.TryGetValue(readJob.SessionId, out var readJobSession))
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
                    break;

                case StopJobCommand stopJob:
                    if (_sessions.TryGetValue(stopJob.SessionId, out var stopJobSession))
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
                    break;

                case ListSkillsCommand listSkills:
                    try
                    {
                        var ws = !string.IsNullOrWhiteSpace(listSkills.Workspace) && Directory.Exists(listSkills.Workspace)
                            ? listSkills.Workspace
                            : _workspace;
                        var skills = SessionComposer.DiscoverSkills(ws);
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

                default:
                    await SendErrorAsync(
                        connection, $"未实现的命令：{command.GetType().Name}", cancellationToken)
                        .ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            await SendErrorAsync(
                connection, $"{command.GetType().Name} 失败：{ex.Message}", cancellationToken)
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

        foreach (var (providerId, preset) in ProviderCatalog.AllPresets
                     .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            providers.Add(providerId);

            foreach (var m in preset.Models)
            {
                models.Add(new ModelInfo(
                    providerId,
                    m.Id,
                    m.ContextWindow,
                    m.MaxOutputTokens,
                    m.SupportsReasoning));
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

    private async Task CreateSessionAsync(
        CreateSessionCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        var sessionId = $"sess-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..24];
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
            askUserQuestion: BuildQuestionAsker(connection)).ConfigureAwait(false);

        created = runtime;
        _sessions[sessionId] = runtime;

        await connection.SendAsync(new SessionOpenedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = command.RequestId,
            Snapshot = runtime.Snapshot(),
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task OpenSessionAsync(
        OpenSessionCommand command, IpcConnection connection, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(command.SessionId, out var runtime))
        {
            await SendErrorAsync(
                connection, $"会话不存在：{command.SessionId}", cancellationToken).ConfigureAwait(false);
            return;
        }

        await connection.SendAsync(new SessionOpenedEvent
        {
            Sequence = NextStatusSequence(),
            RequestId = command.RequestId,
            Snapshot = runtime.Snapshot(),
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
        if (!_sessions.TryGetValue(command.SessionId, out var runtime))
        {
            await SendErrorAsync(
                connection, $"会话不存在：{command.SessionId}", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (runtime.IsRunning)
        {
            await SendErrorAsync(
                connection, "该会话已有回合在运行。请先取消或等待完成。", cancellationToken)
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
                    cancellationToken, command.UserSkill).ConfigureAwait(false);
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
                await connection.SendAsync(new SubagentUpdatedEvent
                {
                    Sequence = NextStatusSequence(),
                    // **推送类事件的 RequestId 必须是 null**（SDK 契约）：
                    // 填一个"最近一次请求"的 id 会让客户端配对到错误的命令。
                    RequestId = null,
                    SessionId = handle.ParentTurnId ?? string.Empty,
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

        return client.SendAsync(new EngineStatusEvent
        {
            Sequence = NextStatusSequence(),
            State = state,
            ModelName = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_MODEL"),
            Detail = detail,
        }, CancellationToken.None);
    }

    private Task SendErrorAsync(IpcConnection connection, string message, CancellationToken ct) =>
        connection.SendAsync(new EngineStatusEvent
        {
            Sequence = NextStatusSequence(),
            State = EngineState.Ready,
            Detail = message,
        }, ct);

    private long NextStatusSequence() => Interlocked.Increment(ref _statusSequence);

    private static string Truncate(string line) =>
        line.Length <= 120 ? line : line[..120] + "…";

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _connectionGate.Dispose();
    }
}
