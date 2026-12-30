using System.Globalization;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private ScheduledTaskInfo? _editingTask;
    private const string LocalTimeFormat = "yyyy-MM-dd HH:mm";

    private void ApplyAutomation(ScheduledTasksListedEvent reply)
    {
        if (reply.Error != null) { Status(reply.Error); return; }
        _data = reply;
        _editingTask = null;
        _formDirty = false;
        Status(_taskRequest switch
        {
            SaveScheduledTaskCommand => "自动化任务已保存。",
            DeleteScheduledTaskCommand => "自动化任务已删除。",
            RunScheduledTaskCommand => "已提交执行请求，实际结果见任务状态。",
            _ => ""
        });
    }

    private void EditTask(ScheduledTaskInfo task)
    {
        _confirmDialog = null;
        _formDirty = false;
        _editingTask = task;
        _fields["schedule-name"] = task.Name;
        _fields["schedule-prompt"] = task.Prompt;
        _fields["schedule-dir"] = task.Workspace;
        _fields["schedule-interval"] = task.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
        _fields["schedule-first"] = FirstTime(task);
        Status("");
    }

    private static string FirstTime(ScheduledTaskInfo task) =>
        task.FirstRunAt?.ToLocalTime().ToString(LocalTimeFormat, CultureInfo.InvariantCulture) ?? "";

    private void SaveTask(ScheduledTaskInfo edit)
    {
        var name = Get("schedule-name");
        var prompt = Get("schedule-prompt");
        var directory = Get("schedule-dir");
        if (name.Length == 0 || prompt.Length == 0) { Status("请填写任务名称和执行提示词。"); return; }
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) { Status("请选择有效的工作区目录。"); return; }
        if (!int.TryParse(Get("schedule-interval"), out var interval) || interval is < 1 or > 10080)
        { Status("间隔须为 1 到 10080 之间的整数分钟。"); return; }
        var first = edit.FirstRunAt;
        var value = Get("schedule-first");
        if (value.Length == 0) first = null;
        else if (value != FirstTime(edit))
        {
            if (!DateTimeOffset.TryParseExact(value, LocalTimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var time)) { Status("首次执行时间格式应为 yyyy-MM-dd HH:mm。"); return; }
            first = time;
        }
        var current = (_data as ScheduledTasksListedEvent)?.Tasks.FirstOrDefault(t => t.Id == edit.Id);
        if (edit.Id.Length > 0 && current == null) { Status("任务已被删除，请刷新。"); return; }
        SaveSchedule((current ?? edit) with { Name = name, Prompt = prompt, Workspace = directory, Enabled = edit.Enabled,
            IntervalMinutes = interval, FirstRunAt = first });
    }

    private void SaveSchedule(ScheduledTaskInfo task) =>
        RequestProject(new SaveScheduledTaskCommand { RequestId = Id(), Task = task });

    private void Automation(List<Node> content)
    {
        if (_editingTask is { } edit)
        {
            content.Add(Row(Btn("保存任务", () => SaveTask(edit), "schedule-save", true, !CanProject),
                Btn("取消编辑", () => GuardUnsaved("取消编辑将放弃未保存的修改。", () => { _editingTask = null; _formDirty = false; Status(""); }), "schedule-close", disabled: Busy),
                Btn(edit.Enabled ? "已启用，点击暂停" : "已暂停，点击启用", () =>
                { _editingTask = edit with { Enabled = !edit.Enabled }; _formDirty = true; Refresh(); }, "schedule-enabled", disabled: Busy)));
            content.Add(Field("schedule-name", "任务名称"));
            content.Add(Field("schedule-prompt", "执行提示词", multiline: true));
            content.Add(Field("schedule-dir", "工作区目录"));
            content.Add(Btn("选择工作区", () => PickPath("schedule-dir"), "schedule-folder", disabled: Busy));
            content.Add(Field("schedule-interval", "重复间隔（分钟，1 至 10080）"));
            content.Add(Field("schedule-first", "首次执行时间（本地 yyyy-MM-dd HH:mm）"));
            content.Add(Note("首次时间留空时，启用后将在下一次调度检查时运行。已有执行记录的任务按上次执行时间计算间隔。"));
            return;
        }
        content.Add(Row(Btn("新建自动化任务", () => EditTask(new("", "", "", _workspace, 60, false)),
            "schedule-new", true, !CanProject || _data == null), Note("引擎运行时按计划执行，每次创建独立会话。")));
        if (_data is not ScheduledTasksListedEvent list)
        {
            content.Add(Note(Busy ? "正在加载…" : Model.Connected ? "暂未加载数据，可点击上方「刷新」重试。" : "引擎未连接，重新连接后可刷新。"));
            return;
        }
        if (list.Tasks.Count == 0) content.Add(Note("暂无自动化任务"));
        foreach (var task in list.Tasks)
        {
            var running = task.LastStatus == "运行中";
            var actions = new List<Node>
            {
                Btn("编辑", () => EditTask(task), "schedule-edit", disabled: !CanProject),
                Btn(task.Enabled ? "暂停" : "启用", () => SaveSchedule(task with { Enabled = !task.Enabled }),
                    "schedule-toggle", disabled: !CanProject),
                Confirm("run/" + task.Id, "立即执行", () => RequestProject(new RunScheduledTaskCommand
                    { RequestId = Id(), Id = task.Id }), !CanProject || running, subject: task.Name),
                Confirm("remove/" + task.Id, "删除任务", () => RequestProject(new DeleteScheduledTaskCommand
                    { RequestId = Id(), Id = task.Id }), !CanProject || running, danger: true, subject: task.Name)
            };
            if (task.LastRunSessionId is { Length: > 0 } id)
                actions.Add(Btn("打开执行会话", () => { Close?.Invoke(); Model.Open(id); },
                    "schedule-open", disabled: !Model.CanStartSession || Busy));
            var first = task.LastRunAt == null && task.FirstRunAt != null ? " · 首次 " + FirstTime(task) : "";
            var card = Block(task.Name + (task.Enabled ? " · 已启用" : " · 已暂停"),
                Note($"{task.Workspace} · 每 {task.IntervalMinutes} 分钟{first}"),
                Note($"最近执行 · {task.LastRunAt?.ToLocalTime():g} {task.LastStatus ?? "尚未执行"}"),
                Row([..actions]), new Text(task.Prompt));
            card.Key = task.Id;
            content.Add(card);
        }
    }
}
