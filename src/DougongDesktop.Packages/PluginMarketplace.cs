using System.Text.Json;
using System.Text.Json.Serialization;

namespace DougongDesktop.Ui.Core;

/// <summary>插件市场条目的安装状态（P8e E2）。</summary>
public enum MarketplaceInstallState
{
    NotInstalled,
    Installed,
    UpdateAvailable,
    Installing,
}

/// <summary>插件市场中的单个可发现插件条目（统一 NuGet 搜索、JSON 市场索引与本地包目录）。</summary>
public sealed record MarketplacePluginEntry(
    string PackageId,
    string Version,
    string Title,
    string Description,
    string Authors,
    IReadOnlyList<string> Tags,
    long? Downloads,
    string SourceName,
    string SourceUrl,
    string? ProjectUrl = null,
    string? SlotHint = null,
    string? LocalPackagePath = null,
    bool IsPrerelease = false);

/// <summary>合并本地已安装状态后的市场展示行。</summary>
public sealed record MarketplaceCatalogItem(
    MarketplacePluginEntry Entry,
    MarketplaceInstallState InstallState,
    string? InstalledVersion = null);

/// <summary>一次市场搜索/索引拉取的结果（错误如实回传，不伪造数据）。</summary>
public sealed record MarketplaceSearchResult(
    string Query,
    string FeedUrl,
    string SourceLabel,
    IReadOnlyList<MarketplacePluginEntry> Entries,
    int TotalHits,
    string? Error = null);

/// <summary>自定义 JSON 插件市场索引文档格式（兼容静态 HTTPS 索引与本地索引文件）。</summary>
public sealed record MarketplaceIndexDocument(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("feedUrl")] string? FeedUrl,
    [property: JsonPropertyName("plugins")] IReadOnlyList<MarketplaceIndexEntry>? Plugins);

/// <summary>自定义 JSON 索引中的单条插件声明。</summary>
public sealed record MarketplaceIndexEntry(
    [property: JsonPropertyName("packageId")] string PackageId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("authors")] string? Authors = null,
    [property: JsonPropertyName("tags")] IReadOnlyList<string>? Tags = null,
    [property: JsonPropertyName("slotHint")] string? SlotHint = null,
    [property: JsonPropertyName("projectUrl")] string? ProjectUrl = null,
    [property: JsonPropertyName("packagePath")] string? PackagePath = null,
    [property: JsonPropertyName("downloads")] long? Downloads = null);

/// <summary>
/// 插件市场客户端（P8e E2）：支持三类真实数据源的索引搜索与状态投影。
/// </summary>
/// <remarks>
/// <list type="number">
///   <item><b>NuGet v3 搜索服务</b>（默认 <c>nuget.org</c> 或任意私有 NuGet v3 源）：通过服务索引发现 <c>SearchQueryService</c> 并在线检索；</item>
///   <item><b>自定义 JSON 市场索引</b>（本地 <c>.json</c> 文件或返回含 <c>plugins</c> 字段的 HTTPS 地址）：支持精选目录离线/内网分发；</item>
///   <item><b>本地 <c>.nupkg</c> 目录源</b>：扫描目录内全部 <c>.nupkg</c> 并读取 <c>.nuspec</c> 元数据，无需外网即可搜索与安装。</item>
/// </list>
/// </remarks>
public sealed class PluginMarketplaceClient : IDisposable
{
    public const string DefaultDiscoveryQuery = "Dougong";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly NuGetPluginInstaller _installer;
    private readonly bool _ownsHttp;
    private readonly bool _ownsInstaller;

    public PluginMarketplaceClient(
        HttpClient? httpClient = null,
        NuGetPluginInstaller? installer = null,
        bool ownsHttpClient = false)
    {
        if (httpClient is null)
        {
            _http = NuGetPluginInstaller.CreateDefaultHttpClient();
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = ownsHttpClient;
        }

        if (installer is null)
        {
            _installer = new NuGetPluginInstaller(_http, ownsHttpClient: false);
            _ownsInstaller = true;
        }
        else
        {
            _installer = installer;
            _ownsInstaller = false;
        }
    }

