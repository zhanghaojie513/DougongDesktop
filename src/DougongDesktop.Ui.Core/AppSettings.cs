using System.Text.Json;
using System.Text.Json.Serialization;

namespace DougongDesktop.Ui.Core;

/// <summary>
/// 界面偏好的本地持久化（`~/.dougong-desktop/ui.json`）。
/// </summary>
/// <remarks>
/// <b>这个文件里不许出现任何密钥、端点、会话内容</b>。它只存"用户把拖拽条拖到哪了"
/// 这类丢了也无所谓、但丢了很烦的东西。
/// <para>
/// <b>为什么只存 Sizes 而不存整个布局</b>：`Sizes` 是 Arc 定义的双向百分比数组，
/// 已经能完整还原三栏比例。存面板宽度像素值反而会在换 DPI 或改窗口大小时错位。
/// </para>
/// <para>
/// <b>读写失败一律不抛</b>：配置文件损坏或目录只读时，界面应该用默认布局起来，
/// 而不是打不开。这与"加载失败不能让 App 起不来"是同一条原则。
/// </para>
/// </remarks>
public sealed class AppSettings
{
    /// <summary>配置目录，与引擎的端点文件同一个地方。</summary>
    public static string DirectoryPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop");

    /// <summary>存储里的名字（不含目录）。</summary>
    /// <remarks>
    /// 与 <see cref="FilePath"/> 分开：实现层只需要"名字"，
    /// 完整路径是桌面实现的事（web 端没有路径这个概念）。
    /// </remarks>
    public const string FileName = "ui.json";

    /// <summary>界面偏好文件路径（桌面实现用）。</summary>
    /// <remarks>
    /// 名字带 <c>ui</c> 前缀是刻意的：将来如果加了 provider 配置，
    /// 它会写进 <c>providers.json</c>，两者不该混在一个文件里——
    /// 混了就很难保证"界面文件里没有密钥"这条能靠肉眼审计。
    /// </remarks>
    public static string FilePath { get; } = System.IO.Path.Combine(DirectoryPath, "ui.json");

    /// <summary>默认托管 UI 插件目录（<c>~/.dougong-desktop/plugins</c>，P8e E2/E3）。</summary>
    public static string DefaultPluginsPath { get; } = System.IO.Path.Combine(DirectoryPath, "plugins");

    /// <summary>
    /// 三栏宽度百分比。
    /// </summary>
    /// <remarks>
    /// null 表示"没存过"，用 Arc 面板自己声明的 <c>DefaultSize</c>。
    /// 空数组和 null 要区分：空数组是坏数据，应当忽略。
    /// </remarks>
    [JsonPropertyName("paneSizes")]
    public double[]? PaneSizes { get; init; }

    /// <summary>
    /// 右栏宽度（像素）。null 表示没存过，用 <c>Columns.RightbarDefault</c>。
    /// </summary>
    /// <remarks>
    /// <b>存像素而不是百分比</b>：dsh 的列宽语义就是像素
    /// （见 <c>Columns.Compute</c> 的注释）。存百分比会在换窗口尺寸后漂移。
    /// <para>
    /// <b>存"夹取后的实际值"</b>：用户拖到 200 但被 <c>RightbarMin</c> 挡住时，
    /// 存下来的应该是夹取后的结果，重启后才和当时看到的一致。
    /// </para>
    /// </remarks>
    [JsonPropertyName("rightbarWidth")]
    public double? RightbarWidth { get; init; }

    /// <summary>侧边栏宽度（像素，范围 <c>Columns.SidebarMin..SidebarMax</c>）。null 表示使用默认 280px。</summary>
    [JsonPropertyName("sidebarWidth")]
    public double? SidebarWidth { get; init; }

    /// <summary>
    /// 工作详情模式（dsh 的 <c>transcriptView</c>）。
    /// </summary>
    /// <remarks>
    /// <b>存字符串不存枚举序号</b>：序号会随枚举成员增删而错位，
    /// 而且用户可能手改这个文件。dsh 同样存字符串。
    /// 认不出的值由 <see cref="ChatPresentation.ParseMode"/> 落到默认——
    /// 这里不做校验，因为"读不懂"和"没设过"行为上都是"用默认"。
    /// </remarks>
    [JsonPropertyName("transcriptView")]
    public string? TranscriptView { get; init; }

