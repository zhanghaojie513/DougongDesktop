namespace DougongDesktop.Presentation;

public static class SessionMarkdown
{
    public static string Format(string? title, IEnumerable<ConversationItem> items)
    {
        var rawTitle = (title ?? string.Empty).Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        var heading = string.IsNullOrWhiteSpace(rawTitle) ? "Untitled Session" : rawTitle;
        var sections = new List<string> { $"# {heading}" };

        // 按 UserMessageItem 拆分为多轮（与 DSH collectTurns 保持一致）
        var turns = new List<List<ConversationItem>>();
        List<ConversationItem>? currentTurn = null;
        foreach (var item in items)
        {
            if (item is UserMessageItem)
            {
                currentTurn = [item];
                turns.Add(currentTurn);
                continue;
            }
            if (item is AssistantMessageItem or DougongDesktop.Ipc.ToolCallItem)
            {
                if (currentTurn is null)
                {
                    currentTurn = [];
                    turns.Add(currentTurn);
                }
                currentTurn.Add(item);
            }
        }

        foreach (var turn in turns)
        {
            var finalIdx = turn.Count > 0 && turn[^1] is AssistantMessageItem lastA && !string.IsNullOrWhiteSpace(lastA.Text)
                ? turn.Count - 1
                : -1;
            var end = finalIdx < 0 ? turn.Count : finalIdx;
            var pending = new List<ConversationItem>();

            for (var i = 0; i < end; i++)
            {
                var seg = turn[i];
                if (seg is UserMessageItem u)
                {
                    if (pending.Count > 0)
                    {
                        sections.Add(FormatCollapsibleTurnEntries(pending));
                        pending.Clear();
                    }
                    if (!string.IsNullOrWhiteSpace(u.Text))
                        sections.Add(QuoteMarkdownLines(u.Text));
                }
                else
                {
                    pending.Add(seg);
                }
            }

            if (pending.Count > 0)
                sections.Add(FormatCollapsibleTurnEntries(pending));

            if (finalIdx >= 0 && turn[finalIdx] is AssistantMessageItem finalMsg)
            {
                var text = CloseUnfinishedCodeFence(TrimBlankEdgeLines(finalMsg.Text));
                if (!string.IsNullOrWhiteSpace(text))
                    sections.Add(text);
            }
        }

        return string.Join("\n\n", sections).TrimEnd() + "\n";
    }

    private static string FormatCollapsibleTurnEntries(IReadOnlyList<ConversationItem> entries)
    {
        var summary = entries.Count == 1 ? "1 previous message" : $"{entries.Count} previous messages";
        var parts = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is AssistantMessageItem a)
            {
                var text = EscapeDetailsWrapperTags(CloseUnfinishedCodeFence(TrimBlankEdgeLines(a.Text)));
                if (!string.IsNullOrWhiteSpace(text))
                    parts.Add($"**Assistant**\n\n{text}");
            }
            else if (entry is DougongDesktop.Ipc.ToolCallItem t)
            {
                var toolHeading = $"**Tool: `{EscapeDetailsWrapperTags(t.ToolName)}`**";
                var argsBlock = string.IsNullOrWhiteSpace(t.ArgumentsJson)
                    ? "(no arguments)"
                    : FencedCodeBlock(FormatPrettyJson(t.ArgumentsJson), "json");
                var isError = t.Status is DougongDesktop.Ipc.ToolCallStatus.Failed or DougongDesktop.Ipc.ToolCallStatus.Rejected;
                var resultHeading = isError ? "**Result (error)**" : "**Result**";
                string resultBody;
                if (string.IsNullOrWhiteSpace(t.ResultText))
                {
                    resultBody = t.Status == DougongDesktop.Ipc.ToolCallStatus.Running ? "(no result recorded)" : "(no output)";
                }
                else
                {
                    resultBody = FencedCodeBlock(t.ResultText);
                }
                parts.Add($"{toolHeading}\n\n{argsBlock}\n\n{resultHeading}\n\n{resultBody}");
            }
        }

        return $"<details><summary>{summary}</summary>\n\n{string.Join("\n\n", parts)}\n\n</details>";
    }

    private static string QuoteMarkdownLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        var lines = normalized.Split('\n');
        return string.Join("\n", lines.Select(line => line.Length == 0 ? ">" : $"> {line}"));
    }

    private static string FormatPrettyJson(string raw)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            using var stream = new MemoryStream();
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream, new System.Text.Json.JsonWriterOptions { Indented = true }))
                doc.RootElement.WriteTo(writer);
            return System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        }
        catch
        {
            return raw;
        }
    }

    private static string FencedCodeBlock(string text, string language = "")
    {
        var content = text.TrimEnd('\n', '\r');
        var longest = 0;
        var run = 0;
        foreach (var ch in content)
        {
            if (ch == '`')
            {
                run++;
                if (run > longest) longest = run;
            }
            else
            {
                run = 0;
            }
        }
        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}{language}\n{content}\n{fence}";
    }

    private static string TrimBlankEdgeLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var start = 0;
        var end = lines.Length;
        while (start < end && string.IsNullOrWhiteSpace(lines[start])) start++;
        while (end > start && string.IsNullOrWhiteSpace(lines[end - 1])) end--;
        return string.Join("\n", lines[start..end]);
    }

    private static string CloseUnfinishedCodeFence(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        char? openChar = null;
        var openLen = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (openChar is { } ch)
            {
                if (trimmed.Length >= openLen && trimmed.All(c => c == ch || char.IsWhiteSpace(c)) && trimmed.TakeWhile(c => c == ch).Count() >= openLen)
                {
                    openChar = null;
                    openLen = 0;
                }
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var count = trimmed.TakeWhile(c => c == '`').Count();
                if (!trimmed[count..].Contains('`'))
                {
                    openChar = '`';
                    openLen = count;
                }
            }
            else if (trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                openChar = '~';
                openLen = trimmed.TakeWhile(c => c == '~').Count();
            }
        }
        if (openChar is null) return markdown;
        return $"{markdown.TrimEnd('\n')}\n{new string(openChar.Value, openLen)}";
    }

    private static string EscapeDetailsWrapperTags(string text) =>
        System.Text.RegularExpressions.Regex.Replace(
            text,
            @"<(?=\/?(?:details|summary)(?=[\s/>]))",
            "&lt;",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
