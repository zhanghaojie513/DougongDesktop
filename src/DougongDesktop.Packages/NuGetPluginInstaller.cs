using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DougongDesktop.Ui.Core;

/// <summary>NuGet v3 服务端点发现结果。</summary>
public sealed record NuGetServiceEndpoints(
    string ServiceIndexUrl,
    string PackageBaseAddress,
    string? SearchQueryService);

/// <summary>从 <c>.nupkg</c> 内部 <c>.nuspec</c> 解析出的包元数据。</summary>
public sealed record NuGetNuspecMetadata(
    string Id,
    string Version,
    string? Title,
    string? Authors,
    string? Description,
    IReadOnlyList<string> Tags,
    string? ProjectUrl);

/// <summary>已解包落盘的 NuGet 插件包清单（对应包目录内的 <c>.dougong-package.json</c>）。</summary>
public sealed record InstalledPluginPackage(
    [property: JsonPropertyName("packageId")] string PackageId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("installDirectory")] string InstallDirectory,
    [property: JsonPropertyName("entryDirectory")] string EntryDirectory,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("installedAtUtc")] DateTimeOffset InstalledAtUtc,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("authors")] string? Authors = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("targetFramework")] string? TargetFramework = null);

/// <summary>NuGet 插件安装结果（含解包落盘清单与即时热加载诊断）。</summary>
public sealed record NuGetPackageInstallResult(
    bool Succeeded,
    InstalledPluginPackage? Package,
    IReadOnlyList<ExtensionLoadResult> LoadResults,
    string? Error = null);

