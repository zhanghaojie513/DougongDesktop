using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private readonly Ref<Element> _handoffDetail = new();
    private HandoffEntryInfo? _handoff;
    private HandoffInspectionInfo? _review;
    private bool _accepted;
    private bool CanProject => Model.Connected && !Model.Opening && !Busy;

    private void Handoff(string operation, HandoffEntryInfo? entry = null, HandoffContentInfo? content = null)
    {
        if (operation == "resume" && (_review == null || NeedsAcceptance && !_accepted)) return;
        RequestProject(new TaskHandoffCommand
        {
            RequestId = Id(), Workspace = _workspace, Operation = operation,
            SourceSessionId = operation == "prepare" ? _sessionId : entry?.Content.SourceSessionId,
            HandoffId = entry?.HandoffId, Revision = entry?.Revision ?? 0, Content = content,
            ReviewToken = operation == "resume" ? _review?.ReviewToken : null,
            AcceptDifferences = operation == "resume" && _accepted
        });
    }

    private bool NeedsAcceptance => _review is { } report && (report.Warnings.Count != 0 || report.Differences.Count != 0);

    private void ApplyHandoff(TaskHandoffsEvent reply, TaskHandoffCommand command)
    {
        _review = null;
        _accepted = false;
        if (reply.Error != null) { Status(reply.Error); return; }
        var selected = reply.Selected;
        if (selected != null && (!DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(selected.Workspace, _workspace) ||
            command.HandoffId != null && selected.HandoffId != command.HandoffId ||
            command.Operation is "inspect" or "load" && selected.Revision != command.Revision))
        {
            Status("交接修订不匹配，请刷新。");
            return;
        }
        _formDirty = false;
        _data = reply;
        _handoff = selected;
        if (selected != null)
        {
            if (command.Operation == "inspect" && selected.State == "committed") _review = reply.Inspection;
            var c = selected.Content;
            _fields["handoff-goal"] = c.Goal;
            _fields["handoff-criteria"] = string.Join('\n', c.CompletionCriteria);
            _fields["handoff-progress"] = c.Progress;
            _fields["handoff-next"] = c.NextStep;
            _fields["handoff-remaining"] = string.Join('\n', c.RemainingWork);
            _fields["handoff-blockers"] = string.Join('\n', c.Blockers);
            _fields["handoff-files"] = string.Join('\n', c.ReferencedFiles);
            _fields["handoff-notrun"] = string.Join('\n', c.Checks.Where(x => x.Status == "notrun").Select(x => x.Command));
            _fields["handoff-decisions"] = string.Join('\n', c.Decisions.Select(x => $"{x.DecisionId}@{x.Revision}"));
        }
        Status(command.Operation switch
        {
            "prepare" when selected?.State == "draft" => "草稿已生成，请核对来源和下一步。",
            "save-draft" when selected?.State == "draft" => "交接草稿已保存。",
            _ => ""
        });
        if (selected != null && command.Operation is "load" or "prepare") RevealResult(_handoffDetail);
    }

    private string[] Lines(string key) => Get(key).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private void SaveHandoff(bool commit)
    {
        if (_handoff is not { State: "draft" } draft) return;
        var links = new List<HandoffDecisionInfo>();
        foreach (var line in Lines("handoff-decisions"))
        {
            var at = line.LastIndexOf('@');
            if (at <= 0 || !int.TryParse(line[(at + 1)..], out var revision) || revision < 1)
            {
                Status("关联决策请填写 决策ID@正整数修订号，每行一条。");
                return;
            }
            links.Add(new(line[..at].Trim(), revision));
        }
        var content = draft.Content with
        {
            Goal = Get("handoff-goal"), CompletionCriteria = Lines("handoff-criteria"),
            Progress = Get("handoff-progress"), NextStep = Get("handoff-next"),
            RemainingWork = Lines("handoff-remaining"), Blockers = Lines("handoff-blockers"),
            ReferencedFiles = Lines("handoff-files"), Decisions = links,
            Checks = [..draft.Content.Checks.Where(c => c.Status != "notrun"),
                ..Lines("handoff-notrun").Select(cmd => new HandoffCheckInfo(cmd, "notrun"))]
        };
        Handoff(commit ? "commit" : "save-draft", draft, content);
    }

    private void Link(HandoffEntryInfo item)
    {
        if (Model.Current is not { Running: false } session || !session.Context.CanPreview) return;
        session.Context.LinkHandoff(new(item.HandoffId, item.Revision));
        ShowContext?.Invoke();
    }

    private void Handoffs(List<Node> content)
    {
        var loaded = _data as TaskHandoffsEvent;
        var items = loaded is null
            ? []
            : loaded.Items.Where(i => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(i.Workspace, _workspace)).ToArray();

        var summaryBadges = new List<Node>();
        if (loaded is not null)
        {
            var committedCount = items.Count(i => i.State == "committed");
            var draftCount = items.Length - committedCount;
            summaryBadges.Add(TaskBadge($"已确认 {committedCount}", committedCount > 0 ? BadgeVariant.Success : BadgeVariant.Secondary));
            if (draftCount > 0)
                summaryBadges.Add(TaskBadge($"草稿 {draftCount}", BadgeVariant.Warning));
        }

        var readinessHint = !Model.Connected
            ? "引擎未连接，重新连接后可生成或核验交接。"
            : Model.Current is null
                ? "请先打开要交接的会话，再生成交接草稿。"
                : Model.Current.Running
                    ? "请等待当前回合结束再生成草稿。"
                    : "可基于当前会话生成草稿，或从下方选择已确认交接核验后在新会话接续。";

        var toolbarTop = new List<Node>
        {
            TaskIconBtn(
                DesktopIcons.SquarePen,
                "生成交接草稿",
                () => GuardUnsaved("生成新草稿将放弃当前未保存的修改。", () => Handoff("prepare")),
                "handoff-prepare",
                primary: true,
                disabled: !CanProject || Model.Current is not { Running: false })
        };
        toolbarTop.AddRange(summaryBadges);

        content.Add(TaskToolbarBar(
            new Div { Class = "dg-plugin-row", Children = [.. toolbarTop] },
            Note(readinessHint)));

        if (_handoff is { } selected) HandoffDetail(content, selected);

        if (loaded is null)
        {
            TaskDataPlaceholder(content, DesktopIcons.GitBranch, "暂未加载数据");
            return;
        }

        if (items.Length == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.GitBranch,
                Title = "工作区暂无交接",
                Description = "点击上方「生成交接草稿」，审阅并确认后即可在新会话中核验接续或关联到任务上下文。"
            });
            return;
        }

        content.Add(TaskSubGroupLabel("交接记录", items.Length));

        foreach (var item in items)
        {
            var isSelected = _handoff is { } current &&
                current.HandoffId == item.HandoffId &&
                current.Revision == item.Revision;
            content.Add(BuildHandoffItemCard(item, isSelected));
        }
    }

    private Card BuildHandoffItemCard(HandoffEntryInfo item, bool isSelected)
    {
        var isCommitted = item.State == "committed";
        var badges = new List<Node>
        {
            TaskBadge($"v{item.Revision}"),
            TaskBadge(HandoffStateLabel(item.State), HandoffStateVariant(item.State), showDot: true)
        };
        if (isSelected) badges.Add(TaskBadge("当前查看", BadgeVariant.Secondary));

        var actions = new List<Node>
        {
            TaskIconBtn(
                DesktopIcons.FileText,
                "查看交接",
                () => GuardUnsaved("切换交接将放弃当前未保存的修改。", () => Handoff("load", item)),
                "handoff-load",
                disabled: !CanProject)
        };
        if (isCommitted)
        {
            actions.Add(TaskIconBtn(
                DesktopIcons.ShieldCheck,
                "检查后接续",
                () => GuardUnsaved("检查其他交接将放弃当前未保存的修改。", () => Handoff("inspect", item)),
                "handoff-inspect",
                disabled: !CanProject));
            actions.Add(TaskIconBtn(
                DesktopIcons.Paperclip,
                "关联到当前任务",
                () => GuardUnsaved("关联交接并离开页面将放弃未保存的修改。", () => Link(item)),
                "handoff-link",
                ghost: true,
                disabled: !CanProject || Model.Current is not { Running: false, Context.CanPreview: true }));
        }

        var metaParts = new List<string>
        {
            $"原会话 {item.Content.SourceSessionId}",
            item.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm")
        };
        if (!string.IsNullOrWhiteSpace(item.Branch)) metaParts.Add(item.Branch);
        if (item.Content.Checks.Count > 0) metaParts.Add($"{item.Content.Checks.Count} 项检查");

        var body = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children =
                [
                    TaskMonoText($"{item.HandoffId}@{item.Revision}"),
                    CopyIconBtn($"{item.HandoffId}@{item.Revision}", $"复制交接引用 {item.HandoffId}@{item.Revision}"),
                    Note(string.Join(" · ", metaParts))
                ]
            }
        };

        if (!string.IsNullOrWhiteSpace(item.Content.NextStep))
            body.Add(TaskFactLine("下一步", item.Content.NextStep));

        body.Add(Row([.. actions]));

        var card = TaskCard(
            string.IsNullOrWhiteSpace(item.Content.Goal) ? $"{item.HandoffId}@{item.Revision}" : item.Content.Goal,
            DesktopIcons.GitBranch,
            badges: badges,
            accentIcon: isSelected || isCommitted,
            body: [.. body]);
        card.Key = $"{item.HandoffId}@{item.Revision}";
        return card;
    }

    private void HandoffDetail(List<Node> content, HandoffEntryInfo item)
    {
        var c = item.Content;
        var isDraft = item.State == "draft";

        if (_review is { } report)
            content.Add(BuildHandoffReviewCard(item, report));

        var detailActions = new List<Node>();
        if (isDraft)
        {
            detailActions.Add(TaskIconBtn(DesktopIcons.Save, "保存草稿", () => SaveHandoff(false), "handoff-save", disabled: !CanProject));
            detailActions.Add(Confirm("commit", "提交交接", () => SaveHandoff(true), !CanProject, subject: $"{item.HandoffId}@{item.Revision}"));
        }
        detailActions.Add(TaskIconBtn(
            DesktopIcons.X,
            "收起详情",
            () => GuardUnsaved("收起详情将放弃当前未保存的修改。", () =>
            {
                _handoff = null;
                _review = null;
                _accepted = false;
                _formDirty = false;
                RefreshContent();
            }),
            "handoff-close",
            ghost: true,
            disabled: Busy));

        var metaFacts = new List<Node>
        {
            TaskFactLine("交接引用", $"{item.HandoffId}@{item.Revision}", mono: true,
                trailing: CopyIconBtn($"{item.HandoffId}@{item.Revision}", "复制交接引用")),
            TaskFactLine("原会话", c.SourceSessionId, mono: true),
            TaskFactLine("Git 快照", $"{item.Branch ?? "未知分支"} · {item.HeadCommit ?? "无 Git 提交"} · {item.CapturedAt:g}", mono: true)
        };
        if (item.Files.Count > 0)
            metaFacts.Add(TaskLabeledList($"记录文件（{item.Files.Count}）", item.Files, mono: true));

        var detailBody = new List<Node>
        {
            Row([.. detailActions]),
            TaskInsetPanel([.. metaFacts])
        };

        if (isDraft)
        {
            detailBody.Add(Note("列表字段每行填写一项。已执行检查与来源证据会原样保留。"));
            detailBody.Add(Field("handoff-goal", "目标", multiline: true));
            detailBody.Add(Field("handoff-criteria", "完成条件（每行一项）", multiline: true));
            detailBody.Add(Field("handoff-progress", "进度", multiline: true));
            detailBody.Add(Field("handoff-next", "下一步", multiline: true));
            detailBody.Add(Field("handoff-remaining", "剩余工作（每行一项）", multiline: true));
            detailBody.Add(Field("handoff-blockers", "阻塞事项（每行一项）", multiline: true));
            detailBody.Add(Field("handoff-files", "引用文件（每行一项）", multiline: true));
            detailBody.Add(Field("handoff-notrun", "尚未执行的检查（每行一项）", multiline: true));
            detailBody.Add(Field("handoff-decisions", "关联决策 · ID@修订号（每行一项）", multiline: true));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(c.Goal))
                detailBody.Add(TaskLabeledSection("目标", c.Goal));
            if (c.CompletionCriteria.Count > 0)
                detailBody.Add(TaskLabeledList("完成条件", c.CompletionCriteria));
            if (!string.IsNullOrWhiteSpace(c.Progress))
                detailBody.Add(TaskLabeledSection("进度", c.Progress));
            if (!string.IsNullOrWhiteSpace(c.NextStep))
                detailBody.Add(TaskLabeledSection("下一步", c.NextStep));
            if (c.RemainingWork.Count > 0)
                detailBody.Add(TaskLabeledList("剩余工作", c.RemainingWork));
            if (c.Blockers.Count > 0)
                detailBody.Add(TaskLabeledList("阻塞事项", c.Blockers));
            if (c.ReferencedFiles.Count > 0)
                detailBody.Add(TaskLabeledList("引用文件", c.ReferencedFiles, mono: true));
            var notRunChecks = c.Checks.Where(x => x.Status == "notrun").Select(x => x.Command).ToArray();
            if (notRunChecks.Length > 0)
                detailBody.Add(TaskLabeledList("尚未执行的检查", notRunChecks, mono: true));
            if (c.Decisions.Count > 0)
                detailBody.Add(TaskLabeledList("关联决策", c.Decisions.Select(d => $"{d.DecisionId}@{d.Revision}").ToArray(), mono: true));
        }

        var detail = Box("handoff-detail", TaskCard(
            $"{item.HandoffId}@{item.Revision}",
            DesktopIcons.FileText,
            string.IsNullOrWhiteSpace(c.Goal) ? null : c.Goal,
            badges:
            [
                TaskBadge($"v{item.Revision}"),
                TaskBadge(HandoffStateLabel(item.State), HandoffStateVariant(item.State), showDot: true)
            ],
            accentIcon: !isDraft,
            body: [.. detailBody]));
        detail.Ref = _handoffDetail;
        content.Add(detail);

        var executedChecks = c.Checks.Where(x => x.Status != "notrun").ToArray();
        if (executedChecks.Length > 0 || c.Sources.Count > 0)
        {
            var evidenceNodes = new List<Node>();
            if (executedChecks.Length > 0)
            {
                evidenceNodes.Add(TaskSubGroupLabel("原会话检查记录", executedChecks.Length));
                foreach (var check in executedChecks)
                {
                    var checkRows = new List<Node>
                    {
                        new Div
                        {
                            Class = "dg-plugin-row",
                            Children =
                            [
                                TaskBadge(HandoffCheckLabel(check.Status), HandoffCheckVariant(check.Status)),
                                TaskMonoText(check.Command)
                            ]
                        },
                        Note(check.Evidence?.Reference ?? "无来源证据")
                    };
                    if (!string.IsNullOrWhiteSpace(check.Evidence?.Excerpt))
                        checkRows.Add(TaskQuoteBlock(check.Evidence.Excerpt));
                    evidenceNodes.Add(Box("dg-admin-item", [.. checkRows]));
                }
            }
            if (c.Sources.Count > 0)
            {
                evidenceNodes.Add(TaskSubGroupLabel("来源证据", c.Sources.Count));
                foreach (var source in c.Sources)
                {
                    var refNodes = new List<Node> { TaskMonoText(source.Reference) };
                    if (!string.IsNullOrWhiteSpace(source.Reference))
                        refNodes.Add(CopyIconBtn(source.Reference, "复制来源引用"));
                    var sourceRows = new List<Node>
                    {
                        new Div { Class = "dg-plugin-row", Children = [.. refNodes] }
                    };
                    if (!string.IsNullOrWhiteSpace(source.Excerpt))
                        sourceRows.Add(TaskQuoteBlock(source.Excerpt));
                    evidenceNodes.Add(Box("dg-admin-item", [.. sourceRows]));
                }
            }

            content.Add(TaskCard(
                "历史检查与来源证据",
                DesktopIcons.ShieldCheck,
                "原会话的检查结果不会在接续前自动重跑。",
                badges:
                [
                    TaskBadge($"{executedChecks.Length} 项检查"),
                    TaskBadge($"{c.Sources.Count} 条来源")
                ],
                body: [.. evidenceNodes]));
        }
    }

    private Card BuildHandoffReviewCard(HandoffEntryInfo item, HandoffInspectionInfo report)
    {
        var badges = new List<Node>();
        if (NeedsAcceptance)
        {
            if (report.Differences.Count > 0)
                badges.Add(TaskBadge($"{report.Differences.Count} 项变化", BadgeVariant.Warning, showDot: true));
            if (report.Warnings.Count > 0)
                badges.Add(TaskBadge($"{report.Warnings.Count} 项待核实", BadgeVariant.Danger, showDot: true));
        }
        else
        {
            badges.Add(TaskBadge("状态一致", BadgeVariant.Success, showDot: true));
        }

        var body = new List<Node>();
        var diffIdx = 0;
        foreach (var diff in report.Differences)
            body.Add(new Alert { Key = $"diff:{diffIdx++}", Tone = AlertTone.Warning, Description = "变化 · " + diff });
        var warnIdx = 0;
        foreach (var warning in report.Warnings)
            body.Add(new Alert { Key = $"warn:{warnIdx++}", Tone = AlertTone.Danger, Description = "待核实 · " + warning });
        if (!NeedsAcceptance)
        {
            body.Add(new Alert
            {
                Tone = AlertTone.Success,
                Description = "未发现文件与 Git 状态差异。"
            });
        }

        var reviewActions = new List<Node>();
        if (NeedsAcceptance)
        {
            reviewActions.Add(TaskIconBtn(
                _accepted ? DesktopIcons.ShieldCheck : DesktopIcons.TriangleAlert,
                _accepted ? "已确认差异，点击撤销" : "我已查看差异与待核实事项",
                () => { _accepted = !_accepted; Refresh(); },
                "handoff-accept",
                disabled: Busy,
                ariaPressed: _accepted));
        }
        reviewActions.Add(TaskIconBtn(
            DesktopIcons.ArrowUp,
            "新建会话并接续",
            () => Handoff("resume", item),
            "handoff-resume",
            primary: true,
            disabled: !CanProject || !Model.CanStartSession || Model.Configuring || NeedsAcceptance && !_accepted));

        body.Add(Row([.. reviewActions]));

        return TaskCard(
            "接续前检查",
            DesktopIcons.ShieldCheck,
            "历史命令不会自动重跑。接续后会在新会话中启动首轮。",
            badges: badges,
            accentIcon: !NeedsAcceptance || _accepted,
            body: [.. body]);
    }

    private static string HandoffStateLabel(string state) => state == "draft" ? "草稿" : "已确认";

    private static BadgeVariant HandoffStateVariant(string state) =>
        state == "draft" ? BadgeVariant.Warning : BadgeVariant.Success;

    private static string HandoffCheckLabel(string status) => status switch
    {
        "passed" => "历史通过",
        "failed" => "历史失败",
        "notrun" => "未执行",
        _ => status
    };

    private static BadgeVariant HandoffCheckVariant(string status) => status switch
    {
        "passed" => BadgeVariant.Success,
        "failed" => BadgeVariant.Danger,
        _ => BadgeVariant.Warning
    };
}