    /// <summary>
    /// 在指定插件源中检索插件（支持 NuGet v3、JSON 市场索引、本地 .nupkg 目录）。
    /// </summary>
    public async Task<MarketplaceSearchResult> SearchAsync(
        string? query,
        string? feedUrl = null,
        bool includePrerelease = true,
        int take = 20,
        CancellationToken ct = default)
    {
        var normalizedQuery = query?.Trim() ?? string.Empty;
        var effectiveFeed = string.IsNullOrWhiteSpace(feedUrl)
            ? NuGetPluginInstaller.DefaultServiceIndexUrl
            : feedUrl.Trim();
        var clampedTake = Math.Clamp(take, 1, 50);

        try
        {
            // 1. 本地目录源（*.nupkg）
            if (NuGetPluginInstaller.TryResolveLocalDirectory(effectiveFeed, out var localDir))
                return SearchLocalDirectory(normalizedQuery, localDir, includePrerelease, clampedTake);

            // 2. 本地 JSON 市场索引文件
            if (TryResolveLocalJsonFile(effectiveFeed, out var localJson))
            {
                var raw = await File.ReadAllTextAsync(localJson, ct).ConfigureAwait(false);
                var baseDir = Path.GetDirectoryName(localJson);
                return ParseAndFilterJsonIndex(raw, normalizedQuery, effectiveFeed, baseDir, clampedTake);
            }

            // 3. 远程 HTTP(S) 源：探测是自定义 JSON 市场索引还是 NuGet v3 Service Index
            using var response = await _http.GetAsync(effectiveFeed, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            using (var probeDoc = JsonDocument.Parse(content))
            {
                if (probeDoc.RootElement.ValueKind == JsonValueKind.Object
                    && probeDoc.RootElement.TryGetProperty("plugins", out var pluginsEl)
                    && pluginsEl.ValueKind == JsonValueKind.Array)
                {
                    return ParseAndFilterJsonIndex(content, normalizedQuery, effectiveFeed, baseDir: null, clampedTake);
                }
            }

            // 按 NuGet v3 Service Index 解析搜索服务
            var endpoints = await _installer.DiscoverEndpointsAsync(effectiveFeed, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(endpoints.SearchQueryService))
            {
                return new MarketplaceSearchResult(
                    normalizedQuery,
                    effectiveFeed,
                    "NuGet v3",
                    [],
                    0,
                    Error: "当前 NuGet 源未提供 SearchQueryService，但仍可通过下方「NuGet 直接安装」按包 ID 安装。");
            }

            var searchTerm = normalizedQuery.Length == 0 ? DefaultDiscoveryQuery : normalizedQuery;
            var sep = endpoints.SearchQueryService.Contains('?') ? "&" : "?";
            var searchUrl =
                $"{endpoints.SearchQueryService}{sep}q={Uri.EscapeDataString(searchTerm)}" +
                $"&prerelease={(includePrerelease ? "true" : "false")}" +
                $"&take={clampedTake}&semVerLevel=2.0.0";

            using var searchResp = await _http.GetAsync(searchUrl, ct).ConfigureAwait(false);
            searchResp.EnsureSuccessStatusCode();

            await using var stream = await searchResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var searchDoc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var totalHits = searchDoc.RootElement.TryGetProperty("totalHits", out var totalEl)
                            && totalEl.ValueKind == JsonValueKind.Number
                ? totalEl.GetInt32()
                : 0;

            var entries = new List<MarketplacePluginEntry>();
            if (searchDoc.RootElement.TryGetProperty("data", out var dataEl)
                && dataEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dataEl.EnumerateArray())
                {
                    var parsed = ParseNuGetSearchItem(item, effectiveFeed);
                    if (parsed is not null)
                        entries.Add(parsed);
                }
            }

            if (totalHits < entries.Count)
                totalHits = entries.Count;

            return new MarketplaceSearchResult(
                Query: normalizedQuery,
                FeedUrl: effectiveFeed,
                SourceLabel: DescribeFeedLabel(effectiveFeed),
                Entries: entries,
                TotalHits: totalHits);
        }
        catch (OperationCanceledException)
        {
            return new MarketplaceSearchResult(
                normalizedQuery,
                effectiveFeed,
                DescribeFeedLabel(effectiveFeed),
                [],
                0,
                Error: "搜索已取消。");
        }
        catch (Exception ex)
        {
            return new MarketplaceSearchResult(
                normalizedQuery,
                effectiveFeed,
                DescribeFeedLabel(effectiveFeed),
                [],
                0,
                Error: $"无法连接插件源（{ex.Message}）。可检查网络、改用本地 .nupkg 目录源，或直接从本地 .nupkg 文件安装。");
        }
    }

    /// <summary>把市场搜索条目与本地已安装 NuGet 包状态合并，算出每行的安装/可更新状态。</summary>
    public static IReadOnlyList<MarketplaceCatalogItem> ProjectWithInstalledState(
        IReadOnlyList<MarketplacePluginEntry> entries,
        IReadOnlyList<InstalledPluginPackage> installed,
        IReadOnlySet<string>? installingPackageIds = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(installed);

        var installedById = new Dictionary<string, InstalledPluginPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in installed)
            installedById[pkg.PackageId] = pkg;

