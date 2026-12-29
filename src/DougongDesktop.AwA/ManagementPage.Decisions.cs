using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string? _decision;
    private int _revision;
    private static readonly (string Key, string Label)[] DecisionFields =
    [
        ("decision-title", "标题"), ("decision-text", "决策"), ("decision-reason", "原因与范围"),
        ("decision-source", "来源引用"), ("decision-excerpt", "原文摘录")
    ];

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

    private void Decisions(List<Node> content)
    {
        if (_decision != null)
        {
            content.Add(Row(Btn("保存候选修订", SaveDecision, "decision-save", true, !CanProject),
                Btn("关闭编辑", () => GuardUnsaved("关闭编辑将放弃未保存的修改。", () => { _decision = null; _formDirty = false; Status(""); }), "decision-close", disabled: Busy)));
            foreach (var (key, label) in DecisionFields)
                content.Add(Field(key, label, multiline: key is not ("decision-title" or "decision-source")));
            if (_data is ProjectMemoriesEvent { History: { } history })
                foreach (var item in history.Where(x => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(x.Workspace, _workspace) && x.DecisionId == _decision))
                    content.Add(DecisionCard(item));
            return;
        }
        content.Add(Btn("新增决策", () => EditDecision(null), "decision-new", true, !CanProject));
        if (_data is not ProjectMemoriesEvent data)
        {
            content.Add(Note(Busy ? "正在加载…" : Model.Connected ? "暂未加载数据，可点击上方「刷新」重试。" : "引擎未连接，重新连接后可刷新。"));
            return;
        }
        var items = data.Items.Where(x => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(x.Workspace, _workspace)).ToArray();
        if (items.Length == 0) content.Add(Note("工作区暂无项目决策"));
        foreach (var item in items)
        {
            var actions = new List<Node> { Btn("修订与来源", () => Decision("history", item), "decision-history", disabled: !CanProject) };
            if (item.State == "candidate")
                actions.Add(Confirm("approve-" + item.DecisionId, "审核并启用", () => Decision("approve", item), !CanProject));
            if (item.State != "revoked")
                actions.Add(Confirm("revoke-" + item.DecisionId, "停用决策", () => Decision("revoke", item), !CanProject, danger: true));
            content.Add(DecisionCard(item, Row([..actions])));
        }
    }

    private static Node DecisionCard(ProjectDecisionInfo item, params Node[] actions)
    {
        var card = Block($"{item.Content.Title} · v{item.Revision} · {StateName(item.State)}",
            Note($"{item.DecisionId}@{item.Revision} · {item.CreatedAt:g} · 审核人 {item.ApprovedBy ?? "待审核"}"),
            new Text(item.Content.Decision), Note("依据 · " + item.Content.Rationale),
            Note($"来源 · {item.Content.SourceReference} · {item.SourceVerifiedAt?.ToString("g") ?? "未核验"}"),
            new Text(item.Content.SourceExcerpt), Row(actions));
        card.Key = $"{item.DecisionId}@{item.Revision}";
        return card;
    }
}
