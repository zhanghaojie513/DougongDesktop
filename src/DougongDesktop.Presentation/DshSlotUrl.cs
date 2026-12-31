namespace DougongDesktop.Presentation;

public static class DshSlotUrl
{
    public static string BuildTargetUrl(
        string clientHostUrl,
        string bundleName,
        string slotName,
        string slotId,
        string sessionId,
        bool isDark)
    {
        var query = new List<string>
        {
            $"bundle={Uri.EscapeDataString(bundleName)}",
            $"slot={Uri.EscapeDataString(slotName)}",
            $"theme={(isDark ? "dark" : "light")}",
            "lang=zh",
        };
        if (!string.IsNullOrWhiteSpace(slotId))
            query.Add($"id={Uri.EscapeDataString(slotId)}");
        if (!string.IsNullOrWhiteSpace(sessionId))
            query.Add($"sessionId={Uri.EscapeDataString(sessionId)}");

        return $"{clientHostUrl.TrimEnd('/')}/?{string.Join("&", query)}";
    }
}
