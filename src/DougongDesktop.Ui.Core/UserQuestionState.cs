using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>单个 <see cref="UserQuestionRequest"/> 的未提交草稿状态（P8d D2）。</summary>
public sealed class UserQuestionDraft
{
    private readonly Dictionary<string, List<string>> _selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _customText = new(StringComparer.Ordinal);

    /// <summary>当前浏览的题目索引（多题切换时保留）。</summary>
    public int ActiveIndex { get; set; }

    /// <summary>读取某题当前选中的选项标签列表（只读副本）。</summary>
    public IReadOnlyList<string> GetSelected(string questionId) =>
        _selected.TryGetValue(questionId, out var list) ? [.. list] : [];

    /// <summary>判断某选项是否已选中。</summary>
    public bool IsSelected(string questionId, string optionLabel) =>
        _selected.TryGetValue(questionId, out var list)
        && list.Contains(optionLabel, StringComparer.Ordinal);

    /// <summary>读取某题的自定义补充文本。</summary>
    public string GetCustomText(string questionId) =>
        _customText.TryGetValue(questionId, out var text) ? text : string.Empty;

    /// <summary>切换或选中一个预设选项。</summary>
    public void ToggleOption(string questionId, string optionLabel, bool multiSelect)
    {
        if (string.IsNullOrWhiteSpace(questionId) || string.IsNullOrWhiteSpace(optionLabel))
            return;

        if (!_selected.TryGetValue(questionId, out var list))
        {
            list = [];
            _selected[questionId] = list;
        }

        if (multiSelect)
        {
            var idx = list.FindIndex(x => string.Equals(x, optionLabel, StringComparison.Ordinal));
            if (idx >= 0) list.RemoveAt(idx);
            else list.Add(optionLabel);
        }
        else
        {
            if (list.Count == 1 && string.Equals(list[0], optionLabel, StringComparison.Ordinal))
                list.Clear();
            else
            {
                list.Clear();
                list.Add(optionLabel);
            }
        }
    }

    /// <summary>更新某题的自定义输入草稿。</summary>
    public void SetCustomText(string questionId, string? text)
    {
        if (string.IsNullOrWhiteSpace(questionId)) return;
        _customText[questionId] = text ?? string.Empty;
    }

    /// <summary>该题是否已有有效作答（至少选了一个预设项，或填写了非空自定义文本）。</summary>
    public bool HasAnswer(string questionId)
    {
        if (_selected.TryGetValue(questionId, out var list) && list.Count > 0)
            return true;
        return _customText.TryGetValue(questionId, out var text) && !string.IsNullOrWhiteSpace(text);
    }

    /// <summary>统计已完成作答的题数。</summary>
    public int AnsweredCount(IReadOnlyList<UserQuestionPrompt> questions) =>
        questions.Count(q => HasAnswer(q.Id));

    /// <summary>是否全部题目都已作答。</summary>
    public bool IsComplete(IReadOnlyList<UserQuestionPrompt> questions) =>
        questions.Count > 0 && questions.All(q => HasAnswer(q.Id));

    /// <summary>把草稿打包成可发送给引擎的 <see cref="UserQuestionResponse"/>。</summary>
    public UserQuestionResponse BuildResponse(string requestId, IReadOnlyList<UserQuestionPrompt> questions)
    {
        var answers = new List<UserQuestionAnswer>(questions.Count);
        foreach (var q in questions)
        {
            var selected = GetSelected(q.Id);
            var custom = GetCustomText(q.Id).Trim();
            answers.Add(new UserQuestionAnswer(
                QuestionId: q.Id,
                SelectedOptions: selected,
                CustomText: custom.Length > 0 ? custom : null));
        }

        return new UserQuestionResponse(
            RequestId: requestId,
            Answers: answers,
            Cancelled: false,
            CancelReason: null);
    }

    /// <summary>生成已提交答复的简明中文摘要。</summary>
    public static string SummarizeResponse(
        IReadOnlyList<UserQuestionPrompt> questions,
        UserQuestionResponse response)
    {
        if (response.Cancelled)
        {
            return string.IsNullOrWhiteSpace(response.CancelReason)
                ? "已跳过提问"
                : $"已跳过：{response.CancelReason}";
        }

        var parts = new List<string>(response.Answers.Count);
        foreach (var answer in response.Answers)
        {
            var prompt = questions.FirstOrDefault(q =>
                string.Equals(q.Id, answer.QuestionId, StringComparison.Ordinal));
            var label = string.IsNullOrWhiteSpace(prompt?.Header) ? answer.QuestionId : prompt!.Header;

            var valueParts = new List<string>();
            if (answer.SelectedOptions.Count > 0)
                valueParts.Add(string.Join("、", answer.SelectedOptions));
            if (!string.IsNullOrWhiteSpace(answer.CustomText))
                valueParts.Add(answer.CustomText.Trim());

            var value = valueParts.Count > 0 ? string.Join("；", valueParts) : "（未填写）";
            parts.Add($"{label}：{value}");
        }

        return parts.Count > 0 ? $"已回复 · {string.Join(" | ", parts)}" : "已回复";
    }
}

/// <summary>
/// 按 <c>RequestId</c> 暂存提问草稿的仓库：切换会话或重建视图后不丢失已勾选选项与未发送文本。
/// </summary>
public sealed class UserQuestionDraftStore
{
    private readonly Dictionary<string, UserQuestionDraft> _drafts = new(StringComparer.Ordinal);

    public int Count => _drafts.Count;

    public UserQuestionDraft GetOrCreate(string requestId)
    {
        if (!_drafts.TryGetValue(requestId, out var draft))
        {
            draft = new UserQuestionDraft();
            _drafts[requestId] = draft;
        }

        return draft;
    }

    public bool TryGet(string requestId, out UserQuestionDraft draft) =>
        _drafts.TryGetValue(requestId, out draft!);

    public bool Remove(string requestId) => _drafts.Remove(requestId);
}

/// <summary>提问卡片等待计时与剩余时间格式化器。</summary>
public static class UserQuestionTimer
{
    public static string Format(TimeSpan elapsed, TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return "已超时";

        var elapsedText = FormatClock(elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed);
        var remainingText = FormatClock(remaining);
        return $"等待 {elapsedText} · 剩余 {remainingText}";
    }

    private static string FormatClock(TimeSpan span)
    {
        var totalSeconds = (int)Math.Floor(span.TotalSeconds);
        if (totalSeconds < 0) totalSeconds = 0;
        var minutes = totalSeconds / 60;
        var seconds = totalSeconds % 60;
        return $"{minutes}:{seconds:00}";
    }
}
