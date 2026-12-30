namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    public IReadOnlyList<AgentPresetInfo> AgentPresets { get; private set; } = [];
    public string? ActivePresetId { get; private set; }
    public static IReadOnlyList<string> SettingsRoutes { get; } =
        ["general", "models", "permissions", "plugins", "presets", "notifications", "subagents", "memories"];

    public bool TeamEnabled { get; private set; }

    public void SelectAgent(string? id)
    {
        if (CanCompose && id != ActivePresetId && (id == null || AgentPresets.Any(p => p.Id == id)))
            Configure(new ActivateAgentPresetCommand { RequestId = Id(), Id = id });
    }

    public void ToggleTeam()
    {
        if (CanCompose || CanStartFromHome)
            Configure(new UpdateBuiltInPluginsConfigCommand { RequestId = Id(), AgentTeamEnabled = !TeamEnabled });
    }

    public static IReadOnlyDictionary<string, string> BuiltIns { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["new"] = "新建会话", ["model"] = "切换模型", ["permission"] = "选择权限",
            ["goal"] = "设置目标", ["plan"] = "进入计划模式", ["feedback"] = "会话反馈",
            ["compact"] = "压缩会话上下文", ["export"] = "导出日志", ["clear"] = "清空消息流",
            ["plugins"] = "插件管理", ["browser"] = "打开浏览器", ["settings"] = "打开设置"
        };

    public event Action<string, string>? CommandRequested;

    private bool? RunCommand(ConversationSession session, string input)
    {
        if (!input.TrimStart().StartsWith('/')) return null;
        var parts = input.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        var name = parts[0][1..].ToLowerInvariant();
        if (!BuiltIns.ContainsKey(name) || name is "compact" or "plan") return null;
        var argument = parts.ElementAtOrDefault(1) ?? "";
        bool RejectCommand(string error)
        {
            session.CommandError = error;
            Notify();
            return false;
        }
        if (!CanCompose || session.Queue.Count > 0)
            return RejectCommand("请在本轮结束且队列清空后再执行该命令。");
        if (name == "new" && (!CanStartSession || session.DraftAttachments.Count > 0))
            return RejectCommand("请先处理未保存的文件或草稿附件。");
        if (name == "goal" && GoalPending(session.Id)) return RejectCommand("正在更新目标，请稍后重试。");
        if (name == "permission" && Permissions == null) return RejectCommand("权限列表尚未加载。");
        if (name == "settings" && argument.Length > 0)
        {
            argument = argument.ToLowerInvariant();
            if (!SettingsRoutes.Contains(argument))
                return RejectCommand("可用设置分区为 " + string.Join("、", SettingsRoutes));
        }
        if (argument.Length > 0 && name is "clear" or "new" or "export" or "plugins")
            return RejectCommand("该命令不接受参数。");
        session.Draft = "";
        session.CommandError = null;
        switch (name)
        {
            case "clear": ClearTranscript(); break;
            case "goal" when argument.Length > 0:
                ChangeGoal(session.Goal == null ? GoalCommandAction.Create : GoalCommandAction.Edit, argument);
                break;
            default: CommandRequested?.Invoke(name, argument); break;
        }
        Notify();
        return true;
    }
}
