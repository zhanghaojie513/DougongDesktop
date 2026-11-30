using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>交付物内联差异单行类型（P8d D3）。</summary>
public enum DeliverableDiffLineKind
{
    Context,
    Added,
    Removed,
    HunkHeader,
}

/// <summary>单行差异视图模型。</summary>
public sealed record DeliverableDiffLine(
    DeliverableDiffLineKind Kind,
    string Text);

/// <summary>单份文件交付物的展示投影（P8d D3）。</summary>
public sealed record DeliverableFileView(
    string Path,
    WorkspaceFileChangeKind Kind,
    string KindLabel,
    int LinesAdded,
    int LinesRemoved,
    string StatSummary,
    IReadOnlyList<DeliverableDiffLine> DiffLines,
    string? RawUnifiedDiff,
    bool HasInlineDiff,
    bool IsBinary,
    string? Note,
    bool CanOpenPreview);

/// <summary>一整组回合交付物的汇总投影（P8d D3）。</summary>
public sealed record DeliverableSummary(
    int TotalFiles,
    int AddedCount,
    int ModifiedCount,
    int DeletedCount,
    int TotalLinesAdded,
    int TotalLinesRemoved,
    string Headline,
    IReadOnlyList<DeliverableFileView> Files);

/// <summary>
/// 交付物卡片纯投影器（P8d D3）：汇总文件改动数、增删行统计，并将统一差异拆为逐行模型。
/// </summary>
public static class DeliverableProjection
{
    public static DeliverableSummary Project(IReadOnlyList<WorkspaceFileDiff>? files)
    {
        if (files is null || files.Count == 0)
        {
            return new DeliverableSummary(0, 0, 0, 0, 0, 0, "本回合没有文件改动", []);
        }

        var views = new List<DeliverableFileView>(files.Count);
        var addedFiles = 0;
        var modifiedFiles = 0;
        var deletedFiles = 0;
        var totalAdded = 0;
        var totalRemoved = 0;

        foreach (var file in files)
        {
            switch (file.Kind)
            {
                case WorkspaceFileChangeKind.Added: addedFiles++; break;
                case WorkspaceFileChangeKind.Deleted: deletedFiles++; break;
                default: modifiedFiles++; break;
            }

            totalAdded += file.LinesAdded;
            totalRemoved += file.LinesRemoved;

            var kindLabel = file.Kind switch
            {
                WorkspaceFileChangeKind.Added => "新增",
                WorkspaceFileChangeKind.Deleted => "删除",
                _ => "修改",
            };

            var lines = ParseUnifiedDiff(file.UnifiedDiff);
            var hasInlineDiff = lines.Count > 0;

            string stat;
            if (file.IsBinary)
                stat = "二进制";
            else if (file.LinesAdded > 0 || file.LinesRemoved > 0)
                stat = $"+{file.LinesAdded} / -{file.LinesRemoved}";
            else
                stat = FormatByteDelta(file.BeforeLength, file.AfterLength);

            var note = file.IsBinary
                ? "二进制文件，未生成行级差异。"
                : file.Truncated;

            views.Add(new DeliverableFileView(
                Path: file.Path,
                Kind: file.Kind,
                KindLabel: kindLabel,
                LinesAdded: file.LinesAdded,
                LinesRemoved: file.LinesRemoved,
                StatSummary: stat,
                DiffLines: lines,
                RawUnifiedDiff: file.UnifiedDiff,
                HasInlineDiff: hasInlineDiff,
                IsBinary: file.IsBinary,
                Note: note,
                CanOpenPreview: file.Kind != WorkspaceFileChangeKind.Deleted));
        }

        var statSuffix = (totalAdded > 0 || totalRemoved > 0)
            ? $"（+{totalAdded} / -{totalRemoved}）"
            : string.Empty;

        return new DeliverableSummary(
            TotalFiles: views.Count,
            AddedCount: addedFiles,
            ModifiedCount: modifiedFiles,
            DeletedCount: deletedFiles,
            TotalLinesAdded: totalAdded,
            TotalLinesRemoved: totalRemoved,
            Headline: $"本回合交付 {views.Count} 个文件{statSuffix}",
            Files: views);
    }

    public static IReadOnlyList<DeliverableDiffLine> ParseUnifiedDiff(string? unifiedDiff)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff)) return [];

        var lines = unifiedDiff
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

        var result = new List<DeliverableDiffLine>(lines.Length);
        foreach (var line in lines)
        {
            if (line.StartsWith("@@", StringComparison.Ordinal))
                result.Add(new DeliverableDiffLine(DeliverableDiffLineKind.HunkHeader, line));
            else if (line.StartsWith('+'))
                result.Add(new DeliverableDiffLine(DeliverableDiffLineKind.Added, line));
            else if (line.StartsWith('-'))
                result.Add(new DeliverableDiffLine(DeliverableDiffLineKind.Removed, line));
            else
                result.Add(new DeliverableDiffLine(DeliverableDiffLineKind.Context, line));
        }

        return result;
    }

    private static string FormatByteDelta(long? before, long? after) => (before, after) switch
    {
        (null, { } a) => $"{a} B",
        ({ } b, null) => $"原 {b} B",
        ({ } b, { } a) => $"{b} B → {a} B",
        _ => "—",
    };
}
