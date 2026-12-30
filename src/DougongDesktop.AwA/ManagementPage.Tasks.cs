using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string _workspace = "";
    private string? _sessionId;
    private ClientCommand? _taskRequest;
    private CancellationTokenSource? _poll;

    private void OpenTaskSection()
    {
        if (_section is Section.Trajectory or Section.Fleet)
        {
            if (Model.Connected) Model.ListAgents();
            Refresh();
            return;
        }
        if (!Model.Connected) { Status("连接引擎后可刷新任务中心"); return; }
        switch (_section)
        {
            case Section.Sessions:
                _fields["import-dir"] = _workspace;
                break;
            case Section.Automation: RequestProject(new ListScheduledTasksCommand { RequestId = Id() }); break;
            case Section.Handoffs: Handoff("list"); break;
            case Section.Decisions:
                ResetDecisionFilters();
                Decision("list");
                break;
            case Section.Jobs:
                Model.ListJobs();
                if (_sessionId != null) StartPolling();
                break;
            case Section.Agents: Model.ListAgents(); break;
        }
        Refresh();
    }

    private void TaskContent(List<Node> content)
    {
        content.Add(TaskContextBar());
        if (_section == Section.Handoffs) Handoffs(content);
        else if (_section == Section.Decisions) Decisions(content);
        else if (_section == Section.Sessions) SessionData(content);
        else if (_section == Section.Automation) Automation(content);
        else if (Model.Current == null)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.MessageSquare,
                Title = "请先打开会话。",
                Description = "后台任务、子智能体、智能体编队与会话轨迹隶属于具体会话，请返回打开或新建会话后再查看。"
            });
        }
        else if (_section == Section.Fleet) Fleet(content, Model.Current);
        else if (_section == Section.Trajectory) Trajectory(content, Model.Current);
        else if (_section == Section.Jobs) Jobs(content);
        else Agents(content);
    }

    private void ReceiveProject(ServerEvent reply)
    {
        if (!WorkspaceCatalog.PathComparer.Equals(Model.Workspace, _workspace) || Model.Current?.Id != _sessionId)
        {
            _taskRequest = null;
            _pending = null;
            return;
        }
        switch (reply)
        {
            case ScheduledTasksListedEvent listing when _section == Section.Automation:
                ApplyAutomation(listing);
                break;
            case CommandFailedEvent failed:
                _review = null;
                Status(failed.Message);
                break;
            case SessionOpenedEvent when _taskRequest is TaskHandoffCommand { Operation: "resume" }:
                Close?.Invoke();
                break;
            case TaskHandoffsEvent result when WorkspaceCatalog.PathComparer.Equals(result.Workspace, _workspace) && _taskRequest is TaskHandoffCommand handoff:
                ApplyHandoff(result, handoff);
                break;
            case ProjectMemoriesEvent result when WorkspaceCatalog.PathComparer.Equals(result.Workspace, _workspace) && _taskRequest is ProjectMemoryCommand memory:
                ApplyDecision(result, memory);
                break;
            default:
                _taskRequest = null;
                _pending = null;
                Status("收到未预期的引擎响应，请刷新重试");
                return;
        }
        _taskRequest = null;
        _pending = null;
        Refresh();
    }

    private void RequestProject(ClientCommand command)
    {
        if (Busy || Model.Opening || !WorkspaceCatalog.PathComparer.Equals(_workspace, Model.Workspace) || Model.Current?.Id != _sessionId) return;
        _taskRequest = command;
        if (command is TaskHandoffCommand { Operation: "resume" } resume)
        {
            _pending = resume.RequestId;
            _confirmDialog = null;
            Progress("正在重新核验交接…");
            Model.Resume(resume);
        }
        else Send(command);
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll?.Dispose();
        _poll = null;
    }

    private void StartPolling()
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        _poll = new();
        var token = _poll.Token;
        _ = PollAsync();
        async Task PollAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                    dispatcher.Post(() =>
                    {
                        if (token.IsCancellationRequested || Model.Current is not { } session ||
                            session.Id != _sessionId || !Model.Connected || Model.Opening) return;
                        Model.PollJobs(session);
                    });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private readonly Ref<Element> _jobActions = new();
    private string? _revealedJob;

    private void Jobs(List<Node> content)
    {
        var tasks = Model.Current!.Tasks;
        var entries = tasks.Jobs.Entries;
        var runningCount = tasks.Jobs.RunningCount;
        var totalCount = tasks.Jobs.TotalCount;
        var problemCount = entries.Count(e =>
            e.Info.State == BackgroundJobState.Rejected ||
            (e.Info.State == BackgroundJobState.Finished && e.Info.ExitCode is not (null or 0)));

        var summaryNodes = new List<Node> { TaskBadge($"共 {totalCount} 个") };
        if (runningCount > 0)
            summaryNodes.Add(TaskBadge($"运行中 {runningCount}", BadgeVariant.Warning, showDot: true));
        if (problemCount > 0)
            summaryNodes.Add(TaskBadge($"异常退出 {problemCount}", BadgeVariant.Danger));

        var toolbarRows = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-split",
                Children =
                [
                    new Div { Class = "dg-plugin-row", Children = [.. summaryNodes] },
                    runningCount > 0 && Model.Connected
                        ? new StatusDot
                        {
                            Tone = StatusDotTone.Info,
                            Pulse = true,
                            ShowLabel = true,
                            Label = "每 2 秒自动同步",
                            Size = StatusDotSize.Sm
                        }
                        : Note("展开条目可查看流式输出，运行中任务可随时终止。")
                ]
            }
        };
        content.Add(TaskToolbarBar([.. toolbarRows]));

        if (!Model.Connected)
            content.Add(new Alert { Tone = AlertTone.Warning, Description = "引擎未连接，后台任务状态与流式输出已暂停同步。" });
        if (tasks.JobError != null)
            content.Add(new Alert { Tone = AlertTone.Danger, Title = "后台任务操作异常", Description = tasks.JobError });
        if (tasks.JobRequest != null && totalCount > 0)
        {
            content.Add(new StatusDot
            {
                Tone = StatusDotTone.Info,
                Pulse = true,
                ShowLabel = true,
                Label = "正在同步后台任务…",
                Size = StatusDotSize.Sm
            });
        }

        if (totalCount == 0)
        {
            if (tasks.JobRequest != null)
            {
                content.Add(TaskInsetPanel(new StatusDot
                {
                    Tone = StatusDotTone.Info,
                    Pulse = true,
                    ShowLabel = true,
                    Label = "正在读取后台任务…",
                    Size = StatusDotSize.Sm
                }));
            }
            else
            {
                content.Add(new EmptyState
                {
                    Icon = DesktopIcons.Terminal,
                    Title = "本会话暂无后台任务",
                    Description = "当智能体执行构建、测试或长耗时后台命令时，任务进度与流式输出会显示在此。"
                });
            }
            return;
        }

        var runningEntries = entries.Where(e => e.Info.State == BackgroundJobState.Running).ToArray();
        var historyEntries = entries.Where(e => e.Info.State != BackgroundJobState.Running).ToArray();

        if (runningEntries.Length > 0 && historyEntries.Length > 0)
        {
            content.Add(TaskSubGroupLabel("运行中", runningEntries.Length));
            foreach (var entry in runningEntries) content.Add(BuildJobCard(entry, tasks));
            content.Add(TaskSubGroupLabel("已结束", historyEntries.Length));
            foreach (var entry in historyEntries) content.Add(BuildJobCard(entry, tasks));
        }
        else
        {
            foreach (var entry in entries) content.Add(BuildJobCard(entry, tasks));
        }
    }

    private Card BuildJobCard(BackgroundJobEntry entry, SessionTasks tasks)
    {
        var job = entry.Info;
        var running = job.State == BackgroundJobState.Running;
        var reading = tasks.Reading(job.Id);

        var badges = new List<Node>
        {
            TaskBadge(BackgroundJobStore.FormatState(job), JobStateBadgeVariant(job), showDot: running),
            TaskBadge(BackgroundJobStore.FormatBytes(job.TotalBytes))
        };

        var actions = new List<Node>
        {
            TaskIconBtn(
                entry.IsExpanded ? DesktopIcons.ChevronDown : DesktopIcons.ChevronRight,
                entry.IsExpanded ? "收起输出" : "查看输出",
                () =>
                {
                    var expanded = tasks.Jobs.ToggleExpanded(job.Id);
                    _revealedJob = expanded ? job.Id : null;
                    if (expanded) Model.ReadOutput(job.Id);
                    RefreshContent();
                    if (expanded) RevealResult(_jobActions, precedingSpace: 144);
                },
                "job-expand",
                ariaExpanded: entry.IsExpanded)
        };
        if (entry.IsExpanded)
        {
            actions.Add(TaskIconBtn(
                DesktopIcons.RefreshCw,
                "读取最新输出",
                () => Model.ReadOutput(job.Id),
                "job-read",
                disabled: !Model.Connected || reading,
                loading: reading));
        }
        if (running)
        {
            actions.Add(Confirm("stop-" + job.Id, "停止任务", () => Model.StopJob(job.Id),
                !Model.Connected || tasks.JobRequest != null, danger: true, subject: $"后台任务 {job.Id}"));
        }

        var actionRow = Row([.. actions]);
        if (entry.IsExpanded && _revealedJob == job.Id) actionRow.Ref = _jobActions;
        var rows = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children =
                [
                    TaskMonoText(job.Id),
                    CopyIconBtn(job.Id, $"复制任务 ID {job.Id}"),
                    Note($"发起方 {job.Owner} · {job.StartedAt:MM-dd HH:mm}")
                ]
            },
            actionRow
        };

        if (!string.IsNullOrWhiteSpace(job.Diagnostic))
            rows.Add(new Alert { Tone = AlertTone.Warning, Description = job.Diagnostic });

        if (entry.IsExpanded)
        {
            var outputHeaderLeft = new List<Node> { Note("流式输出") };
            if (job.OmittedBytes > 0)
                outputHeaderLeft.Add(TaskBadge($"已省略 {BackgroundJobStore.FormatBytes(job.OmittedBytes)}", BadgeVariant.Warning));

            var outputHeaderNodes = new List<Node>
            {
                new Div { Class = "dg-plugin-row", Children = [.. outputHeaderLeft] }
            };
            if (entry.Output.Length > 0)
                outputHeaderNodes.Add(CopyIconBtn(entry.Output, "复制任务输出"));

            rows.Add(TaskInsetPanel(
                new Div { Class = "dg-plugin-split", Children = [.. outputHeaderNodes] },
                ExpandableTextBlock("job-out:" + job.Id, entry.Output.Length > 0 ? entry.Output : "暂无输出", "220px", mono: true)));
        }

        var card = TaskCard(
            job.Command,
            DesktopIcons.Terminal,
            badges: badges,
            accentIcon: running,
            monoTitle: true,
            body: [.. rows]);
        card.Key = job.Id;
        return card;
    }

    private void Agents(List<Node> content)
    {
        var tasks = Model.Current!.Tasks;
        var activeAgents = tasks.Agents.Values
            .OrderBy(a => a.State == SubagentRunState.Running ? 0 : 1)
            .ThenByDescending(a => a.StartedAt)
            .ToArray();
        var claimedResults = tasks.Results.Values.ToArray();
        var runningCount = activeAgents.Count(a => a.State == SubagentRunState.Running);
        var readyCount = activeAgents.Length - runningCount;

        var summaryBadges = new List<Node>
        {
            TaskBadge($"运行中 {runningCount}", runningCount > 0 ? BadgeVariant.Warning : BadgeVariant.Secondary, showDot: runningCount > 0),
            TaskBadge($"待领取 {readyCount}", readyCount > 0 ? BadgeVariant.Success : BadgeVariant.Secondary),
            TaskBadge($"已领取 {claimedResults.Length}")
        };

        content.Add(TaskToolbarBar(
            new Div
            {
                Class = "dg-plugin-split",
                Children =
                [
                    new Div { Class = "dg-plugin-row", Children = [.. summaryBadges] },
                    Row(
                        TaskIconBtn(DesktopIcons.Users, "智能体编队", () => Open(Section.Fleet), ghost: true),
                        TaskIconBtn(DesktopIcons.SlidersHorizontal, "子智能体参数", () => Open(Section.Subagent), ghost: true))
                ]
            },
            Note("列表来自引擎的共享注册表。领取结果后引擎会移除该条目，结果保留在本次打开的会话中。")));

        if (!Model.Connected)
            content.Add(new Alert { Tone = AlertTone.Warning, Description = "引擎未连接，重新连接后可刷新最新子智能体注册表。" });
        if (tasks.AgentError != null)
            content.Add(new Alert { Tone = AlertTone.Danger, Title = "子智能体操作异常", Description = tasks.AgentError });
        if (tasks.AgentRequest != null && (activeAgents.Length > 0 || claimedResults.Length > 0))
        {
            content.Add(new StatusDot
            {
                Tone = StatusDotTone.Info,
                Pulse = true,
                ShowLabel = true,
                Label = "正在同步子智能体…",
                Size = StatusDotSize.Sm
            });
        }

        if (activeAgents.Length == 0 && claimedResults.Length == 0)
        {
            if (tasks.AgentRequest != null)
            {
                content.Add(TaskInsetPanel(new StatusDot
                {
                    Tone = StatusDotTone.Info,
                    Pulse = true,
                    ShowLabel = true,
                    Label = "正在读取子智能体…",
                    Size = StatusDotSize.Sm
                }));
            }
            else
            {
                content.Add(new EmptyState
                {
                    Icon = DesktopIcons.Brain,
                    Title = "暂无子智能体",
                    Description = "当主会话委派并行任务给子智能体时，运行状态与待领取结果会显示在此。"
                });
            }
            return;
        }

        if (activeAgents.Length > 0)
        {
            content.Add(TaskSubGroupLabel("当前注册表", activeAgents.Length));
            foreach (var agent in activeAgents)
                content.Add(BuildActiveAgentCard(agent, tasks));
        }

        if (claimedResults.Length > 0)
        {
            content.Add(TaskSubGroupLabel("本次会话已领取结果", claimedResults.Length));
            foreach (var result in claimedResults)
                content.Add(BuildClaimedAgentCard(result));
        }
    }

    private Card BuildActiveAgentCard(SubagentInfo agent, SessionTasks tasks)
    {
        var running = agent.State == SubagentRunState.Running;
        var title = string.IsNullOrWhiteSpace(agent.Label) ? agent.Id : agent.Label;
        var badges = new List<Node>
        {
            TaskBadge(AgentState(agent.State), AgentStateBadgeVariant(agent.State), showDot: running)
        };
        if (agent.ToolRounds is { } rounds)
            badges.Add(TaskBadge($"工具 {rounds} 轮"));

        var card = TaskCard(
            title,
            DesktopIcons.Brain,
            badges: badges,
            accentIcon: running,
            body:
            [
                new Div
                {
                    Class = "dg-plugin-row",
                    Children =
                    [
                        TaskMonoText(agent.Id),
                        CopyIconBtn(agent.Id, $"复制子智能体 ID {agent.Id}"),
                        Note($"{agent.StartedAt:MM-dd HH:mm} · 来源回合 {agent.ParentTurnId ?? "未知"} · 工具轮次 {agent.ToolRounds?.ToString() ?? "未知"}")
                    ]
                },
                Row(Confirm((running ? "cancel-" : "take-") + agent.Id, running ? "取消运行" : "领取结果",
                    () => { if (running) Model.CancelAgent(agent.Id); else Model.TakeResult(agent.Id); },
                    !Model.Connected || tasks.AgentRequest != null, danger: running))
            ]);
        card.Key = "agent:" + agent.Id;
        return card;
    }

    private Card BuildClaimedAgentCard(SubagentOutcome result)
    {
        var badges = new List<Node>
        {
            TaskBadge("已领取", BadgeVariant.Success),
            TaskBadge(AgentState(result.State), AgentStateBadgeVariant(result.State)),
            TaskBadge($"工具轮次 {result.ToolRounds}")
        };

        var body = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children =
                [
                    TaskMonoText(result.Id),
                    CopyIconBtn(result.Id, $"复制子智能体 ID {result.Id}")
                ]
            }
        };

        if (!string.IsNullOrWhiteSpace(result.Diagnostic))
            body.Add(new Alert { Tone = AlertTone.Warning, Description = result.Diagnostic });

        if (!string.IsNullOrWhiteSpace(result.Text))
        {
            body.Add(TaskInsetPanel(
                new Div
                {
                    Class = "dg-plugin-split",
                    Children =
                    [
                        Note("返回内容"),
                        CopyIconBtn(result.Text, $"复制子智能体 {result.Id} 结果")
                    ]
                },
                ExpandableTextBlock("agent-res:" + result.Id, result.Text, "200px")));
        }
        else
        {
            body.Add(Note("该子智能体未返回正文内容。"));
        }

        var card = TaskCard(
            $"已领取 · {result.Id}",
            DesktopIcons.FileText,
            badges: badges,
            body: [.. body]);
        card.Key = "result:" + result.Id;
        return card;
    }

    private static string AgentState(SubagentRunState state) => state switch
    {
        SubagentRunState.Running => "运行中", SubagentRunState.Completed => "已完成",
        SubagentRunState.Cancelled => "已取消", _ => "失败"
    };

    private static BadgeVariant JobStateBadgeVariant(BackgroundJobInfo job) => job.State switch
    {
        BackgroundJobState.Running => BadgeVariant.Warning,
        BackgroundJobState.Finished when job.ExitCode is null or 0 => BadgeVariant.Success,
        BackgroundJobState.Finished => BadgeVariant.Danger,
        BackgroundJobState.Rejected => BadgeVariant.Warning,
        _ => BadgeVariant.Secondary
    };

    private static BadgeVariant AgentStateBadgeVariant(SubagentRunState state) => state switch
    {
        SubagentRunState.Running => BadgeVariant.Warning,
        SubagentRunState.Completed => BadgeVariant.Success,
        SubagentRunState.Cancelled => BadgeVariant.Secondary,
        _ => BadgeVariant.Danger
    };

    // ── 任务中心本地排版辅助（独立命名避免 partial 冲突，复用 --dg-* / --arc-* 与 DesktopIcons）──

    private Div TaskContextBar()
    {
        var workspaceText = string.IsNullOrWhiteSpace(_workspace) ? "未选择工作区" : _workspace;
        var sessionTitle = Model.Current?.Title ?? "未打开会话";

        var pathNode = new Div
        {
            Style = "flex:1 1 auto;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);",
            Children = [new Text(workspaceText)]
        };
        pathNode.Attributes["title"] = workspaceText;

        var workspaceCluster = new List<Node>
        {
            new Div
            {
                Style = "display:inline-flex;align-items:center;flex-shrink:0;color:var(--dg-muted);",
                Children = [new Icon { Document = DesktopIcons.Folder, Size = DesktopIcons.HintSize }]
            },
            pathNode
        };
        if (!string.IsNullOrWhiteSpace(_workspace))
        {
            workspaceCluster.Add(new Div
            {
                Style = "display:inline-flex;align-items:center;flex-shrink:0;",
                Children = [CopyIconBtn(_workspace, "复制工作区路径")]
            });
        }

        var sessionNode = new Div
        {
            Style = "flex:0 1 auto;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:var(--arc-type-sm);color:var(--dg-muted);",
            Children = [new Text(sessionTitle)]
        };
        sessionNode.Attributes["title"] = sessionTitle;

        var sessionCluster = new List<Node>
        {
            new Div
            {
                Style = "display:inline-flex;align-items:center;flex-shrink:0;color:var(--dg-muted);",
                Children = [new Icon { Document = DesktopIcons.MessageSquare, Size = DesktopIcons.HintSize }]
            },
            sessionNode
        };
        if (Model.Current is { Running: true })
        {
            sessionCluster.Add(new Div
            {
                Style = "display:inline-flex;align-items:center;flex-shrink:0;",
                Children = [TaskBadge("回合运行中", BadgeVariant.Warning, showDot: true)]
            });
        }

        return new Div
        {
            Class = "dg-admin-item",
            Style = "background-color:var(--dg-subtle);padding:var(--dg-space-1) var(--dg-space-3);gap:var(--dg-space-1);min-width:0;",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-1) var(--dg-space-3);min-width:0;",
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:nowrap;gap:var(--dg-space-2);flex:1 1 220px;min-width:0;max-width:100%;",
                            Children = [.. workspaceCluster]
                        },
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:nowrap;gap:var(--dg-space-2);min-width:0;max-width:100%;",
                            Children = [.. sessionCluster]
                        }
                    ]
                }
            ]
        };
    }

    private static Div TaskToolbarBar(params Node[] children) =>
        new()
        {
            Class = "dg-admin-item",
            Style = "padding:var(--dg-space-2) var(--dg-space-3);gap:var(--dg-space-2);min-width:0;",
            Children = [.. children]
        };

    private void TaskDataPlaceholder(List<Node> content, SvgDocument icon, string emptyTitle)
    {
        if (Busy)
        {
            content.Add(new Card
            {
                Class = "dg-admin-skeleton-card",
                Children =
                [
                    new CardContent
                    {
                        Children =
                        [
                            Box("dg-admin-stack",
                                new Skeleton { Shape = SkeletonShape.Text, Lines = 3, IsLoading = true, Class = "dg-admin-skeleton" },
                                Note("正在加载…"))
                        ]
                    }
                ]
            });
            return;
        }
        if (!Model.Connected)
        {
            content.Add(new EmptyState
            {
                Icon = icon,
                Title = "引擎未连接",
                Description = "引擎未连接，重新连接后可刷新。"
            });
            return;
        }
        content.Add(new EmptyState
        {
            Icon = icon,
            Title = emptyTitle,
            Description = "暂未加载数据，可点击上方「刷新」重试。"
        });
    }

    private static Badge TaskBadge(string text, BadgeVariant variant = BadgeVariant.Secondary, bool showDot = false) =>
        new() { Variant = variant, ShowDot = showDot, Children = [new Text(text)] };

    private static Button TaskIconBtn(
        SvgDocument icon,
        string text,
        Action action,
        string css = "",
        bool primary = false,
        bool disabled = false,
        bool danger = false,
        bool ghost = false,
        bool loading = false,
        string? ariaLabel = null,
        bool? ariaExpanded = null,
        bool? ariaPressed = null)
    {
        AttributeDictionary? rest = null;
        if (ariaLabel is not null || ariaExpanded is not null || ariaPressed is not null)
        {
            rest = new AttributeDictionary();
            if (ariaLabel is not null) rest["aria-label"] = ariaLabel;
            if (ariaExpanded is { } expanded) rest["aria-expanded"] = expanded ? "true" : "false";
            if (ariaPressed is { } pressed) rest["aria-pressed"] = pressed ? "true" : "false";
        }
        return new Button
        {
            Class = css,
            Variant = danger ? ButtonVariant.Danger : primary ? ButtonVariant.Primary : ghost ? ButtonVariant.Ghost : ButtonVariant.Secondary,
            Disabled = disabled,
            IsLoading = loading,
            Rest = rest,
            Children = [new Icon { Document = icon, Size = DesktopIcons.HintSize }, new Text(text)],
            OnClick = _ => action()
        };
    }

    private static Div TaskIconBadge(SvgDocument icon, bool accent = false) =>
        new()
        {
            Class = accent ? "dg-plugin-icon dg-plugin-accent" : "dg-plugin-icon",
            Children = [new Icon { Document = icon, Size = DesktopIcons.ActionSize }]
        };

    private static Div TaskSubGroupLabel(string title, int count) =>
        new()
        {
            Class = "dg-plugin-row",
            Children = [Note(title), TaskBadge(count.ToString())]
        };

    private static Card TaskCard(
        string title,
        SvgDocument? icon = null,
        string? description = null,
        IReadOnlyList<Node>? badges = null,
        bool accentIcon = false,
        bool monoTitle = false,
        params Node[] body)
    {
        var titleChildren = new List<Node>();
        if (icon is not null) titleChildren.Add(TaskIconBadge(icon, accent: accentIcon));
        var titleText = new Div
        {
            Style = monoTitle
                ? "font-family:var(--dg-font-mono);font-size:var(--dg-body-size);overflow-wrap:anywhere;min-width:0;"
                : "overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(title)]
        };
        titleChildren.Add(new CardTitle { Children = [titleText] });
        if (badges is { Count: > 0 }) titleChildren.AddRange(badges);

        var headerChildren = new List<Node>
        {
            new Div { Class = "dg-plugin-row", Children = [.. titleChildren] }
        };
        if (!string.IsNullOrWhiteSpace(description))
            headerChildren.Add(new CardDescription { Children = [new Text(description)] });

        return new Card
        {
            Children =
            [
                new CardHeader { Children = [.. headerChildren] },
                new CardContent
                {
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;flex-direction:column;gap:var(--dg-space-2);min-width:0;",
                            Children = [.. body]
                        }
                    ]
                }
            ]
        };
    }

    private static Div TaskBodyText(string text) =>
        new()
        {
            Style = "font-size:var(--dg-body-size);color:var(--dg-foreground);white-space:pre-wrap;overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(text)]
        };

    private static Div TaskMonoText(string text) =>
        new()
        {
            Style = "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(text)]
        };

    private static Div TaskFactLine(string label, string value, bool mono = false, Node? trailing = null)
    {
        var items = new List<Node>
        {
            Note(label + " ·"),
            new Div
            {
                Style = mono
                    ? "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;"
                    : "font-size:var(--arc-type-sm);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
                Children = [new Text(value)]
            }
        };
        if (trailing is not null) items.Add(trailing);
        return new Div { Class = "dg-plugin-row", Children = [.. items] };
    }

    private static Div TaskInsetPanel(params Node[] children) =>
        new()
        {
            Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-subtle);min-width:0;",
            Children = [.. children]
        };

    private static Div TaskQuoteBlock(string text) =>
        new()
        {
            Style = "padding:var(--dg-space-2) var(--dg-space-3);border-left:2px solid var(--dg-border);background-color:var(--dg-background);border-radius:var(--dg-space-1);font-size:var(--arc-type-xs);color:var(--dg-foreground);white-space:pre-wrap;overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(text)]
        };

    private static Div TaskLabeledSection(string label, string text, bool mono = false) =>
        new()
        {
            Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);min-width:0;",
            Children =
            [
                Note(label),
                mono ? TaskMonoText(text) : TaskBodyText(text)
            ]
        };

    private static Div TaskLabeledList(string label, IReadOnlyList<string> items, bool mono = false) =>
        new()
        {
            Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);min-width:0;",
            Children =
            [
                Note(label),
                .. items.Select(item => (Node)new Div
                {
                    Style = mono
                        ? "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;"
                        : "font-size:var(--dg-body-size);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
                    Children = [new Text("• " + item)]
                })
            ]
        };
}