/// <summary>
/// SemVer 2.0 兼容的 NuGet 版本排序键。
/// </summary>
/// <remarks>
/// 不能用字典序排版本（否则 <c>"1.10.0"</c> 会排在 <c>"1.2.0"</c> 前面）。
/// </remarks>
public readonly struct NuGetVersionKey : IComparable<NuGetVersionKey>
{
    public string Original { get; }
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public int Revision { get; }
    public string Prerelease { get; }
    public bool IsPrerelease => Prerelease.Length > 0;

    private NuGetVersionKey(
        string original,
        int major,
        int minor,
        int patch,
        int revision,
        string prerelease)
    {
        Original = original;
        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = revision;
        Prerelease = prerelease;
    }

    public static bool TryParse(string? raw, out NuGetVersionKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        // 去掉 +buildMetadata
        var plusIdx = trimmed.IndexOf('+');
        var withoutMeta = plusIdx >= 0 ? trimmed[..plusIdx] : trimmed;

        var dashIdx = withoutMeta.IndexOf('-');
        var corePart = dashIdx >= 0 ? withoutMeta[..dashIdx] : withoutMeta;
        var prePart = dashIdx >= 0 ? withoutMeta[(dashIdx + 1)..] : string.Empty;

        var segments = corePart.Split('.');
        if (segments.Length is < 1 or > 4) return false;

        var nums = new int[4];
        for (var i = 0; i < segments.Length; i++)
        {
            if (!int.TryParse(segments[i], out var value) || value < 0)
                return false;
            nums[i] = value;
        }

        key = new NuGetVersionKey(trimmed, nums[0], nums[1], nums[2], nums[3], prePart);
        return true;
    }

    public int CompareTo(NuGetVersionKey other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        c = Revision.CompareTo(other.Revision);
        if (c != 0) return c;

        // 稳定版高于同主版本号的预发布版
        if (!IsPrerelease && other.IsPrerelease) return 1;
        if (IsPrerelease && !other.IsPrerelease) return -1;
        if (!IsPrerelease && !other.IsPrerelease) return 0;

        var leftParts = Prerelease.Split('.');
        var rightParts = other.Prerelease.Split('.');
        var min = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < min; i++)
        {
            var leftIsNum = int.TryParse(leftParts[i], out var leftNum);
            var rightIsNum = int.TryParse(rightParts[i], out var rightNum);
            if (leftIsNum && rightIsNum)
            {
                c = leftNum.CompareTo(rightNum);
                if (c != 0) return c;
            }
            else if (leftIsNum != rightIsNum)
            {
                // SemVer：纯数字标识优先级低于非数字标识
                return leftIsNum ? -1 : 1;
            }
            else
            {
                c = StringComparer.OrdinalIgnoreCase.Compare(leftParts[i], rightParts[i]);
                if (c != 0) return c;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }
}

/// <summary>
/// NuGet v3 Flat Container + 本地 <c>.nupkg</c> 插件安装器（P8e E3）。
/// </summary>
/// <remarks>
/// <b>为什么自建而不是调 SDK</b>：Dougong SDK 明确不做包管理器，
/// 本类直接按 NuGet v3 公开协议走 Flat Container（<c>PackageBaseAddress/3.0.0</c>）：
/// <list type="number">
///   <item>读服务索引发现 <c>PackageBaseAddress/3.0.0</c>；</item>
///   <item>拉 <c>{base}/{idLower}/index.json</c> 解析最新版本（或使用指定版本）；</item>
///   <item>拉 <c>{base}/{idLower}/{verLower}/{idLower}.{verLower}.nupkg</c>（含 64 MB 大小上限）；</item>
///   <item>防 Zip-Slip 解包最匹配的 <c>lib/&lt;tfm&gt;/</c> 程序集到独立包目录并写 <c>.dougong-package.json</c>；</item>
///   <item>交给 <see cref="IPackageActivation"/> 独立 ALC 热加载，卸载时先释放 ALC 再删包目录。</item>
/// </list>
/// </remarks>
public sealed class NuGetPluginInstaller : IDisposable
{
    public const string DefaultServiceIndexUrl = "https://api.nuget.org/v3/index.json";
    public const string ManifestFileName = ".dougong-package.json";
    public const long MaxPackageBytes = 64L * 1024 * 1024;
    public const long MaxExtractedBytes = 128L * 1024 * 1024;

    private static readonly Regex PackageIdRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VersionRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9.+-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] PreferredBaseTfms =
    [
        "net11.0",
        "net10.0",
        "net9.0",
        "net8.0",
        "net7.0",
        "net6.0",
        "net5.0",
        "netstandard2.1",
        "netstandard2.0",
    ];

    private static readonly object PackageChanges = new();
    private readonly Action<Action> _activate;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, NuGetServiceEndpoints> _endpointCache = new(StringComparer.OrdinalIgnoreCase);

    public NuGetPluginInstaller(HttpClient? httpClient = null, bool ownsHttpClient = false, Action<Action>? activate = null)
    {
        _activate = activate ?? (action => action());
        if (httpClient is null)
        {
            _http = CreateDefaultHttpClient();
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = ownsHttpClient;
        }
    }

    internal static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DougongDesktop", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>校验 NuGet 包 ID 是否合法且不含路径穿越字符。</summary>
    public static bool IsValidPackageId(string? packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && !packageId.Contains("..", StringComparison.Ordinal)
        && PackageIdRegex.IsMatch(packageId.Trim());

    /// <summary>校验版本号是否合法且不含路径穿越字符。</summary>
    public static bool IsValidVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version)
        && !version.Contains("..", StringComparison.Ordinal)
        && VersionRegex.IsMatch(version.Trim());

    /// <summary>判断 feedUrl 是否指向本地目录（支持裸路径与 <c>file://</c> URI）。</summary>
    public static bool TryResolveLocalDirectory(string? feedUrl, out string directoryPath)
    {
        directoryPath = string.Empty;
        if (string.IsNullOrWhiteSpace(feedUrl)) return false;

        var trimmed = feedUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile)
            {
                directoryPath = uri.LocalPath;
                return Directory.Exists(directoryPath);
            }

            if (uri.Scheme is "http" or "https")
                return false;
        }

        if (Directory.Exists(trimmed))
        {
            directoryPath = Path.GetFullPath(trimmed);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 从 NuGet v3 服务索引发现 Flat Container（<c>PackageBaseAddress/3.0.0</c>）与搜索服务地址。
    /// </summary>
    public async Task<NuGetServiceEndpoints> DiscoverEndpointsAsync(
        string? serviceIndexUrl = null,
        CancellationToken ct = default)
    {
        var url = string.IsNullOrWhiteSpace(serviceIndexUrl)
            ? DefaultServiceIndexUrl
            : serviceIndexUrl.Trim();

        if (_endpointCache.TryGetValue(url, out var cached))
            return cached;

        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        string? packageBase = null;
        string? searchQuery = null;
        var searchPriority = int.MaxValue;

        if (doc.RootElement.TryGetProperty("resources", out var resources)
            && resources.ValueKind == JsonValueKind.Array)
        {
            foreach (var res in resources.EnumerateArray())
            {
                if (!res.TryGetProperty("@id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
                    continue;
                if (!res.TryGetProperty("@type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                    continue;

                var resId = idEl.GetString()?.Trim();
                var resType = typeEl.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(resId) || string.IsNullOrWhiteSpace(resType))
                    continue;

                if (packageBase is null && resType.StartsWith("PackageBaseAddress/3.0.0", StringComparison.OrdinalIgnoreCase))
                {
                    packageBase = EnsureTrailingSlash(resId);
                }
                else if (resType.StartsWith("SearchQueryService", StringComparison.OrdinalIgnoreCase))
                {
                    var priority = resType switch
                    {
                        "SearchQueryService/3.5.0" => 0,
                        "SearchQueryService/3.0.0-rc" => 1,
                        "SearchQueryService/3.0.0-beta" => 2,
                        "SearchQueryService" => 3,
                        _ => 4,
                    };
                    if (priority < searchPriority)
                    {
                        searchPriority = priority;
                        searchQuery = resId;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(packageBase))
            throw new InvalidOperationException($"NuGet 服务索引缺少 PackageBaseAddress/3.0.0：{url}");

        var endpoints = new NuGetServiceEndpoints(url, packageBase, searchQuery);
        _endpointCache[url] = endpoints;
        return endpoints;
    }

    /// <summary>查询指定包在 Flat Container 或本地目录源中的全部可用版本。</summary>
    public async Task<IReadOnlyList<string>> ListVersionsAsync(
        string packageId,
        string? feedUrl = null,
        CancellationToken ct = default)
    {
        if (!IsValidPackageId(packageId))
            throw new ArgumentException($"无效的 NuGet 包 ID：{packageId}", nameof(packageId));

        var idLower = packageId.Trim().ToLowerInvariant();

        if (TryResolveLocalDirectory(feedUrl, out var localDir))
        {
            var versions = new List<string>();
            foreach (var file in Directory.EnumerateFiles(localDir, "*.nupkg", SearchOption.TopDirectoryOnly))
            {
                var meta = ReadNuspecMetadataFromFile(file);
                if (meta is not null && string.Equals(meta.Id, idLower, StringComparison.OrdinalIgnoreCase))
                    versions.Add(meta.Version);
            }

            return SortVersionsDescending(versions);
        }

        var endpoints = await DiscoverEndpointsAsync(feedUrl, ct).ConfigureAwait(false);
        var indexUrl = $"{endpoints.PackageBaseAddress}{Uri.EscapeDataString(idLower)}/index.json";

        using var response = await _http.GetAsync(indexUrl, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return [];

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("versions", out var versionsEl)
            || versionsEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<string>();
        foreach (var item in versionsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } ver)
                list.Add(ver);
        }

        return SortVersionsDescending(list);
    }

    /// <summary>按 SemVer 规则选出最佳版本（默认优先稳定版，无稳定版或显式开启时回退最新预发布版）。</summary>
    public static string? SelectBestVersion(
        IReadOnlyList<string> versions,
        bool includePrerelease = false)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (versions.Count == 0) return null;

        var parsed = new List<NuGetVersionKey>(versions.Count);
        foreach (var ver in versions)
        {
            if (NuGetVersionKey.TryParse(ver, out var key))
                parsed.Add(key);
        }

        if (parsed.Count == 0) return versions[^1];

        parsed.Sort((a, b) => b.CompareTo(a));

        if (!includePrerelease)
        {
            var stable = parsed.FirstOrDefault(v => !v.IsPrerelease);
            if (!string.IsNullOrEmpty(stable.Original))
                return stable.Original;
        }

        return parsed[0].Original;
    }

    /// <summary>
    /// 按包 ID（与可选版本）从 NuGet Flat Container 或本地目录源下载、解包并可选热加载插件。
    /// </summary>
    public async Task<NuGetPackageInstallResult> InstallAsync(
        string packageId,
        string? version,
        string installRoot,
        string? feedUrl = null,
        IPackageActivation? loader = null,
        bool includePrerelease = false,
        CancellationToken ct = default)
    {
        if (!IsValidPackageId(packageId))
            return Fail($"无效的 NuGet 包 ID「{packageId}」：只能包含字母、数字、点、横线或下划线。");

        var normalizedId = packageId.Trim();
        var idLower = normalizedId.ToLowerInvariant();
        string? resolvedVersion = string.IsNullOrWhiteSpace(version) ? null : version.Trim();

        if (resolvedVersion is not null && !IsValidVersion(resolvedVersion))
            return Fail($"无效的版本号「{resolvedVersion}」：请使用标准 SemVer 版本（例如 1.0.0）。");

        try
        {
            // 本地目录源：直接从 *.nupkg 里找匹配包
            if (TryResolveLocalDirectory(feedUrl, out var localDir))
                return await Task.Run(() => InstallFromLocalDirectoryFeed(normalizedId, resolvedVersion, localDir, installRoot, loader, includePrerelease), ct).ConfigureAwait(false);

            var endpoints = await DiscoverEndpointsAsync(feedUrl, ct).ConfigureAwait(false);
            if (resolvedVersion is null)
            {
                var versions = await ListVersionsAsync(normalizedId, endpoints.ServiceIndexUrl, ct).ConfigureAwait(false);
                resolvedVersion = SelectBestVersion(versions, includePrerelease);
                if (resolvedVersion is null)
                    return Fail($"在插件源中未找到包「{normalizedId}」的任何可用版本。");
            }

            var verLower = resolvedVersion.ToLowerInvariant();
            var nupkgUrl = $"{endpoints.PackageBaseAddress}{Uri.EscapeDataString(idLower)}/{Uri.EscapeDataString(verLower)}/{Uri.EscapeDataString(idLower)}.{Uri.EscapeDataString(verLower)}.nupkg";

            using var response = await _http.GetAsync(nupkgUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return Fail($"找不到包 {normalizedId} {resolvedVersion}（HTTP 404）。请核对包 ID 与版本号。");

            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is { } contentLen && contentLen > MaxPackageBytes)
                return Fail($"包体积 {contentLen / (1024 * 1024)} MB 超过安全上限（{MaxPackageBytes / (1024 * 1024)} MB）。");

            await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await CopyBoundedAsync(netStream, buffer, MaxPackageBytes, ct).ConfigureAwait(false);
            buffer.Position = 0;

            return InstallFromStream(
                buffer,
                installRoot,
                expectedPackageId: normalizedId,
                expectedVersion: resolvedVersion,
                sourceLabel: endpoints.ServiceIndexUrl,
                loader: loader);
        }
        catch (OperationCanceledException)
        {
            return Fail("安装已取消。");
        }
        catch (Exception ex)
        {
            return Fail($"安装 {normalizedId} 失败：{ex.Message}");
        }
    }

    /// <summary>直接从本地 <c>.nupkg</c> 文件安装插件包。</summary>
    public NuGetPackageInstallResult InstallFromNupkgFile(
        string nupkgPath,
        string installRoot,
        string? sourceLabel = null,
        IPackageActivation? loader = null,
        string? expectedPackageId = null,
        string? expectedVersion = null)
    {
        if (string.IsNullOrWhiteSpace(nupkgPath) || !File.Exists(nupkgPath))
            return Fail($"找不到本地 .nupkg 文件：{nupkgPath}");

        try
        {
            var info = new FileInfo(nupkgPath);
            if (info.Length > MaxPackageBytes)
                return Fail($"本地包体积 {info.Length / (1024 * 1024)} MB 超过安全上限（{MaxPackageBytes / (1024 * 1024)} MB）。");

            using var fs = File.OpenRead(nupkgPath);
            return InstallFromStream(
                fs,
                installRoot,
                expectedPackageId: expectedPackageId,
                expectedVersion: expectedVersion,
                sourceLabel: sourceLabel ?? $"local:{Path.GetFileName(nupkgPath)}",
                loader: loader);
        }
        catch (Exception ex)
        {
            return Fail($"解析本地包失败：{ex.Message}");
        }
    }

    /// <summary>从 <c>.nupkg</c> 字节流安全解包到独立版本目录，并在需要时立即交给 <see cref="IPackageActivation"/> 热加载。</summary>
    public NuGetPackageInstallResult InstallFromStream(
        Stream nupkgStream,
        string installRoot,
        string? expectedPackageId = null,
        string? expectedVersion = null,
        string? sourceLabel = null,
        IPackageActivation? loader = null)
    {
        ArgumentNullException.ThrowIfNull(nupkgStream);
        if (string.IsNullOrWhiteSpace(installRoot))
            return Fail("安装目标目录不能为空。");

        string? stagingDir = null;
        try
        {
            using var archive = new ZipArchive(nupkgStream, ZipArchiveMode.Read, leaveOpen: true);

            // 预检所有条目路径，拦截 Zip-Slip
            foreach (var entry in archive.Entries)
                ValidateArchiveEntryPath(entry.FullName);

            var nuspec = ReadNuspecMetadata(archive);
            var packageId = nuspec?.Id;
            var packageVersion = nuspec?.Version;

            if (!IsValidPackageId(packageId))
                return Fail("包内缺少有效的 .nuspec 包 ID，无法安装。");
            if (!IsValidVersion(packageVersion))
                return Fail($"包「{packageId}」缺少有效的版本号，无法安装。");

            var canonicalId = packageId!.Trim();
            var canonicalVersion = packageVersion!.Trim();

            if ((expectedPackageId is not null && !string.Equals(canonicalId, expectedPackageId.Trim(), StringComparison.OrdinalIgnoreCase))
                || (expectedVersion is not null && !string.Equals(canonicalVersion, expectedVersion.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Fail($"包清单 {canonicalId} {canonicalVersion} 与所选包 {expectedPackageId} {expectedVersion} 不符。");

            var selected = SelectBestPayloadEntries(archive.Entries);
            var skillEntries = SelectSkillPayloadEntries(archive.Entries);
            if (selected.Entries.Count == 0 && skillEntries.Count == 0)
                return Fail($"包 {canonicalId} {canonicalVersion} 中未找到兼容的 lib/ 程序集或 skills/ 技能文件。");

            var rootFull = Path.GetFullPath(installRoot);
            Directory.CreateDirectory(rootFull);

            stagingDir = Path.Combine(rootFull, ".staging-" + Guid.NewGuid().ToString("N")[..10]);
            Directory.CreateDirectory(stagingDir);

            long totalExtracted = 0;
            var extractedDlls = 0;
            var extractedSkills = 0;

            foreach (var (entry, relativePath) in selected.Entries.Concat(skillEntries))
            {
                var destPath = ResolveSafeExtractPath(stagingDir, relativePath);
                var destParent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destParent))
                    Directory.CreateDirectory(destParent);

                using var entryStream = entry.Open();
                using var outStream = File.Create(destPath);
                totalExtracted += CopyBounded(entryStream, outStream, MaxExtractedBytes - totalExtracted);

                if (destPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    extractedDlls++;
                if (string.Equals(Path.GetFileName(destPath), "SKILL.md", StringComparison.OrdinalIgnoreCase))
                    extractedSkills++;
            }

            if (extractedDlls == 0 && extractedSkills == 0)
                return Fail($"包 {canonicalId} {canonicalVersion} 解包后不含任何 .dll 程序集或 SKILL.md 技能。");

            var packageRootDir = Path.Combine(rootFull, canonicalId.ToLowerInvariant());
            var finalVersionDir = Path.Combine(packageRootDir, canonicalVersion.ToLowerInvariant());

            var installedPkg = new InstalledPluginPackage(
                PackageId: canonicalId,
                Version: canonicalVersion,
                InstallDirectory: finalVersionDir,
                EntryDirectory: finalVersionDir,
                Source: string.IsNullOrWhiteSpace(sourceLabel) ? DefaultServiceIndexUrl : sourceLabel.Trim(),
                InstalledAtUtc: DateTimeOffset.UtcNow,
                Title: nuspec?.Title,
                Authors: nuspec?.Authors,
                Description: nuspec?.Description,
                TargetFramework: string.IsNullOrEmpty(selected.TargetFramework) ? null : selected.TargetFramework);

            var manifestPath = Path.Combine(stagingDir, ManifestFileName);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(installedPkg, JsonOptions));

            NuGetPackageInstallResult? result = null;
            _activate(() =>
            {
                lock (PackageChanges)
                    result = ActivatePackage(stagingDir, packageRootDir, installedPkg, loader);
            });
            return result!;
        }
        catch (Exception ex)
        {
            return Fail($"解包安装失败：{ex.Message}");
        }
        finally
        {
            if (stagingDir is not null)
                TryDeleteDirectory(stagingDir);
        }
    }

    private static NuGetPackageInstallResult ActivatePackage(
        string staging, string packageRoot, InstalledPluginPackage package, IPackageActivation? loader)
    {
        Directory.CreateDirectory(packageRoot);
        var destination = package.InstallDirectory;
        if (File.Exists(destination) || (Directory.Exists(destination) && !IsManagedVersion(destination)))
            return Fail($"安装位置已被占用：{destination}");

        var backup = Path.Combine(Path.GetDirectoryName(packageRoot)!, ".backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        var previous = Directory.GetDirectories(packageRoot).Where(IsManagedVersion).ToArray();
        var active = LoadedUnder(loader, previous);
        var published = false;
        try
        {
            foreach (var extension in active) loader!.Unload(extension);
            foreach (var dir in previous)
                Directory.Move(dir, Path.Combine(backup, Path.GetFileName(dir)));
            Directory.Move(staging, destination);
            published = true;
            var results = loader?.LoadFromDirectory(destination) ?? [];
            var failed = results.FirstOrDefault(r => r.Status is ExtensionLoadStatus.Failed or ExtensionLoadStatus.Rejected or ExtensionLoadStatus.Ambiguous);
            if (failed is not null || (active.Length > 0 && !results.Any(r => r.Status == ExtensionLoadStatus.Loaded)))
                throw new InvalidDataException(failed?.Reason ?? "新版未提供可激活的 UI 插件。");
            TryDeleteDirectory(backup);
            return new(true, package, results);
        }
        catch
        {
            if (published)
            {
                foreach (var extension in LoadedUnder(loader, [destination])) loader!.Unload(extension);
                Directory.Move(destination, staging);
            }
            foreach (var dir in Directory.GetDirectories(backup))
                Directory.Move(dir, Path.Combine(packageRoot, Path.GetFileName(dir)));
            foreach (var extension in active)
            {
                var restored = loader!.LoadOne(extension.SourcePath!);
                if (restored.Status != ExtensionLoadStatus.Loaded)
                    throw new IOException($"旧版已恢复到磁盘，重新激活失败：{restored.Reason}");
            }
            TryDeleteDirectory(backup);
            throw;
        }
    }

    private static bool IsUnderDirectory(string path, string directory) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
            + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static IEnumerable<string> PackageManifests(string root) =>
        Directory.EnumerateDirectories(root)
            .Where(dir => !Path.GetFileName(dir).StartsWith(".", StringComparison.Ordinal))
            .SelectMany(dir => Directory.EnumerateFiles(dir, ManifestFileName, SearchOption.AllDirectories));

    /// <summary>列出指定插件根目录下所有由 NuGet 安装器管理的已安装包。</summary>
    public static IReadOnlyList<InstalledPluginPackage> ListInstalled(string? installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot) || !Directory.Exists(installRoot))
            return [];

        var list = new List<InstalledPluginPackage>();
        foreach (var manifest in PackageManifests(installRoot))
        {
            try
            {
                var text = File.ReadAllText(manifest);
                var pkg = JsonSerializer.Deserialize<InstalledPluginPackage>(text, JsonOptions);
                if (pkg is null || string.IsNullOrWhiteSpace(pkg.PackageId)) continue;

                var dir = Path.GetDirectoryName(manifest) ?? pkg.EntryDirectory;
                list.Add(pkg with { InstallDirectory = dir, EntryDirectory = dir });
            }
            catch
            {
                // 损坏的单个清单不阻塞其他包
            }
        }

        return list
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(p => p.InstalledAtUtc)
            .ToArray();
    }

    /// <summary>卸载指定 NuGet 包：先从 <see cref="IPackageActivation"/> 热卸载对应插件，再删除包目录。</summary>
    public static bool Uninstall(
        string installRoot,
        string packageId,
        IPackageActivation? loader = null)
    {
        if (string.IsNullOrWhiteSpace(installRoot) || !IsValidPackageId(packageId))
            return false;

        var packageRootDir = Path.Combine(Path.GetFullPath(installRoot), packageId.Trim().ToLowerInvariant());
        if (!Directory.Exists(packageRootDir))
            return false;

        lock (PackageChanges)
        {
            IPackageExtension[] active = [];
            try
            {
                var versions = Directory.GetDirectories(packageRootDir).Where(IsManagedVersion).ToArray();
                if (versions.Length == 0) return false;
                active = LoadedUnder(loader, versions);
                foreach (var extension in active) loader!.Unload(extension);
                foreach (var version in versions) Directory.Delete(version, recursive: true);
                if (!Directory.EnumerateFileSystemEntries(packageRootDir).Any()) Directory.Delete(packageRootDir);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var extension in active)
                    if (File.Exists(extension.SourcePath) && !loader!.Loaded.Contains(extension))
                        loader.LoadOne(extension.SourcePath);
                return false;
            }
        }
    }

    /// <summary>从 <c>.nupkg</c> 文件读取 <c>.nuspec</c> 元数据。</summary>
    public static NuGetNuspecMetadata? ReadNuspecMetadataFromFile(string nupkgPath)
    {
        try
        {
            using var fs = File.OpenRead(nupkgPath);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            return ReadNuspecMetadata(archive);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从已打开的 <see cref="ZipArchive"/> 中解析根级 <c>.nuspec</c> 元数据。</summary>
    public static NuGetNuspecMetadata? ReadNuspecMetadata(ZipArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        var nuspecEntry = archive.Entries.FirstOrDefault(e =>
            !e.FullName.Contains('/') && !e.FullName.Contains('\\')
            && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));

        if (nuspecEntry is null) return null;

        using var stream = nuspecEntry.Open();
        var doc = XDocument.Load(stream);
        var metadata = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
        if (metadata is null) return null;

        string? Read(string localName) =>
            metadata.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();

        var id = Read("id");
        var version = Read("version");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
            return null;

        var tagsRaw = Read("tags");
        var tags = string.IsNullOrWhiteSpace(tagsRaw)
            ? Array.Empty<string>()
            : tagsRaw.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new NuGetNuspecMetadata(
            Id: id,
            Version: version,
            Title: Read("title"),
            Authors: Read("authors"),
            Description: Read("description"),
            Tags: tags,
            ProjectUrl: Read("projectUrl"));
    }

    /// <summary>解析并校验归档条目路径，阻止任何 Zip-Slip 越界写入。</summary>
    public static string ResolveSafeExtractPath(string targetRoot, string relativeEntryPath)
    {
        ValidateArchiveEntryPath(relativeEntryPath);

        var rootFull = Path.GetFullPath(targetRoot);
        var normalizedRoot = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        var normalizedRel = relativeEntryPath.Replace('\\', '/').TrimStart('/');
        var combined = Path.GetFullPath(Path.Combine(rootFull, normalizedRel));

        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"检测到非法压缩包路径（Zip-Slip）：{relativeEntryPath}");

        return combined;
    }

    /// <summary>根据当前运行平台选择最匹配的 <c>lib/&lt;tfm&gt;/</c> 负载条目。</summary>
    internal static (string TargetFramework, List<(ZipArchiveEntry Entry, string RelativePath)> Entries)
        SelectBestPayloadEntries(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        var byTfm = new Dictionary<string, List<(ZipArchiveEntry Entry, string RelativePath)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            // 跳过目录项
            if (string.IsNullOrEmpty(entry.Name)) continue;

            var norm = entry.FullName.Replace('\\', '/');
            if (!norm.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
                continue;

            var rest = norm[4..];
            var slash = rest.IndexOf('/');
            string tfm;
            string relPath;
            if (slash < 0)
            {
                tfm = "any";
                relPath = rest;
            }
            else
            {
                tfm = rest[..slash];
                relPath = rest[(slash + 1)..];
            }

            if (string.IsNullOrWhiteSpace(relPath)) continue;

            if (!byTfm.TryGetValue(tfm, out var list))
                byTfm[tfm] = list = [];

            list.Add((entry, relPath));
        }

        var bestTfm = PickBestCompatibleTfm(byTfm.Keys);
        if (bestTfm is not null)
            return (bestTfm, byTfm[bestTfm]);

        return (string.Empty, []);
    }

    /// <summary>提取包内 <c>skills/</c>、<c>content/skills/</c> 或 <c>contentFiles/any/any/skills/</c> 技能资产。</summary>
    internal static List<(ZipArchiveEntry Entry, string RelativePath)> SelectSkillPayloadEntries(
        IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        var result = new List<(ZipArchiveEntry, string)>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            string? rel = null;
            if (norm.StartsWith("skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm;
            else if (norm.StartsWith("content/skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm["content/".Length..];
            else if (norm.StartsWith("contentFiles/any/any/skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm["contentFiles/any/any/".Length..];

            if (!string.IsNullOrWhiteSpace(rel))
                result.Add((entry, rel));
        }
        return result;
    }

    internal static string? PickBestCompatibleTfm(IEnumerable<string> availableTfms)
    {
        var currentOs = OperatingSystem.IsMacOS()
            ? "macos"
            : OperatingSystem.IsWindows()
                ? "windows"
                : OperatingSystem.IsLinux()
                    ? "linux"
                    : string.Empty;

        string? best = null;
        var bestScore = int.MaxValue;

        foreach (var tfm in availableTfms)
        {
            var score = ScoreTfm(tfm, currentOs);
            if (score < bestScore)
            {
                bestScore = score;
                best = tfm;
            }
        }

        return bestScore < int.MaxValue ? best : null;
    }

    private static int ScoreTfm(string tfm, string currentOs)
    {
        var lower = tfm.Trim().ToLowerInvariant();
        if (lower == "any") return 900;

        var dash = lower.IndexOf('-');
        var baseTfm = dash >= 0 ? lower[..dash] : lower;
        var osPart = dash >= 0 ? lower[(dash + 1)..] : string.Empty;

        var baseIdx = Array.IndexOf(PreferredBaseTfms, baseTfm);
        if (baseIdx < 0) return int.MaxValue;

        if (osPart.Length == 0)
            return baseIdx * 10 + 1;

        // 匹配当前平台的 OS-qualified TFM 略优于无 OS 限定
        if (currentOs.Length > 0 && osPart.StartsWith(currentOs, StringComparison.Ordinal))
            return baseIdx * 10;

        // 异平台（例如 iOS/Android/Windows-only 在 macOS 上）不可用
        return int.MaxValue;
    }

    private NuGetPackageInstallResult InstallFromLocalDirectoryFeed(
        string packageId,
        string? requestedVersion,
        string localDir,
        string installRoot,
        IPackageActivation? loader,
        bool includePrerelease)
    {
        var matches = new List<(string FilePath, NuGetNuspecMetadata Meta)>();
        foreach (var file in Directory.EnumerateFiles(localDir, "*.nupkg", SearchOption.TopDirectoryOnly))
        {
            var meta = ReadNuspecMetadataFromFile(file);
            if (meta is null) continue;
            if (!string.Equals(meta.Id, packageId, StringComparison.OrdinalIgnoreCase)) continue;
            matches.Add((file, meta));
        }

        if (matches.Count == 0)
            return Fail($"本地目录源「{localDir}」中找不到包 {packageId}。");

        string? targetFile;
        if (requestedVersion is not null)
        {
            targetFile = matches
                .FirstOrDefault(m => string.Equals(m.Meta.Version, requestedVersion, StringComparison.OrdinalIgnoreCase))
                .FilePath;
            if (string.IsNullOrWhiteSpace(targetFile))
                return Fail($"本地目录源中找不到包 {packageId} 的 {requestedVersion} 版本。");
        }
        else
        {
            var bestVer = SelectBestVersion(matches.Select(m => m.Meta.Version).ToArray(), includePrerelease);
            targetFile = matches
                .FirstOrDefault(m => string.Equals(m.Meta.Version, bestVer, StringComparison.OrdinalIgnoreCase))
                .FilePath;
        }

        return InstallFromNupkgFile(targetFile!, installRoot, sourceLabel: localDir, loader: loader,
            expectedPackageId: packageId, expectedVersion: requestedVersion ?? matches.First(m => m.FilePath == targetFile).Meta.Version);
    }

    private static bool IsManagedVersion(string directory) =>
        File.Exists(Path.Combine(directory, ManifestFileName));

    private static IPackageExtension[] LoadedUnder(IPackageActivation? loader, string[] directories) =>
        loader?.Loaded.Where(extension => extension.SourcePath is { } path &&
            directories.Any(directory => IsUnderDirectory(path, directory))).ToArray() ?? [];

    private static void ValidateArchiveEntryPath(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
            throw new InvalidOperationException("压缩包存在空路径条目。");

        var norm = entryName.Replace('\\', '/');
        if (norm.StartsWith('/') || norm.StartsWith("../", StringComparison.Ordinal)
            || norm.Contains("/../", StringComparison.Ordinal) || norm.EndsWith("/..", StringComparison.Ordinal)
            || norm == "..")
        {
            throw new InvalidOperationException($"检测到非法压缩包路径（Zip-Slip）：{entryName}");
        }

        // 拦截 Windows 盘符路径（例如 C:/foo）
        if (norm.Length >= 2 && char.IsLetter(norm[0]) && norm[1] == ':')
            throw new InvalidOperationException($"检测到非法压缩包绝对路径：{entryName}");
    }

    private static async Task CopyBoundedAsync(Stream input, Stream output, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;

            total += read;
            if (total > maxBytes)
                throw new InvalidOperationException($"下载体积超过安全上限（{maxBytes / (1024 * 1024)} MB）。");

            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
    }

    private static long CopyBounded(Stream input, Stream output, long remainingBudget)
    {
        var buffer = new byte[81920];
        long written = 0;
        while (true)
        {
            var read = input.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;

            written += read;
            if (written > remainingBudget)
                throw new InvalidOperationException($"解包体积超过安全上限（{MaxExtractedBytes / (1024 * 1024)} MB）。");

            output.Write(buffer, 0, read);
        }

        return written;
    }

    private static IReadOnlyList<string> SortVersionsDescending(IEnumerable<string> versions)
    {
        var distinct = versions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        distinct.Sort((a, b) =>
        {
            var aOk = NuGetVersionKey.TryParse(a, out var aKey);
            var bOk = NuGetVersionKey.TryParse(b, out var bKey);
            if (aOk && bOk) return bKey.CompareTo(aKey);
            return StringComparer.OrdinalIgnoreCase.Compare(b, a);
        });
        return distinct;
    }

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : url + "/";

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 已加载程序集在 GC 回收 ALC 前在部分平台上可能暂时占锁
        }
    }

    private static NuGetPackageInstallResult Fail(string error) =>
        new(false, null, [], error);

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