    /// <summary>完成的轮次何时折叠（dsh 的 <c>collapseTiming</c>）。</summary>
    [JsonPropertyName("collapseTiming")]
    public string? CollapseTiming { get; init; }

    /// <summary>折叠时保留哪些助手回复（dsh 的 <c>foldedReplies</c>）。</summary>
    [JsonPropertyName("foldedReplies")]
    public string? FoldedReplies { get; init; }

    /// <summary>上次选中的工作区目录（P8d D1）。</summary>
    [JsonPropertyName("activeWorkspace")]
    public string? ActiveWorkspace { get; init; }

    /// <summary>最近打开过的工作区列表（P8d D1）。</summary>
    [JsonPropertyName("recentWorkspaces")]
    public string[]? RecentWorkspaces { get; init; }

    /// <summary>侧栏会话分组方式（<c>"grouped"</c> / <c>"workspace-tree"</c> / <c>"flat"</c>）。</summary>
    [JsonPropertyName("sessionListMode")]
    public string? SessionListMode { get; init; }

    /// <summary>侧栏会话排序方式（<c>"manual"</c> / <c>"updated"</c>）。</summary>
    [JsonPropertyName("sessionOrderBy")]
    public string? SessionOrderBy { get; init; }

    /// <summary>侧栏已归档筛选方式（<c>"default"</c> / <c>"show"</c> / <c>"only"</c>）。</summary>
    [JsonPropertyName("archivedFilter")]
    public string? ArchivedFilter { get; init; }

    /// <summary>侧栏已置顶会话 ID 列表。</summary>
    [JsonPropertyName("pinnedSessionIds")]
    public string[]? PinnedSessionIds { get; init; }

    /// <summary>侧栏已归档会话 ID 列表。</summary>
    [JsonPropertyName("archivedSessionIds")]
    public string[]? ArchivedSessionIds { get; init; }

    /// <summary>侧栏手动排序会话 ID 列表。</summary>
    [JsonPropertyName("manualSessionOrder")]
    public string[]? ManualSessionOrder { get; init; }

    /// <summary>用户重命名后的工作区自定义显示名（规范化路径 → 标题）。</summary>
    [JsonPropertyName("workspaceTitles")]
    public Dictionary<string, string>? WorkspaceTitles { get; init; }

    /// <summary>用户从侧栏移除的工作区规范化路径集合（其历史会话归入「未分组」，不删文件与日志）。</summary>
    [JsonPropertyName("deletedWorkspaces")]
    public string[]? DeletedWorkspaces { get; init; }

    /// <summary>「在应用中打开」上次选中的应用 ID。</summary>
    [JsonPropertyName("preferredOpenInApp")]
    public string? PreferredOpenInApp { get; init; }

    /// <summary>本地 UI 插件扫描目录（P8e E1；环境变量 <c>DOUGONG_UI_PLUGINS</c> 优先）。</summary>
    [JsonPropertyName("pluginDirectory")]
    public string? PluginDirectory { get; init; }

    /// <summary>自定义插件市场 / NuGet v3 源地址（P8e E2/E3；null 时默认使用 nuget.org v3）。</summary>
    [JsonPropertyName("pluginFeedUrl")]
    public string? PluginFeedUrl { get; init; }

    /// <summary>主题外观（<c>"system"</c> / <c>"light"</c> / <c>"dark"</c>；null 时默认跟随系统）。</summary>
    [JsonPropertyName("themeAppearance")]
    public string? ThemeAppearance { get; init; }

    /// <summary>减弱动效（为 true 时跳过缩放与位移动效，切换视图与弹窗即时呈现）。</summary>
    [JsonPropertyName("reducedMotion")]
    public bool? ReducedMotion { get; init; }

    /// <summary>主窗口宽度（像素，最小 640）。</summary>
    [JsonPropertyName("windowWidth")]
    public double? WindowWidth { get; init; }

    /// <summary>主窗口高度（像素，最小 480）。</summary>
    [JsonPropertyName("windowHeight")]
    public double? WindowHeight { get; init; }

    /// <summary>主窗口左上角 X 坐标（像素）。</summary>
    [JsonPropertyName("windowX")]
    public int? WindowX { get; init; }

