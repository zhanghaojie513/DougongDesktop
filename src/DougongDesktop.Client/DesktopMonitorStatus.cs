using System.Text.Json;

namespace DougongDesktop.App.Services;

/// <summary>Read only the local heartbeat. An old file alone does not imply a live monitor.</summary>
public static class DesktopMonitorStatus
{
    public static string Summary() => Summary(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dougong-desktop"),
        Environment.GetEnvironmentVariable("DOUGONG_SESSION_DIR"));

    public static string Summary(string profile, string? sessions)
    {
        try
        {
            var root = string.IsNullOrWhiteSpace(sessions) ? profile :
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sessions)))!;
            using var endpoint = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile, "endpoint.json")));
            using var status = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "auto-harness", "status.json")));
            var row = status.RootElement;
            var age = DateTimeOffset.UtcNow - row.GetProperty("at").GetDateTimeOffset();
            if (age.TotalSeconds is < -5 or > 90 || row.GetProperty("state").GetString() != "monitoring" ||
                endpoint.RootElement.GetProperty("pid").GetInt32() != row.GetProperty("process").GetInt32())
                return "监控心跳失效";
            if (!row.TryGetProperty("daily", out var daily) || !daily.GetProperty("enabled").GetBoolean())
                return "日常评价未启用";
            var verdicts = daily.GetProperty("verdicts");
            int Count(string key) => verdicts.TryGetProperty(key, out var count) ? count.GetInt32() : 0;
            return $"监控中 · 已核实 {Count("verified")} · 不匹配 {Count("mismatch")} · 未判定 {Count("unknown")}";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or
            InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
        {
            return "监控状态未知";
        }
    }
}
