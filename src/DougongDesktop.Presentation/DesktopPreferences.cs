using System.Text.Json.Nodes;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.Presentation;

public sealed partial class DesktopPreferences
{
    private readonly string? _path;
    public string? ProviderConfigPath => _path == null ? null :
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "provider-config.json");
    public ChatPresentationPolicy WorkDetail { get; private set; } = ChatPresentation.Resolve(ChatPresentation.DefaultMode);

    public void SetWorkDetail(TranscriptViewMode mode, CollapseTiming timing, FoldedReplies replies)
    {
        var policy = ChatPresentation.Resolve(mode, timing, replies);
        Update(doc =>
        {
            doc["transcriptView"] = ChatPresentation.ToKey(mode);
            doc["collapseTiming"] = timing == CollapseTiming.NextInput ? "next-input" : "completion";
            doc["foldedReplies"] = replies == FoldedReplies.Final ? "final" : "all";
        });
        WorkDetail = policy;
        Changed?.Invoke();
    }

    public ProbeAppearance Appearance { get; private set; }
    private readonly string? _defaultDirectory;
    private readonly string? _directoryOverride;
    private readonly string? _feedOverride;
    public string? CustomPluginDirectory { get; private set; }
    public string? PluginDirectory => _directoryOverride ?? CustomPluginDirectory ?? _defaultDirectory;
    public bool DirectoryOverridden => _directoryOverride != null;
    private string? _savedFeed;
    public string? PluginFeed => _feedOverride ?? _savedFeed;
    public bool FeedOverridden => _feedOverride != null;
    public bool NotificationsEnabled { get; private set; } = true;
    public void SetNotifications(bool enabled)
    {
        Update(doc => doc["notificationsEnabled"] = enabled);
        NotificationsEnabled = enabled;
    }

    public bool Reduced { get; private set; }
    public event Action? Changed;
    public IReadOnlySet<string> Pinned { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> Archived { get; private set; } = new HashSet<string>();
    public IReadOnlyList<string> RecentWorkspaces { get; private set; } = [];
    public string? PreferredEditor { get; private set; }
    public void RememberEditor(string id)
    {
        Update(doc => doc["preferredOpenInApp"] = id);
        PreferredEditor = id;
    }

    public string ArchiveFilter { get; private set; } = "default";

    public DesktopPreferences(string? path = null, string? pluginRoot = null, string? pluginFeed = null)
    {
        _path = path;
        _directoryOverride = Clean(pluginRoot);
        _feedOverride = Clean(pluginFeed);
        if (path is not null)
            _defaultDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "plugins");
        try
        {
            var doc = Read();
            NotificationsEnabled = !bool.TryParse(doc["notificationsEnabled"]?.ToString(), out var enabled) || enabled;
            WorkDetail = ChatPresentation.Resolve(ChatPresentation.ParseMode(doc["transcriptView"]?.ToString()),
                ChatPresentation.ParseTiming(doc["collapseTiming"]?.ToString()),
                ChatPresentation.ParseReplies(doc["foldedReplies"]?.ToString()));
            LoadLayout(doc);
            LoadDock(doc);
            LoadSidebar(doc);
            if (doc["foldedConversationViews"] is JsonArray folded)
                FoldedViews = folded.Select(n => Clean(n?.ToString())).OfType<string>().ToHashSet(StringComparer.Ordinal);
            PreferredEditor = Clean(doc["preferredOpenInApp"]?.ToString());
            CustomPluginDirectory = Clean(doc["pluginDirectory"]?.ToString());
            _savedFeed = Clean(doc["pluginFeedUrl"]?.ToString());
            Appearance = doc["themeAppearance"]?.ToString() switch
            {
                "dark" => ProbeAppearance.Dark,
                "light" => ProbeAppearance.Light,
                _ => ProbeAppearance.System
            };
            if (doc["recentWorkspaces"] is JsonArray recent)
                RecentWorkspaces = recent.Select(x => x?.ToString()).OfType<string>()
                    .Where(Path.IsPathFullyQualified).Distinct().Take(12).ToArray();
            if (doc["pinnedSessionIds"] is JsonArray pins)
                Pinned = pins.Select(x => x?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (doc["archivedSessionIds"] is JsonArray ids)
                Archived = ids.Select(x => x?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (doc["archivedFilter"]?.ToString() is "show" or "only") ArchiveFilter = doc["archivedFilter"]!.ToString();
            Reduced = doc["reducedMotion"]?.ToString() == "true";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public void SavePluginDirectory(string? directory)
    {
        if (DirectoryOverridden) throw new InvalidOperationException("请先取消 DOUGONG_UI_PLUGINS 覆盖。");
        directory = Clean(directory);
        if (directory != null)
        {
            if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
                throw new IOException("请选择存在的插件目录，或输入绝对路径。");
            directory = Path.GetFullPath(directory);
        }
        Update(doc => doc["pluginDirectory"] = directory);
        CustomPluginDirectory = directory;
        Changed?.Invoke();
    }

    public void SavePluginFeed(string? feed)
    {
        if (FeedOverridden) throw new InvalidOperationException("请先取消 DOUGONG_PLUGIN_FEED 覆盖。");
        feed = Clean(feed);
        Update(doc => doc["pluginFeedUrl"] = feed);
        _savedFeed = feed;
        Changed?.Invoke();
    }

    private JsonObject Read() => File.Exists(_path)
        ? JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? throw new IOException("界面配置格式不正确")
        : new();

    public void Save(ProbeAppearance appearance, bool reduced)
    {
        Update(doc =>
        {
            doc["themeAppearance"] = appearance.ToString().ToLowerInvariant();
            doc["reducedMotion"] = reduced;
        });
        Appearance = appearance;
        Reduced = reduced;
        Changed?.Invoke();
    }

    public IReadOnlySet<string> FoldedViews { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    public void SetViewPinned(string id, bool pinned)
    {
        var folded = FoldedViews.ToHashSet(StringComparer.Ordinal);
        if (pinned) folded.Remove(id);
        else folded.Add(id);
        Update(doc => doc["foldedConversationViews"] = Strings(folded.Order(StringComparer.Ordinal)));
        FoldedViews = folded;
        Changed?.Invoke();
    }

    public void SetPinned(string id, bool pinned)
    {
        var ids = Pinned.ToHashSet(StringComparer.Ordinal);
        if (pinned) ids.Add(id);
        else ids.Remove(id);
        Update(doc => doc["pinnedSessionIds"] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()));
        Pinned = ids;
        Changed?.Invoke();
    }

    public void SaveArchive(string? id, string filter)
    {
        var ids = Archived.ToHashSet(StringComparer.Ordinal);
        if (id != null && !ids.Add(id)) ids.Remove(id);
        Update(doc =>
        {
            doc["archivedFilter"] = filter;
            doc["archivedSessionIds"] = new JsonArray(ids.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        });
        Archived = ids;
        ArchiveFilter = filter;
        Changed?.Invoke();
    }

    private void Update(Action<JsonObject> edit)
    {
        if (_path is not null)
        {
            var doc = Read();
            edit(doc);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, doc.ToJsonString());
                File.Move(temp, _path, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