    /// <summary>主窗口左上角 Y 坐标（像素）。</summary>
    [JsonPropertyName("windowY")]
    public int? WindowY { get; init; }

    /// <summary>主窗口上次关闭时是否最大化。</summary>
    [JsonPropertyName("windowMaximized")]
    public bool? WindowMaximized { get; init; }

    /// <summary>是否在后台时发送系统桌面通知（null 默认开启）。</summary>
    [JsonPropertyName("notificationsEnabled")]
    public bool? NotificationsEnabled { get; init; }

    /// <summary>输入框模型菜单中的「启用智能体团队协作」开关（默认关闭）。</summary>
    [JsonPropertyName("agentTeamEnabled")]
    public bool? AgentTeamEnabled { get; init; }

    /// <summary>输入框模型菜单中选择的推理等级（low / medium / high / xhigh / max）。</summary>
    [JsonPropertyName("reasoningEffort")]
    public string? ReasoningEffort { get; init; }

    /// <summary>插件页「实验性插件」开关持久化表（key 为实验性插件 ID）。</summary>
    [JsonPropertyName("experimentalPlugins")]
    public Dictionary<string, bool>? ExperimentalPlugins { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // 用户可能手改这个文件；不认识字段就忽略，不要让整个文件作废
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    /// <summary>读取。不存在或读坏了都返回空设置。</summary>
    /// <param name="store">存储实现。null 时用桌面实现（文件）。</param>
    /// <remarks>
    /// <b>读失败一律回默认值</b>：设置坏了应该用默认布局起来，而不是开不了。
    /// 这条与"加载失败不能让 App 起不来"是同一条原则。
    /// </remarks>
    /// <param name="store">存储实现。必须显式传入——本类不该知道"默认存到哪",
    /// 那是平台的事。</param>
    public static AppSettings Load(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);

        try
        {
            if (store.Read(FileName) is not { } json) return new AppSettings();

            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                         ?? new AppSettings();

            // **两个字段各自独立校验**。
            //
            // 第一版把 RightbarWidth 的校验嵌在 "PaneSizes 有效" 的分支里，
            // 结果是**只存宽度、没存 PaneSizes 时整份设置被丢弃**——
            // 拖动列宽永远还原不了。检查抓到后才发现（正常值 576 读回来是 null）。
            //
            // PaneSizes：单栏为 0 合法（折叠），全为 0 说明文件坏了。
            var paneSizesOk = loaded.PaneSizes is { Length: 3 } sizes
                              && sizes.All(s => s >= 0 && !double.IsNaN(s) && !double.IsInfinity(s))
                              && sizes.Any(s => s > 0);

            // 右栏宽度：0/负数会让右栏消失，NaN/Infinity 会让布局崩。
            // 坏就单独丢弃这个字段，不牵连 PaneSizes。
            var width = loaded.RightbarWidth;
            var widthOk = width is { } w
                          && !double.IsNaN(w) && !double.IsInfinity(w) && w > 0;

            var sidebarW = loaded.SidebarWidth;
            var sidebarWidthOk = sidebarW is { } sw
                                 && !double.IsNaN(sw) && !double.IsInfinity(sw) && sw > 0;

            // **每个字段独立保留，不因别的字段坏就整份丢弃**。
            //
            // 这是同一个 bug 的第三次出现：先是 RightbarWidth 嵌在 PaneSizes
            // 分支里，再是"两项都无效就返回空设置"——而**只存偏好、没存布局**
            // 是完全合法的场景（新用户第一次改工作详情就是这样），
            // 那时两项都是 false，整份设置被扔，偏好永远存不下来。
            // 检查 `工作详情落盘往返` 抓到的。
            var recentWorkspaces = loaded.RecentWorkspaces?
                .Select(WorkspaceCatalog.NormalizePath)
                .Where(p => p.Length > 0)
                .Distinct(WorkspaceCatalog.PathComparer)
                .Take(WorkspaceCatalog.MaxRecentWorkspaces)
                .ToArray();

            var activeWorkspace = WorkspaceCatalog.NormalizePath(loaded.ActiveWorkspace);
            var pluginDir = WorkspaceCatalog.NormalizePath(loaded.PluginDirectory);
            var feedUrl = string.IsNullOrWhiteSpace(loaded.PluginFeedUrl) ? null : loaded.PluginFeedUrl.Trim();
            var themeAppearance = loaded.ThemeAppearance?.Trim().ToLowerInvariant() switch
            {
                "light" => "light",
                "dark" => "dark",
                "system" => "system",
                _ => null,
            };

            var winW = loaded.WindowWidth is { } ww && !double.IsNaN(ww) && !double.IsInfinity(ww) && ww >= 640 && ww <= 10000
                ? ww : (double?)null;
            var winH = loaded.WindowHeight is { } wh && !double.IsNaN(wh) && !double.IsInfinity(wh) && wh >= 480 && wh <= 10000
                ? wh : (double?)null;
            var winX = loaded.WindowX is { } wx && wx >= -4000 && wx <= 16000 ? wx : (int?)null;
            var winY = loaded.WindowY is { } wy && wy >= -4000 && wy <= 16000 ? wy : (int?)null;
            var workspaceTitles = loaded.WorkspaceTitles is { Count: > 0 }
                ? loaded.WorkspaceTitles
                    .Select(kv => (Key: WorkspaceCatalog.NormalizePath(kv.Key), Val: kv.Value?.Trim() ?? string.Empty))
                    .Where(x => x.Key.Length > 0 && x.Val.Length > 0)
                    .GroupBy(x => x.Key, WorkspaceCatalog.PathComparer)
                    .ToDictionary(g => g.Key, g => g.First().Val, WorkspaceCatalog.PathComparer)
                : null;
            var deletedWorkspaces = loaded.DeletedWorkspaces?
                .Select(WorkspaceCatalog.NormalizePath)
                .Where(p => p.Length > 0)
                .Distinct(WorkspaceCatalog.PathComparer)
                .ToArray();

            return new AppSettings
            {
                PaneSizes = paneSizesOk ? loaded.PaneSizes : null,
                RightbarWidth = widthOk ? width : null,
                SidebarWidth = sidebarWidthOk ? sidebarW : null,
                // 偏好三件套原样带回（坏值由 ChatPresentation 解析时兜底）
                TranscriptView = loaded.TranscriptView,
                CollapseTiming = loaded.CollapseTiming,
                FoldedReplies = loaded.FoldedReplies,
                ActiveWorkspace = activeWorkspace.Length > 0 ? activeWorkspace : null,
                RecentWorkspaces = recentWorkspaces is { Length: > 0 } ? recentWorkspaces : null,
                SessionListMode = loaded.SessionListMode,
                SessionOrderBy = loaded.SessionOrderBy,
                ArchivedFilter = loaded.ArchivedFilter,
                PinnedSessionIds = loaded.PinnedSessionIds?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray(),
                ArchivedSessionIds = loaded.ArchivedSessionIds?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray(),
                ManualSessionOrder = loaded.ManualSessionOrder?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray(),
                WorkspaceTitles = workspaceTitles is { Count: > 0 } ? workspaceTitles : null,
                DeletedWorkspaces = deletedWorkspaces is { Length: > 0 } ? deletedWorkspaces : null,
                PreferredOpenInApp = string.IsNullOrWhiteSpace(loaded.PreferredOpenInApp) ? null : loaded.PreferredOpenInApp.Trim(),
                PluginDirectory = pluginDir.Length > 0 ? pluginDir : null,
                PluginFeedUrl = feedUrl,
                ThemeAppearance = themeAppearance,
                ReducedMotion = loaded.ReducedMotion,
                WindowWidth = winW,
                WindowHeight = winH,
                WindowX = winX,
                WindowY = winY,
                WindowMaximized = loaded.WindowMaximized,
                NotificationsEnabled = loaded.NotificationsEnabled,
                AgentTeamEnabled = loaded.AgentTeamEnabled,
                ReasoningEffort = string.IsNullOrWhiteSpace(loaded.ReasoningEffort) ? null : loaded.ReasoningEffort.Trim().ToLowerInvariant(),
                ExperimentalPlugins = loaded.ExperimentalPlugins,
            };
        }
        catch
        {
            return new AppSettings();
        }
    }

    /// <summary>写入。失败静默——存不下布局不该打断用户。</summary>
    /// <param name="store">存储实现。null 时用桌面实现（文件）。</param>
    public void Save(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.Write(FileName, JsonSerializer.Serialize(this, JsonOptions));
    }
}
