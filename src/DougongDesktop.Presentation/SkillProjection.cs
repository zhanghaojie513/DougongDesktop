using System.Text.Json;
using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>输入区 `/` 菜单中一条 Skill 斜杠命令投影（P8d D7）。</summary>
public sealed record SkillSlashCommand(
    string CommandId,
    string Name,
    string Description,
    string Source)
{
    public bool ModelInvocable { get; init; }
}

/// <summary>消息流内一条 Skill 调用卡片的纯视图投影（P8d D7）。</summary>
public sealed record SkillInvocationView(
    string SkillName,
    string? Arguments,
    string StatusLabel,
    ToolCallStatus Status,
    string? SourceLabel,
    string? Description,
    string? ResultSummary,
    string? ResultDetail,
    TimeSpan? ExecutionElapsed);

/// <summary>
/// Skill 斜杠引用与调用卡片的纯投影工具（P8d D7）。
/// </summary>
public static class SkillProjection
{
    public const string SlashCommandPrefix = "skill:";

    /// <summary>过滤用户可触发的 Skill 并去重投影为 `/` 斜杠命令项。</summary>
    public static IReadOnlyList<SkillSlashCommand> ToSlashCommands(IReadOnlyList<SkillInfo> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SkillSlashCommand>();

        foreach (var skill in skills
                     .Where(s => s.UserInvocable && !string.IsNullOrWhiteSpace(s.Name))
                     .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = skill.Name.Trim();
            if (!seen.Add(name)) continue;

            var desc = string.IsNullOrWhiteSpace(skill.Description)
                ? $"调用 Skill（{skill.Source}）"
                : $"{skill.Description.Trim()} · {FormatSource(skill.Source)}";

            result.Add(new SkillSlashCommand(
                CommandId: SlashCommandPrefix + name,
                Name: name,
                Description: desc,
                Source: skill.Source) { ModelInvocable = skill.ModelInvocable });
        }

        return result;
    }

    /// <summary>识别斜杠命令 Id 是否对应某个 Skill。</summary>
    public static bool TryParseSkillCommandId(string? commandId, out string skillName)
    {
        if (!string.IsNullOrWhiteSpace(commandId)
            && commandId.StartsWith(SlashCommandPrefix, StringComparison.Ordinal)
            && commandId.Length > SlashCommandPrefix.Length)
        {
            skillName = commandId[SlashCommandPrefix.Length..].Trim();
            return skillName.Length > 0;
        }

        skillName = string.Empty;
        return false;
    }

    /// <summary>把用户在输入区触发的 `/skill-name` 与补充文本组装为发给模型的标准指令。</summary>
    public static string FormatInvocationPrompt(string skillName, string? extraText)
    {
        var trimmed = extraText?.Trim();
        return string.IsNullOrWhiteSpace(trimmed)
            ? $"请调用 skill「{skillName}」并按其说明执行当前任务。"
            : $"请调用 skill「{skillName}」并按其说明处理：{trimmed}";
    }

    /// <summary>判断一条 <see cref="ToolCallItem"/> 是否是 Skill 调用。</summary>
    public static bool IsSkillToolCall(ToolCallItem tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return tool.ToolName is not null
            && (string.Equals(tool.ToolName, "skill", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tool.ToolName, "load_skill", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tool.ToolName, "invoke_skill", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>把一条 Skill <see cref="ToolCallItem"/> 投影为调用卡片模型。</summary>
    public static SkillInvocationView ProjectInvocation(
        ToolCallItem tool,
        IReadOnlyList<SkillInfo>? knownSkills = null)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var (skillName, arguments) = ParseArguments(tool.ArgumentsJson);
        var matched = knownSkills?.FirstOrDefault(s =>
            string.Equals(s.Name, skillName, StringComparison.OrdinalIgnoreCase));

        var statusLabel = tool.Status switch
        {
            ToolCallStatus.Requested or ToolCallStatus.Running => "加载中",
            ToolCallStatus.AwaitingApproval => "等待审批",
            ToolCallStatus.Succeeded => "已加载",
            ToolCallStatus.Failed => "加载失败",
            ToolCallStatus.Rejected => "已拒绝",
            ToolCallStatus.Cancelled => "已取消",
            _ => "状态未知",
        };

        var detail = !string.IsNullOrWhiteSpace(tool.Diagnostic)
            ? tool.Diagnostic
            : tool.ResultText;

        var summary = SummarizeDetail(detail);

        return new SkillInvocationView(
            SkillName: string.IsNullOrWhiteSpace(skillName) ? tool.ToolName : skillName,
            Arguments: arguments,
            StatusLabel: statusLabel,
            Status: tool.Status,
            SourceLabel: matched is null ? null : FormatSource(matched.Source),
            Description: matched?.Description,
            ResultSummary: summary,
            ResultDetail: string.IsNullOrWhiteSpace(detail) ? null : detail,
            ExecutionElapsed: tool.ExecutionElapsed);
    }

    public static string FormatSource(string? source) => source switch
    {
        "workspace" or "workspace-agents" => "工作区 Skill",
        "user" or "user-agents" => "用户 Skill",
        null or "" => "Skill",
        _ => source,
    };

    private static (string Name, string? Arguments) ParseArguments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (string.Empty, null);

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return (string.Empty, null);

            var root = doc.RootElement;
            var name = TryReadString(root, "name")
                ?? TryReadString(root, "skill")
                ?? TryReadString(root, "skillName")
                ?? string.Empty;

            var args = TryReadString(root, "arguments")
                ?? TryReadString(root, "args")
                ?? TryReadString(root, "input");

            return (name.Trim(), string.IsNullOrWhiteSpace(args) ? null : args.Trim());
        }
        catch (JsonException)
        {
            return (string.Empty, null);
        }
    }

    private static string? TryReadString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static string? SummarizeDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return null;

        var firstLine = detail
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);

        if (firstLine is null) return null;
        return firstLine.Length > 96 ? firstLine[..96] + "…" : firstLine;
    }
}
