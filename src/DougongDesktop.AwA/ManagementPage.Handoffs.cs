using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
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
        Status(selected?.State == "draft" ? "草稿已生成，请核对来源和下一步。" : "");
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
        content.Add(Row(Btn("生成交接草稿", () => GuardUnsaved("生成新草稿将放弃当前未保存的修改。", () => Handoff("prepare")), "handoff-prepare", true,
            !CanProject || Model.Current is not { Running: false }), Note("请等待当前回合结束再生成草稿。")));
        if (_handoff is { } selected) HandoffDetail(content, selected);
        if (_data is not TaskHandoffsEvent data)
        {
            content.Add(Note(Busy ? "正在加载…" : Model.Connected ? "暂未加载数据，可点击上方「刷新」重试。" : "引擎未连接，重新连接后可刷新。"));
            return;
        }
        var items = data.Items.Where(i => DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(i.Workspace, _workspace)).ToArray();
        if (items.Length == 0) content.Add(Note("工作区暂无交接"));
        foreach (var item in items)
        {
            var actions = new List<Node> { Btn("查看交接", () => GuardUnsaved("切换交接将放弃当前未保存的修改。", () => Handoff("load", item)), "handoff-load", disabled: !CanProject) };
            if (item.State == "committed")
            {
                actions.Add(Btn("检查后接续", () => GuardUnsaved("检查其他交接将放弃当前未保存的修改。", () => Handoff("inspect", item)), "handoff-inspect", disabled: !CanProject));
                actions.Add(Btn("关联到当前任务", () => GuardUnsaved("关联交接并离开页面将放弃未保存的修改。", () => Link(item)), "handoff-link", disabled:
                    !CanProject || Model.Current is not { Running: false, Context.CanPreview: true }));
            }
            var card = Block(item.Content.Goal, Note($"{item.HandoffId}@{item.Revision} · {(item.State == "draft" ? "草稿" : "已确认")}"),
                Row([..actions]));
            card.Key = $"{item.HandoffId}@{item.Revision}";
            content.Add(card);
        }
    }

    private void HandoffDetail(List<Node> content, HandoffEntryInfo item)
    {
        var c = item.Content;
        content.Add(Heading($"{item.HandoffId}@{item.Revision} · 原会话 {c.SourceSessionId}"));
        if (_review is { } report)
        {
            var review = new List<Node> { Note("历史命令不会自动重跑。接续后会在新会话中启动首轮。") };
            review.AddRange(report.Differences.Select(x => Note("变化 · " + x)));
            review.AddRange(report.Warnings.Select(x => Note("待核实 · " + x)));
            if (NeedsAcceptance)
                review.Add(Btn(_accepted ? "已确认差异，点击撤销" : "我已查看差异与待核实事项",
                    () => { _accepted = !_accepted; Refresh(); }, "handoff-accept", disabled: Busy));
            else review.Add(Note("未发现文件与 Git 状态差异。"));
            review.Add(Btn("新建会话并接续", () => Handoff("resume", item), "handoff-resume", true,
                !CanProject || !Model.CanStartSession || Model.Configuring || NeedsAcceptance && !_accepted));
            content.Add(Block("接续前检查", [..review]));
        }
        if (item.State == "draft")
        {
            content.Add(Row(Btn("保存草稿", () => SaveHandoff(false), "handoff-save", disabled: !CanProject),
                Confirm("commit", "提交交接", () => SaveHandoff(true), !CanProject)));
            content.Add(Note("列表字段每行填写一项。已执行检查与来源会原样保留。"));
        }
        foreach (var (key, label) in new[] { ("goal", "目标"), ("criteria", "完成条件"), ("progress", "进度"),
            ("next", "下一步"), ("remaining", "剩余工作"), ("blockers", "阻塞事项"), ("files", "引用文件"),
            ("notrun", "尚未执行的检查"), ("decisions", "关联决策 · ID@修订号") })
        {
            var field = "handoff-" + key;
            if (item.State == "draft") content.Add(Field(field, label, multiline: true));
            else if (Get(field).Length > 0) content.Add(Block(label, new Text(Get(field))));
        }
        content.Add(Note($"Git · {item.Branch} · {item.HeadCommit} · {item.CapturedAt:g}\n{string.Join('\n', item.Files)}"));
        foreach (var check in c.Checks.Where(x => x.Status != "notrun"))
            content.Add(Block(check.Status + " · " + check.Command, Note(check.Evidence?.Reference ?? "无来源证据"),
                new Text(check.Evidence?.Excerpt ?? "")));
        foreach (var source in c.Sources) content.Add(Block(source.Reference, new Text(source.Excerpt)));
    }
}
