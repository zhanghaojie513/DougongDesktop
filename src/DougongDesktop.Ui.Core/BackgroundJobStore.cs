using System.Text;
using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>单条后台任务的 UI 视图条目（合并元数据 + 增量流式输出缓冲 + 展开态，P8d D5）。</summary>
public sealed class BackgroundJobEntry
{
    public const int MaxRetainedChars = 256 * 1024;

    private readonly StringBuilder _output = new();

    public BackgroundJobEntry(BackgroundJobInfo info)
    {
        Info = info;
    }

    public BackgroundJobInfo Info { get; private set; }

    /// <summary>下一次 <c>job/read</c> 请求应携带的字节游标。</summary>
    public long Cursor { get; private set; }

    /// <summary>是否展开流式输出面板。</summary>
    public bool IsExpanded { get; set; }

    /// <summary>累计的流式输出文本。</summary>
    public string Output => _output.ToString();

    public void UpdateInfo(BackgroundJobInfo info)
    {
        Info = info;
    }

    public void AppendOutput(BackgroundJobInfo latest, string outputDelta)
    {
        // SDK 游标按 UTF-16 字符位置计数。重叠响应只贡献尚未读取的后缀。
        if (latest.NextCursor < Cursor) return;
        Info = latest;
        if (outputDelta.Length == 0 || latest.NextCursor == Cursor) return;

        var unread = (int)Math.Min(outputDelta.Length, latest.NextCursor - Cursor);
        _output.Append(outputDelta, outputDelta.Length - unread, unread);
        if (_output.Length > MaxRetainedChars)
        {
            var drop = _output.Length - MaxRetainedChars;
            _output.Remove(0, drop);
        }

        Cursor = latest.NextCursor;
    }
}

/// <summary>
/// 后台任务列表与流式输出状态仓库（纯 C#，P8d D5）。
/// </summary>
public sealed class BackgroundJobStore
{
    private readonly Dictionary<string, BackgroundJobEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>全部后台任务（运行中置顶，其余按启动时间倒序）。</summary>
    public IReadOnlyList<BackgroundJobEntry> Entries =>
        [.. _entries.Values
            .OrderBy(e => e.Info.State == BackgroundJobState.Running ? 0 : 1)
            .ThenByDescending(e => e.Info.StartedAt)
            .ThenBy(e => e.Info.Id, StringComparer.Ordinal)];

    public int TotalCount => _entries.Count;

    public int RunningCount => _entries.Values.Count(e => e.Info.State == BackgroundJobState.Running);

    /// <summary>查找指定任务条目。</summary>
    public BackgroundJobEntry? Find(string jobId) =>
        _entries.TryGetValue(jobId, out var entry) ? entry : null;

    /// <summary>合并服务端推来的任务清单，保留已有条目的输出缓冲、游标与展开状态。</summary>
    public void ApplyList(IReadOnlyList<BackgroundJobInfo> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var job in jobs)
        {
            seen.Add(job.Id);
            if (_entries.TryGetValue(job.Id, out var existing))
                existing.UpdateInfo(job);
            else
                _entries[job.Id] = new BackgroundJobEntry(job);
        }

        // 移除已不在清单中的旧任务
        foreach (var stale in _entries.Keys.Where(id => !seen.Contains(id)).ToArray())
            _entries.Remove(stale);
    }

    /// <summary>把一次 <c>job/output</c> 增量追加到对应任务。</summary>
    public BackgroundJobEntry ApplyOutput(BackgroundJobInfo job, string outputDelta)
    {
        if (!_entries.TryGetValue(job.Id, out var entry))
        {
            entry = new BackgroundJobEntry(job);
            _entries[job.Id] = entry;
        }

        entry.AppendOutput(job, outputDelta);
        return entry;
    }

    /// <summary>切换某任务的流式输出面板展开态，返回切换后的状态。</summary>
    public bool ToggleExpanded(string jobId)
    {
        if (!_entries.TryGetValue(jobId, out var entry)) return false;
        entry.IsExpanded = !entry.IsExpanded;
        return entry.IsExpanded;
    }

    /// <summary>清空全部任务（新建/切换会话时）。</summary>
    public void Clear() => _entries.Clear();

    /// <summary>格式化任务状态中文徽标。</summary>
    public static string FormatState(BackgroundJobInfo info) => info.State switch
    {
        BackgroundJobState.Running => "运行中",
        BackgroundJobState.Finished when info.ExitCode is null or 0 => "已完成",
        BackgroundJobState.Finished => $"已退出 ({info.ExitCode})",
        BackgroundJobState.Rejected => "已拒绝",
        _ => info.State.ToString(),
    };

    /// <summary>格式化字节数为易读单位。</summary>
    public static string FormatBytes(int bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.##} MB",
    };
}
