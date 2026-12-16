using System.Text.Json.Nodes;

namespace DougongDesktop.Presentation;

public sealed class DesktopPreferences
{
    private readonly string? _path;
    public ProbeAppearance Appearance { get; private set; }
    public string? PluginDirectory { get; }
    public string? PluginFeed { get; }
    public bool Reduced { get; private set; }
    public event Action? Changed;

    public DesktopPreferences(string? path = null, string? pluginRoot = null)
    {
        _path = path;
        if (path is not null)
            PluginDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "plugins");
        try
        {
            var doc = Read();
            if (doc["pluginDirectory"]?.ToString() is { Length: > 0 } directory)
                PluginDirectory = directory;
            PluginFeed = doc["pluginFeedUrl"]?.ToString();
            Appearance = doc["themeAppearance"]?.ToString() switch
            {
                "dark" => ProbeAppearance.Dark,
                "light" => ProbeAppearance.Light,
                _ => ProbeAppearance.System
            };
            Reduced = doc["reducedMotion"]?.ToString() == "true";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        if (!string.IsNullOrWhiteSpace(pluginRoot))
            PluginDirectory = pluginRoot;
    }

    private JsonObject Read() => File.Exists(_path)
        ? JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? throw new IOException("界面配置格式不正确")
        : new();

    public void Save(ProbeAppearance appearance, bool reduced)
    {
        if (_path is not null)
        {
            var doc = Read();
            doc["themeAppearance"] = appearance.ToString().ToLowerInvariant();
            doc["reducedMotion"] = reduced;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, doc.ToJsonString());
                File.Move(temp, _path, true);
            }
            finally { File.Delete(temp); }
        }
        Appearance = appearance;
        Reduced = reduced;
        Changed?.Invoke();
    }
}