        var result = new List<MarketplaceCatalogItem>(entries.Count);
        foreach (var entry in entries)
        {
            var isInstalling = installingPackageIds?.Contains(entry.PackageId) == true;
            if (isInstalling)
            {
                installedById.TryGetValue(entry.PackageId, out var curPkg);
                result.Add(new MarketplaceCatalogItem(entry, MarketplaceInstallState.Installing, curPkg?.Version));
                continue;
            }

            if (installedById.TryGetValue(entry.PackageId, out var existing))
            {
                var state = IsNewerVersion(entry.Version, existing.Version)
                    ? MarketplaceInstallState.UpdateAvailable
                    : MarketplaceInstallState.Installed;
                result.Add(new MarketplaceCatalogItem(entry, state, existing.Version));
            }
            else
            {
                result.Add(new MarketplaceCatalogItem(entry, MarketplaceInstallState.NotInstalled));
            }
        }

        return result;
    }

    /// <summary>格式化下载量，便于在市场列表中紧凑阅读。</summary>
    public static string FormatDownloads(long? downloads) => downloads switch
    {
        null => string.Empty,
        >= 1_000_000 => $"{downloads.Value / 1_000_000.0:0.0}M 下载",
        >= 10_000 => $"{downloads.Value / 10_000.0:0.0}万 下载",
        _ => $"{downloads.Value:N0} 下载",
    };

    private static MarketplaceSearchResult SearchLocalDirectory(
        string query,
        string localDir,
        bool includePrerelease,
        int take)
    {
        var grouped = new Dictionary<string, List<(string FilePath, NuGetNuspecMetadata Meta)>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(localDir, "*.nupkg", SearchOption.TopDirectoryOnly))
        {
            var meta = NuGetPluginInstaller.ReadNuspecMetadataFromFile(file);
            if (meta is null) continue;

            if (!grouped.TryGetValue(meta.Id, out var list))
                grouped[meta.Id] = list = [];
            list.Add((file, meta));
        }

        var entries = new List<MarketplacePluginEntry>();
        foreach (var (_, candidates) in grouped)
        {
            var bestVer = NuGetPluginInstaller.SelectBestVersion(
                candidates.Select(c => c.Meta.Version).ToArray(),
                includePrerelease);
            if (bestVer is null) continue;

            var chosen = candidates.First(c =>
                string.Equals(c.Meta.Version, bestVer, StringComparison.OrdinalIgnoreCase));
            var meta = chosen.Meta;

            var entry = new MarketplacePluginEntry(
                PackageId: meta.Id,
                Version: meta.Version,
                Title: string.IsNullOrWhiteSpace(meta.Title) ? meta.Id : meta.Title,
                Description: string.IsNullOrWhiteSpace(meta.Description) ? "本地 .nupkg 插件包" : meta.Description,
                Authors: string.IsNullOrWhiteSpace(meta.Authors) ? "本地包" : meta.Authors,
                Tags: meta.Tags,
                Downloads: null,
                SourceName: "本地目录源",
                SourceUrl: localDir,
                ProjectUrl: meta.ProjectUrl,
                LocalPackagePath: chosen.FilePath,
                IsPrerelease: NuGetVersionKey.TryParse(meta.Version, out var key) && key.IsPrerelease);

            if (MatchesQuery(entry, query))
                entries.Add(entry);
        }

        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.PackageId, b.PackageId));
        var total = entries.Count;
        if (entries.Count > take)
            entries = entries.Take(take).ToList();

        return new MarketplaceSearchResult(
            Query: query,
            FeedUrl: localDir,
            SourceLabel: $"本地目录（{Path.GetFileName(localDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}）",
            Entries: entries,
            TotalHits: total);
    }

    private static MarketplaceSearchResult ParseAndFilterJsonIndex(
        string json,
        string query,
        string feedUrl,
        string? baseDir,
        int take)
    {
        var doc = JsonSerializer.Deserialize<MarketplaceIndexDocument>(json, JsonOptions);
        if (doc?.Plugins is null)
        {
            return new MarketplaceSearchResult(
                query, feedUrl, "市场索引", [], 0,
                Error: "JSON 市场索引格式无效：缺少 plugins 数组。");
        }

        var sourceName = string.IsNullOrWhiteSpace(doc.Name) ? "自定义市场索引" : doc.Name.Trim();
        var effectivePackageFeed = string.IsNullOrWhiteSpace(doc.FeedUrl) ? feedUrl : doc.FeedUrl.Trim();
        var entries = new List<MarketplacePluginEntry>();

        foreach (var item in doc.Plugins)
        {
            if (string.IsNullOrWhiteSpace(item.PackageId) || string.IsNullOrWhiteSpace(item.Version))
                continue;

            string? localPkgPath = null;
            if (!string.IsNullOrWhiteSpace(item.PackagePath))
            {
                localPkgPath = Path.IsPathRooted(item.PackagePath) || baseDir is null
                    ? item.PackagePath
                    : Path.GetFullPath(Path.Combine(baseDir, item.PackagePath));
            }

            var entry = new MarketplacePluginEntry(
                PackageId: item.PackageId.Trim(),
                Version: item.Version.Trim(),
                Title: string.IsNullOrWhiteSpace(item.Title) ? item.PackageId.Trim() : item.Title.Trim(),
                Description: item.Description?.Trim() ?? string.Empty,
                Authors: string.IsNullOrWhiteSpace(item.Authors) ? "社区作者" : item.Authors.Trim(),
                Tags: item.Tags ?? [],
                Downloads: item.Downloads,
                SourceName: sourceName,
                SourceUrl: effectivePackageFeed,
                ProjectUrl: item.ProjectUrl,
                SlotHint: item.SlotHint,
                LocalPackagePath: localPkgPath,
                IsPrerelease: NuGetVersionKey.TryParse(item.Version, out var key) && key.IsPrerelease);

            if (MatchesQuery(entry, query))
                entries.Add(entry);
        }

        var total = entries.Count;
        if (entries.Count > take)
            entries = entries.Take(take).ToList();

        return new MarketplaceSearchResult(
            Query: query,
            FeedUrl: effectivePackageFeed,
            SourceLabel: sourceName,
            Entries: entries,
            TotalHits: total);
    }

    private static MarketplacePluginEntry? ParseNuGetSearchItem(JsonElement item, string feedUrl)
    {
        var id = ReadString(item, "id");
        var version = ReadString(item, "version");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
            return null;

        var title = ReadString(item, "title");
        var description = ReadString(item, "description") ?? string.Empty;
        var authors = ReadStringOrArray(item, "authors");
        var tags = ReadStringList(item, "tags");
        var projectUrl = ReadString(item, "projectUrl");

        long? downloads = null;
        if (item.TryGetProperty("totalDownloads", out var dlEl) && dlEl.ValueKind == JsonValueKind.Number
            && dlEl.TryGetInt64(out var dl))
        {
            downloads = dl;
        }

        return new MarketplacePluginEntry(
            PackageId: id,
            Version: version,
            Title: string.IsNullOrWhiteSpace(title) ? id : title,
            Description: description,
            Authors: string.IsNullOrWhiteSpace(authors) ? "NuGet 作者" : authors,
            Tags: tags,
            Downloads: downloads,
            SourceName: DescribeFeedLabel(feedUrl),
            SourceUrl: feedUrl,
            ProjectUrl: projectUrl,
            IsPrerelease: NuGetVersionKey.TryParse(version, out var key) && key.IsPrerelease);
    }

    private static bool MatchesQuery(MarketplacePluginEntry entry, string query)
    {
        if (query.Length == 0) return true;

        return entry.PackageId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Authors.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (entry.SlotHint?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || entry.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsNewerVersion(string candidate, string installed)
    {
        if (NuGetVersionKey.TryParse(candidate, out var cKey)
            && NuGetVersionKey.TryParse(installed, out var iKey))
        {
            return cKey.CompareTo(iKey) > 0;
        }

        return !string.Equals(candidate, installed, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryResolveLocalJsonFile(string feedUrl, out string filePath)
    {
        filePath = string.Empty;
        if (Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile && File.Exists(uri.LocalPath))
            {
                filePath = uri.LocalPath;
                return true;
            }

            if (uri.Scheme is "http" or "https")
                return false;
        }

        if (File.Exists(feedUrl))
        {
            filePath = Path.GetFullPath(feedUrl);
            return true;
        }

        return false;
    }

    private static string DescribeFeedLabel(string feedUrl)
    {
        if (Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return uri.Host;

        return "本地源";
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;

    private static string ReadStringOrArray(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var value)) return string.Empty;

        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()?.Trim() ?? string.Empty;

        if (value.ValueKind == JsonValueKind.Array)
        {
            var items = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                    items.Add(s.Trim());
            }

            return string.Join(", ", items);
        }

        return string.Empty;
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var value)) return [];

        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            return string.IsNullOrWhiteSpace(raw)
                ? []
                : raw.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var items = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                    items.Add(s.Trim());
            }

            return items;
        }

        return [];
    }

    public void Dispose()
    {
        if (_ownsInstaller)
            _installer.Dispose();
        if (_ownsHttp)
            _http.Dispose();
    }
}
