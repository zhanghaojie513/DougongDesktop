using AwA.Arc;
using AwAUI.UI;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string? _decision;
    private int _revision;
    private string _decisionQuery = "";
    private string _decisionFilter = "";
    private static readonly (string Key, string Label)[] DecisionFields =
    [
        ("decision-title", "标题"), ("decision-text", "决策"), ("decision-reason", "原因与范围"),
        ("decision-source", "来源引用"), ("decision-excerpt", "原文摘录")
    ];

    private void ResetDecisionFilters()
    {
        _decisionQuery = "";
        _decisionFilter = "";
    }

    private void SetDecisionFilter(string query, string filter)
    {
        _decisionQuery = query;
        _decisionFilter = filter;
        RefreshContent();
    }

    private bool MatchesDecisionFilter(ProjectDecisionInfo item)
    {
        if (_decisionFilter.Length > 0 && !string.Equals(item.State, _decisionFilter, StringComparison.Ordinal))
            return false;
        var query = _decisionQuery.Trim();
        if (query.Length == 0) return true;
        return item.Content.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Content.Decision.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Content.Rationale.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Content.SourceReference.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.DecisionId.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void Decision(string operation, ProjectDecisionInfo? item = null, ProjectDecisionDraft? draft = null) =>
        RequestProject(new ProjectMemoryCommand
        {
            RequestId = Id(), Workspace = _workspace, Operation = operation, Draft = draft,
            DecisionId = item?.DecisionId ?? _decision, ExpectedRevision = item?.Revision ?? (draft == null ? 0 : _revision)
        });

    private void ApplyDecision(ProjectMemoriesEvent reply, ProjectMemoryCommand command)
    {
        if (reply.Error != null) { Status(reply.Error); return; }
        if (command.Operation == "history")
        {
            var latest = reply.History?.Where(x => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(x.Workspace, _workspace) && x.DecisionId == command.DecisionId)
                .MaxBy(x => x.Revision);
            if (latest == null) { Status("没有匹配的决策修订。"); return; }
            EditDecision(latest);
        }
        else { _decision = null; _formDirty = false; }
        _data = reply;
        Status(command.Operation == "save" ? "已保存候选修订，审核后启用。" : "");
    }

    private void EditDecision(ProjectDecisionInfo? item)
    {
        _confirmDialog = null;
        _formDirty = false;
        _decision = item?.DecisionId ?? "decision-" + Id();
        _revision = item?.Revision ?? 0;
        var c = item?.Content;
        _fields["decision-title"] = c?.Title ?? "";
        _fields["decision-text"] = c?.Decision ?? "";
        _fields["decision-reason"] = c?.Rationale ?? "";
        _fields["decision-source"] = c?.SourceReference ?? "";
        _fields["decision-excerpt"] = c?.SourceExcerpt ?? "";
        Status("");
    }

    private void SaveDecision()
    {
        if (DecisionFields.Any(f => Get(f.Key).Length == 0)) { Status("请填写完整的决策、原因和来源证据。"); return; }
        Decision("save", draft: new(Get("decision-title"), Get("decision-text"), Get("decision-reason"),
            Get("decision-source"), Get("decision-excerpt")));
    }

    private static string StateName(string state) => state switch
    {
        "candidate" => "待审核", "enabled" => "已启用", "revoked" => "已停用", _ => state
    };

    private static BadgeVariant DecisionStateVariant(string state) => state switch
    {
        "enabled" => BadgeVariant.Success,
        "candidate" => BadgeVariant.Warning,
        _ => BadgeVariant.Secondary
    };

    private void Decisions(List<Node> content)
    {
        if (_decision != null)
        {
            var isNew = _revision == 0;
            var editorBadges = new List<Node>
            {
                isNew
                    ? TaskBadge("新决策", BadgeVariant.Warning)
                    : TaskBadge($"基于 v{_revision}", BadgeVariant.Warning)
            };

            content.Add(TaskCard(
                isNew ? "新增项目决策" : "修订项目决策",
                DesktopIcons.SquarePen,
                "保存后会生成待审核的候选修订；审核启用后才会在工作区上下文中生效。",
                badges: editorBadges,
                accentIcon: true,
                body:
                [
                    Row(
                        TaskIconBtn(DesktopIcons.Save, "保存候选修订", SaveDecision, "decision-save", primary: true, disabled: !CanProject),
                        TaskIconBtn(DesktopIcons.X, "关闭编辑", () => GuardUnsaved("关闭编辑将放弃未保存的修改。", () =>
                        {
                            _decision = null;
                            _formDirty = false;
                            Status("");
                        }), "decision-close", ghost: true, disabled: Busy)),
                    Field("decision-title", "标题"),
                    Field("decision-text", "决策", multiline: true),
                    Field("decision-reason", "原因与范围", multiline: true),
                    Note("来源证据 · 例如 session:会话ID@记录序号，或 document:docs/design.md:23。"),
                    Field("decision-source", "来源引用"),
                    Field("decision-excerpt", "原文摘录", multiline: true)
                ]));

            if (_data is ProjectMemoriesEvent { History: { } history })
            {
                var revisions = history
                    .Where(x => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(x.Workspace, _workspace) && x.DecisionId == _decision)
                    .OrderByDescending(x => x.Revision)
                    .ToArray();
                if (revisions.Length > 0)
                {
                    content.Add(TaskSubGroupLabel("历史修订与来源", revisions.Length));
                    foreach (var item in revisions)
                        content.Add(DecisionCard(item));
                }
            }
            return;
        }

        var loaded = _data as ProjectMemoriesEvent;
        var items = loaded is null
            ? []
            : loaded.Items.Where(x => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(x.Workspace, _workspace)).ToArray();
        var enabledCount = items.Count(x => x.State == "enabled");
        var candidateCount = items.Count(x => x.State == "candidate");
        var revokedCount = items.Count(x => x.State == "revoked");

        var summaryBadges = new List<Node>();
        if (loaded is not null)
        {
            summaryBadges.Add(TaskBadge($"已启用 {enabledCount}", enabledCount > 0 ? BadgeVariant.Success : BadgeVariant.Secondary));
            if (candidateCount > 0)
                summaryBadges.Add(TaskBadge($"待审核 {candidateCount}", BadgeVariant.Warning, showDot: true));
            if (revokedCount > 0)
                summaryBadges.Add(TaskBadge($"已停用 {revokedCount}"));
        }

        var toolbarBody = new List<Node>();
        var toolbarRow = new List<Node>
        {
            TaskIconBtn(DesktopIcons.CirclePlus, "新增决策", () => EditDecision(null), "decision-new", primary: true, disabled: !CanProject)
        };
        if (items.Length > 0)
        {
            toolbarRow.Add(SelectedBtn($"全部 {items.Length}", () => SetDecisionFilter(_decisionQuery, ""), "decision-filter-all", _decisionFilter == ""));
            toolbarRow.Add(SelectedBtn($"待审核 {candidateCount}", () => SetDecisionFilter(_decisionQuery, "candidate"), "decision-filter-candidate", _decisionFilter == "candidate"));
            toolbarRow.Add(SelectedBtn($"已启用 {enabledCount}", () => SetDecisionFilter(_decisionQuery, "enabled"), "decision-filter-enabled", _decisionFilter == "enabled"));
            toolbarRow.Add(SelectedBtn($"已停用 {revokedCount}", () => SetDecisionFilter(_decisionQuery, "revoked"), "decision-filter-revoked", _decisionFilter == "revoked"));
        }
        else if (summaryBadges.Count > 0)
        {
            toolbarRow.AddRange(summaryBadges);
        }
        toolbarBody.Add(Row([.. toolbarRow]));

        if (items.Length > 0)
        {
            toolbarBody.Add(new Input
            {
                Id = "decision-query",
                Placeholder = "按标题、决策内容、来源或 ID 筛选",
                Value = _decisionQuery,
                Rest = new AttributeDictionary { ["aria-label"] = "筛选项目决策" },
                ValueChanged = value => SetDecisionFilter(value, _decisionFilter)
            });
        }

        content.Add(TaskToolbarBar([.. toolbarBody]));

        if (loaded is null)
        {
            TaskDataPlaceholder(content, DesktopIcons.Flag, "暂未加载数据");
            return;
        }

        if (items.Length == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Flag,
                Title = "工作区暂无项目决策",
                Description = "点击上方「新增决策」沉淀架构约定、产品取舍及原文依据，便于后续会话与交接复用。"
            });
            return;
        }

        var filtered = items.Where(MatchesDecisionFilter).ToArray();
        if (filtered.Length == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Search,
                Title = "没有匹配的项目决策",
                Description = "请调整搜索关键词或清除状态筛选条件。",
                ActionLabel = "清除筛选",
                OnAction = () => SetDecisionFilter("", "")
            });
            return;
        }

        content.Add(TaskSubGroupLabel(
            filtered.Length == items.Length ? "决策列表" : $"筛选结果（共 {items.Length} 条）",
            filtered.Length));

        foreach (var item in filtered)
        {
            var actions = new List<Node>
            {
                TaskIconBtn(DesktopIcons.FileText, "修订与来源", () => Decision("history", item), "decision-history", disabled: !CanProject)
            };
            if (item.State == "candidate")
                actions.Add(Confirm("approve-" + item.DecisionId, "审核并启用", () => Decision("approve", item), !CanProject,
                    subject: $"{item.Content.Title} · {item.DecisionId}@{item.Revision}"));
            if (item.State != "revoked")
                actions.Add(Confirm("revoke-" + item.DecisionId, "停用决策", () => Decision("revoke", item), !CanProject, danger: true,
                    subject: $"{item.Content.Title} · {item.DecisionId}@{item.Revision}"));
            content.Add(DecisionCard(item, [.. actions]));
        }
    }

    private static Node DecisionCard(ProjectDecisionInfo item, params Node[] actions)
    {
        var isEnabled = item.State == "enabled";
        var isCandidate = item.State == "candidate";
        var reference = $"{item.DecisionId}@{item.Revision}";

        var body = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children =
                [
                    TaskMonoText(reference),
                    CopyIconBtn(reference, $"复制决策引用 {reference}"),
                    Note($"{item.CreatedAt:g} · 审核人 {item.ApprovedBy ?? "待审核"}")
                ]
            }
        };

        if (isCandidate && actions.Length > 0)
            body.Add(Note("审核启用前，系统将继续沿用上次已启用的修订（如有）。"));

        body.Add(TaskBodyText(item.Content.Decision));
        body.Add(TaskFactLine("依据", item.Content.Rationale));

        var provenanceNodes = new List<Node>
        {
            TaskFactLine(
                "来源",
                item.Content.SourceReference,
                mono: true,
                trailing: string.IsNullOrWhiteSpace(item.Content.SourceReference)
                    ? null
                    : CopyIconBtn(item.Content.SourceReference, "复制来源引用")),
            Note($"来源核验 · {item.SourceVerifiedAt?.ToString("g") ?? "未核验，使用前请核对原始资料"}")
        };
        if (!string.IsNullOrWhiteSpace(item.Content.SourceExcerpt))
            provenanceNodes.Add(TaskQuoteBlock(item.Content.SourceExcerpt));

        body.Add(TaskInsetPanel([.. provenanceNodes]));

        if (actions.Length > 0)
            body.Add(Row(actions));

        var card = TaskCard(
            item.Content.Title,
            DesktopIcons.Flag,
            badges:
            [
                TaskBadge($"v{item.Revision}"),
                TaskBadge(StateName(item.State), DecisionStateVariant(item.State), showDot: isEnabled || isCandidate)
            ],
            accentIcon: isEnabled,
            body: [.. body]);
        card.Key = reference;
        return card;
    }
}
