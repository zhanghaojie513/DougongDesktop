using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>外部包管理器/Git 命令执行结果。</summary>
public sealed record DshCommandResult(int ExitCode, string Output, bool TimedOut = false, bool BinaryMissing = false);

/// <summary>
/// <c>pnpm</c>/<c>git</c>/<c>node</c> 进程执行抽象：生产走真实子进程，测试可注入假执行器做确定性事务与回滚验证。
/// </summary>
public interface IDshPackageRunner
{
    Task<DshCommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Action<string>? onOutputLine,
        TimeSpan timeout,
        CancellationToken ct);
}

/// <summary>真实子进程执行器（捕获 stdout/stderr、支持取消时杀死整棵进程树）。</summary>
public sealed class ProcessDshPackageRunner : IDshPackageRunner
{
    public static ProcessDshPackageRunner Instance { get; } = new();

    public async Task<DshCommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Action<string>? onOutputLine,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_ASKPASS"] = "";
        psi.Environment["CI"] = "true";
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        Process proc;
        try
        {
            proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {fileName}");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new DshCommandResult(-1, $"未找到可执行程序 '{fileName}'，请确认已安装并位于 PATH 中。", BinaryMissing: true);
        }

        using (proc)
        {
            var sb = new StringBuilder();
            var gate = new object();

            void Append(string? line)
            {
                if (line is null) return;
                lock (gate)
                {
                    if (sb.Length < 64 * 1024)
                    {
                        sb.AppendLine(line);
                    }
                }
                onOutputLine?.Invoke(line);
            }

            async Task PumpAsync(StreamReader reader, CancellationToken token)
            {
                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (line is null) break;
                    Append(line);
                }
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            var outTask = PumpAsync(proc.StandardOutput, timeoutCts.Token);
            var errTask = PumpAsync(proc.StandardError, timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
                lock (gate)
                    return new DshCommandResult(proc.ExitCode, sb.ToString().Trim());
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                var timedOut = !ct.IsCancellationRequested;
                lock (gate)
                {
                    if (timedOut)
                        return new DshCommandResult(1, sb.ToString().Trim() + $"\n[超时] 命令超过 {timeout.TotalSeconds:0}s 未结束。", TimedOut: true);
                    throw;
                }
            }
        }
    }
}

/// <summary>Sidecar 侧上报的单个 DSH Bundle 运行态覆盖信息（由 M3 DshSidecarBridge 注入）。</summary>
public sealed record DshBundleRuntimeOverlay(
    string Status,
    string? Error,
    int ToolCount,
    int SkillCount,
    int CommandCount,
    IReadOnlyList<DshBundleRowInfo> Rows,
    int ProjectionCount = 0,
    int RouteCount = 0,
    bool HasClientBundle = false);

/// <summary>
/// DSH Profile 与组合包（<c>dsh.bundle</c>）管理器（L1）：
/// 管理 <c>package.json</c>（<c>dependencies</c> + <c>dsh.profile.bundles</c>）、<c>compatibility.json</c>、
/// 安装前 <c>inspect</c>、事务性 <c>pnpm add</c> 与失败/取消自动回滚、启停与卸载。
/// 零 Dougong SDK 引用，架构守卫友好。
/// </summary>
public sealed class DshPluginManager
{
    public const string OfficialNpmRegistry = "https://registry.npmjs.org/";
    public const string NpmMirrorRegistry = "https://registry.npmmirror.com/";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly Regex PatchRowIdRegex = new(@"^\s*(?:-\s+)?id:\s*['""]?([^'""\r\n]+)['""]?", RegexOptions.Compiled);
    private static readonly Regex PatchRowNameRegex = new(@"^\s*(?:-\s+)?name:\s*['""]?([^'""\r\n]+)['""]?", RegexOptions.Compiled);

    private readonly string _profileDirectory;
    private readonly DshSemVer _runtimeVersion;
    private readonly IDshPackageRunner _runner;
    private readonly SemaphoreSlim _profileLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeInstalls = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DshBundleRuntimeOverlay> _runtimeOverlays = new(StringComparer.Ordinal);

    private string _sidecarState = "idle";
    private string? _sidecarError;
    private string? _clientHostUrl;

    public string ProfileDirectory => _profileDirectory;
    public DshSemVer RuntimeVersion => _runtimeVersion;

    public DshPluginManager(
        string? profileDirectory = null,
        string? runtimeCompatibilityVersion = null,
        IDshPackageRunner? runner = null)
    {
        _profileDirectory = DshMarketService.ResolveProfileDirectory(profileDirectory);
        _runtimeVersion = DshSemVer.TryParse(
            runtimeCompatibilityVersion ?? DshMarketService.DefaultRuntimeCompatibilityVersion, out var v)
            ? v
            : new DshSemVer(0, 2, 3, null, null, DshMarketService.DefaultRuntimeCompatibilityVersion);
        _runner = runner ?? ProcessDshPackageRunner.Instance;
    }

    public string PackageJsonPath => Path.Combine(_profileDirectory, "package.json");
    public string LockfilePath => Path.Combine(_profileDirectory, "pnpm-lock.yaml");
    public string CompatibilityPath => Path.Combine(_profileDirectory, "compatibility.json");
    public string NodeModulesPath => Path.Combine(_profileDirectory, "node_modules");

    /// <summary>供 M3 DshSidecarBridge 更新运行时状态与每个 Bundle 贡献的 Tool/Skill/Row 诊断。</summary>
    public void UpdateRuntimeState(
        string sidecarState,
        string? sidecarError,
        IReadOnlyDictionary<string, DshBundleRuntimeOverlay>? bundleOverlays = null,
        string? clientHostUrl = null)
    {
        _sidecarState = sidecarState;
        _sidecarError = sidecarError;
        if (sidecarState == "running" && !string.IsNullOrWhiteSpace(clientHostUrl))
            _clientHostUrl = clientHostUrl;
        else if (sidecarState is "idle" or "error")
            _clientHostUrl = null;
        if (bundleOverlays is not null)
        {
            _runtimeOverlays.Clear();
            foreach (var (k, v) in bundleOverlays)
                _runtimeOverlays[k] = v;
        }
    }

    public static string ResolveNodeCommand() =>
        Environment.GetEnvironmentVariable("DOUGONG_NODE_PATH") is { Length: > 0 } p ? p.Trim() : "node";

    public static string ResolvePnpmCommand() =>
        Environment.GetEnvironmentVariable("DOUGONG_PNPM_PATH") is { Length: > 0 } p ? p.Trim() : "pnpm";

    /// <summary>探测本机 node / pnpm / git 环境与当前 Sidecar 运行状态。</summary>
    public async Task<DshEnvironmentStatus> ProbeEnvironmentAsync(CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        var nodeTask = _runner.RunAsync(ResolveNodeCommand(), ["--version"], _profileDirectory, null, TimeSpan.FromSeconds(5), ct);
        var pnpmTask = _runner.RunAsync(ResolvePnpmCommand(), ["--version"], _profileDirectory, null, TimeSpan.FromSeconds(5), ct);
        var gitTask = _runner.RunAsync("git", ["--version"], _profileDirectory, null, TimeSpan.FromSeconds(5), ct);
        await Task.WhenAll(nodeTask, pnpmTask, gitTask).ConfigureAwait(false);

        var nodeRes = nodeTask.Result;
        var pnpmRes = pnpmTask.Result;
        var gitRes = gitTask.Result;

        return new DshEnvironmentStatus(
            NodeAvailable: !nodeRes.BinaryMissing && nodeRes.ExitCode == 0,
            NodeVersion: nodeRes.ExitCode == 0 ? FirstLine(nodeRes.Output) : null,
            PnpmAvailable: !pnpmRes.BinaryMissing && pnpmRes.ExitCode == 0,
            PnpmVersion: pnpmRes.ExitCode == 0 ? FirstLine(pnpmRes.Output) : null,
            GitAvailable: !gitRes.BinaryMissing && gitRes.ExitCode == 0,
            ProfileDirectory: _profileDirectory,
            SidecarState: _sidecarState,
            SidecarError: _sidecarError,
            ClientHostUrl: _clientHostUrl);
    }

    /// <summary>识别安装 spec 的形态：registry | path | git | tarball。</summary>
    public static string ClassifySpec(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return "invalid";
        var s = spec.Trim();
        if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("link:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("./", StringComparison.Ordinal)
            || s.StartsWith("../", StringComparison.Ordinal)
            || s.StartsWith("/", StringComparison.Ordinal)
            || (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')))
            return "path";

        if (s.StartsWith("git+", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("github:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("gitlab:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)
            || s.Contains(".git#", StringComparison.OrdinalIgnoreCase)
            || s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            return "git";

        if (s.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
            || s.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            return "tarball";

        return "registry";
    }

    /// <summary>列出当前 Profile 中所有已安装/已选中的 DSH Bundle 及其元信息与运行状态。</summary>
    public IReadOnlyList<DshBundleInfo> ListBundles(string language = "zh")
    {
        EnsureProfileInitialized();
        var (deps, selected) = ReadProfileManifest();
        var orderedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in selected)
        {
            if (seen.Add(n)) orderedNames.Add(n);
        }
        foreach (var n in deps.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (seen.Add(n)) orderedNames.Add(n);
        }

        var selectedSet = new HashSet<string>(selected, StringComparer.Ordinal);
        var results = new List<DshBundleInfo>(orderedNames.Count);

        foreach (var pkgName in orderedNames)
        {
            deps.TryGetValue(pkgName, out var depSpec);
            var enabled = selectedSet.Contains(pkgName);
            var installed = depSpec is not null;
            var pkgDir = ResolveInstalledPackageDir(pkgName, depSpec);
            var manifest = pkgDir is not null ? TryReadPackageManifest(pkgDir) : null;

            var title = manifest is not null
                ? ReadLocalizedMetaField(pkgDir!, language, "title") ?? manifest.Name ?? pkgName
                : pkgName;
            var desc = manifest is not null
                ? ReadLocalizedMetaField(pkgDir!, language, "description") ?? manifest.Description
                : null;
            var icon = manifest is not null ? TryReadIconDataUrl(pkgDir!, manifest.Icon) : null;
            var readme = pkgDir is not null ? TryReadLocalizedReadme(pkgDir, language) : null;
            var (hasBundleConfig, clientSlots) = pkgDir is not null
                ? DetectClientSlots(pkgDir, language)
                : (false, (IReadOnlyList<DshClientSlotInfo>)[]);

            IReadOnlyList<DshBundleRowInfo> rows = manifest?.BundlePatch is { Length: > 0 } patchRel && pkgDir is not null
                ? ParsePatchRows(Path.Combine(pkgDir, patchRel.TrimStart('.', '/')))
                : [];

            var status = !installed
                ? "missing"
                : manifest is null
                    ? "missing"
                    : !manifest.IsBundle
                        ? "not-bundle"
                        : !enabled
                            ? "disabled"
                            : "installed";
            string? error = manifest is null
                ? "包目录不可读，请重新安装。"
                : !manifest.IsBundle
                    ? "该包未声明 dsh.bundle。"
                    : null;
            var toolCount = 0;
            var skillCount = 0;
            var commandCount = 0;
            var projectionCount = 0;
            var routeCount = 0;
            var hasClientBundle = false;

            if (enabled && _runtimeOverlays.TryGetValue(pkgName, out var overlay))
            {
                status = overlay.Status;
                error = overlay.Error ?? error;
                toolCount = overlay.ToolCount;
                skillCount = overlay.SkillCount;
                commandCount = overlay.CommandCount;
                projectionCount = overlay.ProjectionCount;
                routeCount = overlay.RouteCount;
                hasClientBundle = overlay.HasClientBundle;
                if (overlay.Rows.Count > 0) rows = overlay.Rows;
            }

            rows = EnrichRowMetadata(rows, pkgName, pkgDir, title, desc, icon, language);

            results.Add(new DshBundleInfo(
                Name: pkgName,
                Version: manifest?.Version,
                Title: title,
                Description: desc,
                Icon: icon,
                Source: depSpec,
                Enabled: enabled,
                Installed: installed,
                Status: status,
                Error: error,
                ToolCount: toolCount,
                SkillCount: skillCount,
                CommandCount: commandCount,
                Rows: rows,
                ProjectionCount: projectionCount,
                RouteCount: routeCount,
                HasClientBundle: hasClientBundle,
                ReadmeMarkdown: readme,
                PackageDir: pkgDir,
                HasBundleConfig: hasBundleConfig,
                ClientSlots: clientSlots.Count > 0 ? clientSlots : null));
        }

        return results;
    }

    private IReadOnlyList<DshBundleRowInfo> EnrichRowMetadata(
        IReadOnlyList<DshBundleRowInfo> rows,
        string bundleName,
        string? bundleDir,
        string? bundleTitle,
        string? bundleDesc,
        string? bundleIcon,
        string language)
    {
        if (rows.Count == 0) return rows;
        var enriched = new List<DshBundleRowInfo>(rows.Count);
        foreach (var r in rows)
        {
            if (string.Equals(r.ModuleName, bundleName, StringComparison.Ordinal))
            {
                enriched.Add(r with
                {
                    Title = !string.IsNullOrWhiteSpace(r.Title) ? r.Title : bundleTitle,
                    Description = !string.IsNullOrWhiteSpace(r.Description) ? r.Description : bundleDesc,
                    Icon = !string.IsNullOrWhiteSpace(r.Icon) ? r.Icon : bundleIcon,
                });
                continue;
            }

            string? modDir = null;
            if (!string.IsNullOrWhiteSpace(bundleDir))
            {
                var nested = Path.Combine(bundleDir, "node_modules", r.ModuleName.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(nested)) modDir = nested;
            }
            modDir ??= ResolveInstalledPackageDir(r.ModuleName, null);

            if (modDir is not null)
            {
                var modManifest = TryReadPackageManifest(modDir);
                var modTitle = ReadLocalizedMetaField(modDir, language, "title") ?? modManifest?.Name;
                var modDesc = ReadLocalizedMetaField(modDir, language, "description") ?? modManifest?.Description;
                var modIcon = modManifest is not null ? TryReadIconDataUrl(modDir, modManifest.Icon) : null;
                enriched.Add(r with
                {
                    Title = !string.IsNullOrWhiteSpace(r.Title) ? r.Title : modTitle,
                    Description = !string.IsNullOrWhiteSpace(r.Description) ? r.Description : modDesc,
                    Icon = !string.IsNullOrWhiteSpace(r.Icon) ? r.Icon : modIcon,
                });
            }
            else
            {
                enriched.Add(r);
            }
        }
        return enriched;
    }

    private static (bool HasBundleConfig, IReadOnlyList<DshClientSlotInfo> Slots) DetectClientSlots(
        string packageDir,
        string language)
    {
        const long maxClientScriptBytes = 32 * 1024 * 1024;
        var hasBundleConfig = false;
        var slots = new List<DshClientSlotInfo>();
        var isEn = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        try
        {
            foreach (var rel in new[] { "lib/client.js", "dist/client.js", "client.js" })
            {
                var p = Path.Combine(packageDir, rel);
                if (!File.Exists(p)) continue;
                var info = new FileInfo(p);
                if (info.Length == 0 || info.Length > maxClientScriptBytes) continue;

                var content = File.ReadAllText(p);
                if (content.Contains("plugins.bundle.config", StringComparison.Ordinal)
                    || content.Contains("settings.plugin.item", StringComparison.Ordinal))
                {
                    hasBundleConfig = true;
                }

                ExtractSlotDeclarations(content, "conversation.view", isEn, slots);
                ExtractSlotDeclarations(content, "sidebar.panellist", isEn, slots);
                ExtractSlotDeclarations(content, "sidebar.right.pane.tab", isEn, slots);
                break;
            }
        }
        catch { }

        return (hasBundleConfig, slots);
    }

    private static void ExtractSlotDeclarations(
        string jsContent,
        string slotName,
        bool isEn,
        List<DshClientSlotInfo> target)
    {
        // 匹配 register({ name: "<slotName>", ... }) 的元数据块（支持双引号、单引号与反引号模板字符串）
        var nameRegex = new Regex(
            $@"name\s*:\s*[""'`]{Regex.Escape(slotName)}[""'`]",
            RegexOptions.CultureInvariant);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in nameRegex.Matches(jsContent))
        {
            var idx = match.Index;
            var windowLen = Math.Min(640, jsContent.Length - idx);
            var snippet = jsContent.Substring(idx, windowLen);

            string id;
            var idLiteralMatch = Regex.Match(snippet, @"\b(?:id|key)\s*:\s*[""'`]([^""'`]+)[""'`]");
            if (idLiteralMatch.Success)
            {
                id = idLiteralMatch.Groups[1].Value;
            }
            else
            {
                var idIdentMatch = Regex.Match(snippet, @"\b(?:id|key)\s*:\s*([A-Za-z_$][A-Za-z0-9_$]*)");
                var resolved = idIdentMatch.Success ? ResolveJsStringConstant(jsContent, idIdentMatch.Groups[1].Value) : null;
                id = !string.IsNullOrWhiteSpace(resolved) ? resolved! : slotName;
            }
            if (!seen.Add(id)) continue;

            // sidebar.right.pane.tab 的 guide.order 与 title 通常定义在紧邻其前的 sidebarTabs.register({ ... }) 中
            var backWindow = ExtractPrecedingRegisterBlock(jsContent, idx);

            var order = 100;
            var orderMatch = Regex.Match(snippet, @"\border\s*:\s*(-?\d+)");
            if (!orderMatch.Success && !string.IsNullOrEmpty(backWindow))
                orderMatch = Regex.Match(backWindow, @"\border\s*:\s*(-?\d+)");
            if (orderMatch.Success && int.TryParse(orderMatch.Groups[1].Value, out var parsedOrder))
                order = parsedOrder;

            var label = TryResolveSlotLabel(jsContent, snippet, isEn)
                ?? (!string.IsNullOrEmpty(backWindow) ? TryResolveSlotLabel(jsContent, backWindow, isEn) : null);

            target.Add(new DshClientSlotInfo(slotName, id, label, order));
        }
    }

    private static string ExtractPrecedingRegisterBlock(string jsContent, int slotNameIndex)
    {
        var lookbackStart = Math.Max(0, slotNameIndex - 700);
        var segment = jsContent.Substring(lookbackStart, slotNameIndex - lookbackStart);
        var regIdx = segment.LastIndexOf(".register({", StringComparison.Ordinal);
        return regIdx >= 0 ? segment[regIdx..] : string.Empty;
    }

    private static string? ResolveJsStringConstant(string jsContent, string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return null;
        var m = Regex.Match(
            jsContent,
            $@"\b(?:const|let|var)\s+{Regex.Escape(identifier)}\s*=\s*[""'`]([^""'`]+)[""'`]");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? TryResolveSlotLabel(string jsContent, string region, bool isEn)
    {
        // 1) 三元本地化表达式：() => { return (locale?.getSnapshot?.()?.active)?.startsWith("en") ? "Gallery" : "画廊"; }
        var ternaryMatch = Regex.Match(
            region,
            @"\b(?:label|title)\s*:\s*[^}]*?\?\s*[""'`]([^""'`]+)[""'`]\s*:\s*[""'`]([^""'`]+)[""'`]",
            RegexOptions.Singleline);
        if (ternaryMatch.Success)
            return isEn ? ternaryMatch.Groups[1].Value : ternaryMatch.Groups[2].Value;

        // 2) 引用辅助函数：title: () => sidebarTitle()
        var fnCallMatch = Regex.Match(region, @"\b(?:label|title)\s*:\s*\(\)\s*=>\s*([A-Za-z_$][A-Za-z0-9_$]*)\s*\(\s*\)");
        if (fnCallMatch.Success)
        {
            var fnName = fnCallMatch.Groups[1].Value;
            var fnBodyMatch = Regex.Match(
                jsContent,
                $@"\b(?:const|let|var)\s+{Regex.Escape(fnName)}\s*=\s*\([^)]*\)\s*=>\s*\{{?([^}}]+)\}}?",
                RegexOptions.Singleline);
            if (fnBodyMatch.Success)
            {
                var bodyTernary = Regex.Match(
                    fnBodyMatch.Groups[1].Value,
                    @"\?\s*[""'`]([^""'`]+)[""'`]\s*:\s*[""'`]([^""'`]+)[""'`]",
                    RegexOptions.Singleline);
                if (bodyTernary.Success)
                    return isEn ? bodyTernary.Groups[1].Value : bodyTernary.Groups[2].Value;
            }
        }

        // 3) 本地化翻译键：title: () => n(`tab.context`)
        var localeKeyMatch = Regex.Match(region, @"\b(?:label|title)\s*:\s*\(\)\s*=>\s*[A-Za-z_$][A-Za-z0-9_$]*\(\s*[""'`]([^""'`]+)[""'`]\s*\)");
        if (localeKeyMatch.Success)
        {
            var key = localeKeyMatch.Groups[1].Value;
            if (string.Equals(key, "tab.context", StringComparison.Ordinal))
                return isEn ? "Context" : "上下文";
        }

        // 4) 字面量标题
        var literalMatch = Regex.Match(region, @"\b(?:label|title)\s*:\s*[""'`]([^""'`]+)[""'`]");
        return literalMatch.Success ? literalMatch.Groups[1].Value : null;
    }

    private static string? TryReadLocalizedReadme(string packageDir, string language)
    {
        try
        {
            var candidates = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? new[] { "README.zh.md", "README.zh-CN.md", "readme.zh.md", "README.md", "readme.md" }
                : new[] { "README.md", "readme.md", "README.en.md", "README.zh.md" };

            foreach (var name in candidates)
            {
                var path = Path.Combine(packageDir, name);
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                if (info.Length == 0 || info.Length > 256 * 1024) continue;
                var text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) continue;
                text = NormalizeReadmeMarkdown(text);
                if (string.IsNullOrWhiteSpace(text)) continue;
                return text.Length > 48_000 ? text[..48_000] + "\n\n…（文档已截断）" : text;
            }
        }
        catch
        {
            // 文档读取失败时忽略，不影响插件列表展示
        }
        return null;
    }

    private static readonly Regex HtmlBlockType6StartRegex = new(
        @"^\s*</?(?:div|p|table|thead|tbody|tfoot|tr|td|th|colgroup|col|caption|picture|source|figure|figcaption|details|summary|center|section|article|header|footer|nav|aside|main|h[1-6]|ul|ol|li|dl|dt|dd|blockquote|pre|hr|script|style|iframe|video|audio|svg|form|fieldset)(?:\s|>|/|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HtmlBlockType7OnlyRegex = new(
        @"^\s*(?:<!--[\s\S]*?-->\s*|</?[a-zA-Z][a-zA-Z0-9-]*(?:\s+[^<>]*)?/?>\s*)+$",
        RegexOptions.Compiled);

    private static readonly Regex BacktickSpanSplitRegex = new(
        @"(`+[^`]*?`+)",
        RegexOptions.Compiled);

    private static readonly Regex InlineHtmlTagRegex = new(
        @"</?[a-zA-Z][a-zA-Z0-9-]*(?:\s+[^<>]*)?/?>",
        RegexOptions.Compiled);

    /// <summary>
    /// 按 DSH <c>DetailDocument</c>（纯 CommonMark/GFM，未启用 raw HTML）口径规范化插件 README：
    /// 保留 fenced 代码块、标准 Markdown 标题/正文/引用/列表/表格/图片（过滤外部徽章）及行内代码里的尖括号；
    /// 忽略原始 HTML 块（如 <c>&lt;div&gt;</c>、<c>&lt;p&gt;</c>、<c>&lt;table&gt;</c>、<c>&lt;picture&gt;</c>、<c>&lt;img&gt;</c>、<c>&lt;details&gt;</c>）
    /// 并剔除普通 Markdown 行里的内联 HTML 标签（避免 <c># &lt;img ... /&gt; title</c> 被折行截断成孤立 <c>#</c>）。
    /// </summary>
    public static string NormalizeReadmeMarkdown(string raw)
    {
        var normalized = raw.Replace("\r\n", "\n");
        var lines = normalized.Split('\n');
        var outLines = new List<string>(lines.Length);
        var inFence = false;
        var fenceMarker = string.Empty;
        var inHtmlBlock = false;
        var inHtmlComment = false;

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (inFence)
            {
                outLines.Add(line);
                if (trimmed.StartsWith(fenceMarker, StringComparison.Ordinal))
                    inFence = false;
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inHtmlBlock = false;
                inFence = true;
                fenceMarker = trimmed[..3];
                outLines.Add(line);
                continue;
            }

            if (inHtmlComment)
            {
                if (line.Contains("-->", StringComparison.Ordinal))
                    inHtmlComment = false;
                continue;
            }

            if (inHtmlBlock)
            {
                if (trimmed.Length == 0)
                {
                    inHtmlBlock = false;
                    outLines.Add(string.Empty);
                }
                continue;
            }

            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                if (!trimmed.Contains("-->", StringComparison.Ordinal))
                    inHtmlComment = true;
                continue;
            }

            if (trimmed.StartsWith('|'))
            {
                outLines.Add(CleanTableRowHtml(line));
                continue;
            }

            if (HtmlBlockType6StartRegex.IsMatch(line))
            {
                inHtmlBlock = true;
                continue;
            }

            if (trimmed.Length > 0 && HtmlBlockType7OnlyRegex.IsMatch(line))
                continue;

            var cleaned = StripInlineHtmlOutsideCode(line);
            cleaned = Regex.Replace(cleaned, @"\[!\[([^\]]*)\]\(([^)]+)\)\]\(([^)]+)\)", m =>
            {
                var imgUrl = m.Groups[2].Value.Trim();
                return IsBadgeImageUrl(imgUrl) ? string.Empty : m.Value;
            });
            cleaned = Regex.Replace(cleaned, @"!\[([^\]]*)\]\(([^)]+)\)", m =>
            {
                var imgUrl = m.Groups[2].Value.Trim();
                return IsBadgeImageUrl(imgUrl) ? string.Empty : m.Value;
            });

            if (Regex.IsMatch(cleaned, @"^\s*#{1,6}\s*$"))
                continue;

            cleaned = Regex.Replace(cleaned, @"^(\s*#{1,6})\s+", "$1 ");
            outLines.Add(cleaned.TrimEnd());
        }

        return Regex.Replace(string.Join('\n', outLines), @"\n{3,}", "\n\n").Trim();
    }

    private static string StripInlineHtmlOutsideCode(string line)
    {
        if (!line.Contains('<'))
            return line;

        var parts = BacktickSpanSplitRegex.Split(line);
        var sb = new System.Text.StringBuilder(line.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0) continue;
            if ((i & 1) == 1)
            {
                sb.Append(part);
            }
            else
            {
                var stripped = Regex.Replace(part, @"<!--[\s\S]*?-->", string.Empty);
                stripped = InlineHtmlTagRegex.Replace(stripped, string.Empty);
                sb.Append(stripped);
            }
        }
        return sb.ToString();
    }

    private static string CleanTableRowHtml(string line)
    {
        // Markdown 表格行绝对不能插入换行符，否则会打断表格结构！
        // 将单元格内的 <img ...> 转为行内 ![alt](src)，保留 <br> 交由原生表格渲染器折行，并保留链接。
        var s = Regex.Replace(line, @"<!--[\s\S]*?-->", string.Empty);
        s = Regex.Replace(s, @"<img\b[^>]*>", m => ConvertImgTagToMarkdown(m.Value, inline: true), RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<a\b[^>]*href=[""']([^""']+)[""'][^>]*>([\s\S]*?)</a>", m =>
        {
            var rawInner = m.Groups[2].Value.Trim();
            if (rawInner.StartsWith("![", StringComparison.Ordinal))
                return $"[{rawInner}]({m.Groups[1].Value})";
            var inner = StripHtmlTags(rawInner).Trim();
            return string.IsNullOrEmpty(inner) ? string.Empty : $"[{inner}]({m.Groups[1].Value})";
        }, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<(?:strong|b)\b[^>]*>([\s\S]*?)</(?:strong|b)>", m => $"**{m.Groups[1].Value.Trim()}**", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<(?:em|i)\b[^>]*>([\s\S]*?)</(?:em|i)>", m => $"*{m.Groups[1].Value.Trim()}*", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</?(?:p|div|span|center|sub|sup|details|summary)\b[^>]*>", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<br\s*/?>", "<br>", RegexOptions.IgnoreCase);
        return s;
    }

    private static bool IsBadgeImageUrl(string url) =>
        url.Contains("img.shields.io", StringComparison.OrdinalIgnoreCase)
        || url.Contains("dshfind.com/api/badge", StringComparison.OrdinalIgnoreCase)
        || url.Contains("badgen.net", StringComparison.OrdinalIgnoreCase)
        || url.Contains("badge.fury.io", StringComparison.OrdinalIgnoreCase);

    private static string ConvertImgTagToMarkdown(string imgTag, bool inline)
    {
        var srcM = Regex.Match(imgTag, @"\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
        if (!srcM.Success) return string.Empty;
        var src = srcM.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(src) || IsBadgeImageUrl(src)) return string.Empty;
        var altM = Regex.Match(imgTag, @"\balt\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
        var alt = altM.Success ? altM.Groups[1].Value.Trim() : string.Empty;
        return inline ? $"![{alt}]({src})" : $"\n![{alt}]({src})\n";
    }

    private static string StripHtmlTags(string text) =>
        Regex.Replace(text, @"<[^>]+>", string.Empty);

    /// <summary>
    /// 查询指定已安装 npm 组合包的可用新版本（对齐 DSH <c>VersionSection</c>：优先中国大陆镜像源，失败自动回退 npm 官方源）。
    /// </summary>
    public async Task<DshBundleVersionsEvent> CheckBundleVersionsAsync(
        string packageName,
        long sequence,
        string? requestId,
        CancellationToken ct = default)
    {
        var (installedVersion, _) = LookupInstalled(packageName);
        var checkedAt = DateTimeOffset.Now;
        var registries = new[] { NpmMirrorRegistry, OfficialNpmRegistry };
        string? lastError = null;

        foreach (var reg in registries)
        {
            try
            {
                var url = $"{reg.TrimEnd('/')}/{Uri.EscapeDataString(packageName)}";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var res = await SharedHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)res.StatusCode}";
                    continue;
                }
                using var stream = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
                var root = doc.RootElement;

                var tagsByVersion = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                if (root.TryGetProperty("dist-tags", out var dtEl) && dtEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in dtEl.EnumerateObject())
                    {
                        var v = p.Value.GetString();
                        if (string.IsNullOrWhiteSpace(v)) continue;
                        if (!tagsByVersion.TryGetValue(v, out var list))
                            tagsByVersion[v] = list = [];
                        list.Add(p.Name);
                    }
                }

                var times = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
                if (root.TryGetProperty("time", out var timeEl) && timeEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in timeEl.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String
                            && DateTimeOffset.TryParse(p.Value.GetString(), out var parsed))
                            times[p.Name] = parsed;
                    }
                }

                var newer = new List<DshBundleVersionEntry>();
                if (root.TryGetProperty("versions", out var versEl) && versEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in versEl.EnumerateObject())
                    {
                        var ver = prop.Name;
                        if (!string.IsNullOrWhiteSpace(installedVersion)
                            && CompareSemver(ver, installedVersion!) <= 0)
                            continue;

                        var vObj = prop.Value;
                        var hasBundle = vObj.TryGetProperty("dsh", out var dshEl)
                            && dshEl.ValueKind == JsonValueKind.Object
                            && dshEl.TryGetProperty("bundle", out var bEl)
                            && bEl.ValueKind != JsonValueKind.Null
                            && bEl.ValueKind != JsonValueKind.False;
                        string? deprecated = vObj.TryGetProperty("deprecated", out var depEl) && depEl.ValueKind == JsonValueKind.String
                            ? depEl.GetString()
                            : null;
                        var prerelease = ver.Contains('-', StringComparison.Ordinal);
                        times.TryGetValue(ver, out var pubAt);
                        tagsByVersion.TryGetValue(ver, out var tags);

                        newer.Add(new DshBundleVersionEntry(
                            Version: ver,
                            PublishedAt: times.ContainsKey(ver) ? pubAt : null,
                            Prerelease: prerelease,
                            Deprecated: deprecated,
                            HasBundle: hasBundle,
                            Tags: tags is not null ? [.. tags] : []));
                    }
                }

                newer.Sort((a, b) => CompareSemver(b.Version, a.Version));
                if (newer.Count > 20)
                    newer = newer.Take(20).ToList();

                return new DshBundleVersionsEvent
                {
                    Sequence = sequence,
                    RequestId = requestId,
                    PackageName = packageName,
                    InstalledVersion = installedVersion,
                    Registry = reg,
                    CheckedAt = checkedAt,
                    NewerVersions = newer,
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        return new DshBundleVersionsEvent
        {
            Sequence = sequence,
            RequestId = requestId,
            PackageName = packageName,
            InstalledVersion = installedVersion,
            CheckedAt = checkedAt,
            NewerVersions = [],
            Error = lastError ?? "无法连接安装源",
        };
    }

    private static int CompareSemver(string a, string b)
    {
        static (int Major, int Minor, int Patch, string Pre) Parse(string s)
        {
            var dash = s.IndexOf('-');
            var core = dash >= 0 ? s[..dash] : s;
            var pre = dash >= 0 ? s[(dash + 1)..] : string.Empty;
            var parts = core.TrimStart('v', 'V').Split('.');
            int.TryParse(parts.Length > 0 ? parts[0] : "0", out var maj);
            int.TryParse(parts.Length > 1 ? parts[1] : "0", out var min);
            int.TryParse(parts.Length > 2 ? parts[2] : "0", out var pat);
            return (maj, min, pat, pre);
        }

        var pa = Parse(a);
        var pb = Parse(b);
        var c = pa.Major.CompareTo(pb.Major);
        if (c != 0) return c;
        c = pa.Minor.CompareTo(pb.Minor);
        if (c != 0) return c;
        c = pa.Patch.CompareTo(pb.Patch);
        if (c != 0) return c;
        if (string.IsNullOrEmpty(pa.Pre) && !string.IsNullOrEmpty(pb.Pre)) return 1;
        if (!string.IsNullOrEmpty(pa.Pre) && string.IsNullOrEmpty(pb.Pre)) return -1;
        return string.Compare(pa.Pre, pb.Pre, StringComparison.Ordinal);
    }

    /// <summary>供 <see cref="DshMarketService.SearchAsync"/> 实时查询已安装版本。</summary>
    public (string? InstalledVersion, bool Provided) LookupInstalled(string packageName)
    {
        EnsureProfileInitialized();
        var (deps, _) = ReadProfileManifest();
        if (!deps.TryGetValue(packageName, out var depSpec))
            return (null, false);
        var dir = ResolveInstalledPackageDir(packageName, depSpec);
        var manifest = dir is not null ? TryReadPackageManifest(dir) : null;
        return (manifest?.Version, false);
    }

    public bool IsVersionExempt(string packageName, string packageVersion)
    {
        var map = LoadExemptions();
        var key = $"{packageName}@{packageVersion}";
        return map.TryGetValue(key, out var versions)
               && versions.Contains(_runtimeVersion.Raw, StringComparer.Ordinal);
    }

    /// <summary>安装前检查目标 spec（不改动磁盘），供确认对话框展示来源、包名与兼容性。</summary>
    public async Task<DshBundleInspection> InspectAsync(
        string spec,
        string? preferredRegistry = null,
        CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        var trimmed = spec?.Trim() ?? string.Empty;
        var kind = ClassifySpec(trimmed);
        if (kind == "invalid")
        {
            return new DshBundleInspection(trimmed, "invalid", null, null, null, false, null, false, null, "invalid-spec", "安装地址不能为空。");
        }

        var (deps, _) = ReadProfileManifest();

        if (kind == "path")
        {
            var localDir = ResolveLocalPathSpec(trimmed);
            if (!Directory.Exists(localDir))
                return new DshBundleInspection(trimmed, kind, null, null, null, false, null, false, null, "not-found", $"本地目录不存在：{localDir}");

            var m = TryReadPackageManifest(localDir);
            if (m is null || string.IsNullOrWhiteSpace(m.Name))
                return new DshBundleInspection(trimmed, kind, null, null, null, false, null, false, null, "not-a-package", "目录内缺少有效的 package.json。");

            var compat = CheckCompatibility(m.Name, m.Version, m.EnginesDsh);
            string? problem = !m.IsBundle
                ? "not-a-bundle"
                : deps.ContainsKey(m.Name)
                    ? "already-installed"
                    : !compat.Compatible
                        ? "incompatible-version"
                        : null;

            return new DshBundleInspection(
                trimmed, kind, m.Name, m.Version, m.Description, m.IsBundle, null, compat.Compatible, m.EnginesDsh, problem, compat.Reason);
        }

        if (kind is "git" or "tarball")
        {
            // 对齐 DSH：Git 与压缩包需先抓取才能读 package.json，inspect 只回报形式并留给安装阶段校验与回滚
            return new DshBundleInspection(
                trimmed, kind, Name: null, Version: null, Description: null,
                IsBundle: true, Registry: null, Compatible: true, EnginesDsh: null, Problem: null,
                Diagnostic: kind == "git" ? "Git 仓库将在确认安装后由 pnpm 拉取并校验 dsh.bundle 与版本兼容性。" : "压缩包将在确认安装后解包校验。");
        }

        // registry spec：按回退计划依次 pnpm view <spec> --json
        var registries = BuildRegistryPlan(preferredRegistry);
        var checkedRegistries = new List<string>();
        string? lastError = null;

        foreach (var reg in registries)
        {
            checkedRegistries.Add(reg);
            var res = await _runner.RunAsync(
                ResolvePnpmCommand(),
                ["view", trimmed, "--json", "--registry", reg],
                _profileDirectory,
                null,
                TimeSpan.FromSeconds(20),
                ct).ConfigureAwait(false);

            if (res.BinaryMissing)
            {
                return new DshBundleInspection(
                    trimmed, kind, null, null, null, false, reg, false, null,
                    "pnpm-missing", "未检测到 pnpm，请先安装 pnpm（如 npm i -g pnpm）或设置 DOUGONG_PNPM_PATH。", checkedRegistries);
            }

            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Output))
            {
                var parsed = TryParsePnpmViewJson(res.Output);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.Name))
                {
                    var compat = CheckCompatibility(parsed.Name, parsed.Version, parsed.EnginesDsh);
                    string? problem = !parsed.IsBundle
                        ? "not-a-bundle"
                        : deps.ContainsKey(parsed.Name)
                            ? "already-installed"
                            : !compat.Compatible
                                ? "incompatible-version"
                                : null;

                    return new DshBundleInspection(
                        trimmed, kind, parsed.Name, parsed.Version, parsed.Description,
                        parsed.IsBundle, reg, compat.Compatible, parsed.EnginesDsh, problem, compat.Reason, checkedRegistries);
                }
            }

            lastError = string.IsNullOrWhiteSpace(res.Output) ? $"exit {res.ExitCode}" : FirstLine(res.Output);
        }

        var isNotFound = lastError?.Contains("E404", StringComparison.OrdinalIgnoreCase) == true
                         || lastError?.Contains("404", StringComparison.OrdinalIgnoreCase) == true;
        return new DshBundleInspection(
            trimmed, kind, null, null, null, false, null, false, null,
            isNotFound ? "not-found" : "network", lastError, checkedRegistries);
    }

    /// <summary>
    /// 事务性安装 DSH Bundle：支持注册表回退、流式日志、取消中断、以及失败/非 Bundle/不兼容/非预期包时的清单与锁文件自动回滚。
    /// </summary>
    public async Task<DshBundleChangedEvent> InstallAsync(
        InstallDshBundleCommand cmd,
        Action<DshInstallProgressEvent>? onProgress,
        Func<long> nextSeq,
        CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        var spec = cmd.Spec?.Trim() ?? string.Empty;
        var stageName = cmd.IsUpdate ? "update" : "install";
        var kind = ClassifySpec(spec);
        if (kind == "invalid")
        {
            return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "invalid-spec", "安装地址不能为空。");
        }

        using var installCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeInstalls[cmd.RequestId] = installCts;
        var token = installCts.Token;

        await _profileLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var pkgSnapshot = File.Exists(PackageJsonPath) ? await File.ReadAllTextAsync(PackageJsonPath, token).ConfigureAwait(false) : null;
            var lockSnapshot = File.Exists(LockfilePath) ? await File.ReadAllTextAsync(LockfilePath, token).ConfigureAwait(false) : null;
            var (depsBefore, _) = ReadProfileManifest();

            async Task RestoreAsync(bool emitRestoring = false)
            {
                if (emitRestoring && cmd.IsUpdate)
                    EmitProgress("restoring", "正在恢复更新前的版本…");
                if (pkgSnapshot is not null)
                    await File.WriteAllTextAsync(PackageJsonPath, pkgSnapshot, Utf8NoBom, CancellationToken.None).ConfigureAwait(false);
                if (lockSnapshot is not null)
                    await File.WriteAllTextAsync(LockfilePath, lockSnapshot, Utf8NoBom, CancellationToken.None).ConfigureAwait(false);
                else if (File.Exists(LockfilePath))
                    File.Delete(LockfilePath);
                if (emitRestoring && cmd.IsUpdate && lockSnapshot is not null)
                {
                    await _runner.RunAsync(
                        ResolvePnpmCommand(),
                        ["install", "--frozen-lockfile"],
                        _profileDirectory,
                        null,
                        TimeSpan.FromMinutes(2),
                        CancellationToken.None).ConfigureAwait(false);
                }
            }

            void EmitProgress(string stage, string? chunk = null, string? reg = null)
            {
                onProgress?.Invoke(new DshInstallProgressEvent
                {
                    Sequence = nextSeq(),
                    RequestId = null,
                    TargetRequestId = cmd.RequestId,
                    Stage = stage,
                    LogChunk = chunk,
                    Registry = reg,
                });
            }

            try
            {
                EmitProgress("checking", $"正在检查目标：{spec}");
                if (cmd.IsUpdate)
                    EmitProgress("removing", $"正在准备替换旧版本：{cmd.ExpectedName ?? spec}");

                var registries = kind == "registry" ? BuildRegistryPlan(cmd.Registry) : [string.Empty];
                DshCommandResult? lastResult = null;
                var succeeded = false;

                foreach (var reg in registries)
                {
                    token.ThrowIfCancellationRequested();
                    EmitProgress("installing", string.IsNullOrEmpty(reg) ? $"执行 pnpm add {spec}" : $"从 {reg} 安装 {spec}", string.IsNullOrEmpty(reg) ? null : reg);

                    var args = new List<string> { "add", "--save-exact" };
                    if (!string.IsNullOrEmpty(reg))
                    {
                        args.Add("--registry");
                        args.Add(reg);
                    }
                    args.Add(spec);

                    lastResult = await _runner.RunAsync(
                        ResolvePnpmCommand(),
                        args,
                        _profileDirectory,
                        line => EmitProgress("installing", line, string.IsNullOrEmpty(reg) ? null : reg),
                        TimeSpan.FromMinutes(5),
                        token).ConfigureAwait(false);

                    if (lastResult.BinaryMissing)
                    {
                        await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                        return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "pnpm-missing",
                            "未检测到 pnpm，请先安装 pnpm 或设置 DOUGONG_PNPM_PATH。", lastResult.Output);
                    }

                    if (lastResult.ExitCode == 0)
                    {
                        succeeded = true;
                        break;
                    }

                    await RestoreAsync().ConfigureAwait(false);
                    if (lastResult.TimedOut || kind != "registry") break;
                }

                if (!succeeded || lastResult is null)
                {
                    await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                    var failCode = ClassifyInstallFailure(lastResult);
                    return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, failCode,
                        $"pnpm 安装失败（{failCode}）。", lastResult?.Output);
                }

                EmitProgress("applying", "正在校验组合包清单与版本兼容性…");

                var (depsAfter, _) = ReadProfileManifest();
                var addedOrChanged = depsAfter
                    .Where(kv => !depsBefore.TryGetValue(kv.Key, out var oldVal) || !string.Equals(oldVal, kv.Value, StringComparison.Ordinal))
                    .Select(kv => kv.Key)
                    .ToList();

                var installedName = !string.IsNullOrWhiteSpace(cmd.ExpectedName) && depsAfter.ContainsKey(cmd.ExpectedName)
                    ? cmd.ExpectedName
                    : addedOrChanged.Count == 1
                        ? addedOrChanged[0]
                        : InferPackageNameFromSpec(spec, depsAfter.Keys);

                if (string.IsNullOrWhiteSpace(installedName)
                    || (!string.IsNullOrWhiteSpace(cmd.ExpectedName)
                        && (!string.Equals(installedName, cmd.ExpectedName, StringComparison.Ordinal)
                            || addedOrChanged.Any(k => !string.Equals(k, cmd.ExpectedName, StringComparison.Ordinal)))))
                {
                    await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                    return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "unexpected-package",
                        $"安装的包与预期 '{cmd.ExpectedName ?? spec}' 不一致，已自动回滚。", lastResult.Output);
                }

                depsAfter.TryGetValue(installedName, out var depSpec);
                var pkgDir = ResolveInstalledPackageDir(installedName, depSpec);
                var manifest = pkgDir is not null ? TryReadPackageManifest(pkgDir) : null;

                if (manifest is null || !manifest.IsBundle)
                {
                    await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                    return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "not-bundle",
                        $"包 '{installedName}' 未声明 dsh.bundle，已自动回滚。", lastResult.Output);
                }

                if (!string.IsNullOrWhiteSpace(cmd.ExpectedVersion)
                    && !string.Equals(manifest.Version, cmd.ExpectedVersion, StringComparison.Ordinal))
                {
                    await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                    return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "unexpected-package",
                        $"期望版本 {cmd.ExpectedVersion}，实际安装 {manifest.Version ?? "(未知)"}，已自动回滚。", lastResult.Output);
                }

                var compat = CheckCompatibility(installedName, manifest.Version, manifest.EnginesDsh);
                if (!compat.Compatible)
                {
                    await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                    return BuildChangeError(cmd.RequestId, nextSeq(), stageName, spec, "incompatible-version",
                        compat.Reason ?? $"版本不兼容（需要 DSH {manifest.EnginesDsh}），已自动回滚。", lastResult.Output);
                }

                // 写入 dsh.profile.bundles 启用状态
                if (cmd.Enabled)
                    SetBundleSelectionInManifest(installedName, enabled: true);

                return new DshBundleChangedEvent
                {
                    Sequence = nextSeq(),
                    RequestId = cmd.RequestId,
                    Stage = stageName,
                    Target = spec,
                    Changed = true,
                    Application = "applied",
                    BundleName = installedName,
                    Version = manifest.Version,
                    Output = lastResult.Output,
                    Bundles = ListBundles(),
                };
            }
            catch (OperationCanceledException)
            {
                EmitProgress("cancelling", "安装已取消，正在恢复 profile 文件…");
                await RestoreAsync(emitRestoring: true).ConfigureAwait(false);
                return new DshBundleChangedEvent
                {
                    Sequence = nextSeq(),
                    RequestId = cmd.RequestId,
                    Stage = stageName,
                    Target = spec,
                    Changed = false,
                    Application = "cancelled",
                    ErrorCode = "cancelled",
                    Error = "用户取消了安装，已恢复原有配置。",
                    Bundles = ListBundles(),
                };
            }
        }
        finally
        {
            _activeInstalls.TryRemove(cmd.RequestId, out _);
            _profileLock.Release();
        }
    }

    public bool CancelInstall(string targetRequestId)
    {
        if (_activeInstalls.TryGetValue(targetRequestId, out var cts))
        {
            try { cts.Cancel(); } catch { }
            return true;
        }
        return false;
    }

    public async Task<DshBundleChangedEvent> ToggleBundleAsync(
        ToggleDshBundleCommand cmd, Func<long> nextSeq, CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        await _profileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (deps, _) = ReadProfileManifest();
            if (!deps.ContainsKey(cmd.Name))
                return BuildChangeError(cmd.RequestId, nextSeq(), "enable", cmd.Name, "unknown-plugin", $"未安装组合包 '{cmd.Name}'。");

            SetBundleSelectionInManifest(cmd.Name, cmd.Enabled);
            return new DshBundleChangedEvent
            {
                Sequence = nextSeq(),
                RequestId = cmd.RequestId,
                Stage = "enable",
                Target = cmd.Name,
                Changed = true,
                Application = "applied",
                BundleName = cmd.Name,
                Bundles = ListBundles(),
            };
        }
        finally
        {
            _profileLock.Release();
        }
    }

    public async Task<DshBundleChangedEvent> RemoveBundleAsync(
        RemoveDshBundleCommand cmd, Func<long> nextSeq, CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        await _profileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (deps, _) = ReadProfileManifest();
            if (!deps.ContainsKey(cmd.Name))
                return BuildChangeError(cmd.RequestId, nextSeq(), "remove", cmd.Name, "unknown-plugin", $"未安装组合包 '{cmd.Name}'。");

            SetBundleSelectionInManifest(cmd.Name, enabled: false);
            var res = await _runner.RunAsync(
                ResolvePnpmCommand(),
                ["remove", cmd.Name],
                _profileDirectory,
                null,
                TimeSpan.FromMinutes(2),
                ct).ConfigureAwait(false);

            // 若 pnpm 缺失或已不在 node_modules，仍清理 package.json 依赖声明
            if (res.BinaryMissing || res.ExitCode != 0)
                RemoveDependencyFromManifest(cmd.Name);

            _runtimeOverlays.TryRemove(cmd.Name, out _);

            return new DshBundleChangedEvent
            {
                Sequence = nextSeq(),
                RequestId = cmd.RequestId,
                Stage = "remove",
                Target = cmd.Name,
                Changed = true,
                Application = "applied",
                BundleName = cmd.Name,
                Output = res.Output,
                Bundles = ListBundles(),
            };
        }
        finally
        {
            _profileLock.Release();
        }
    }

    public async Task<DshBundleChangedEvent> SetVersionExemptionAsync(
        SetDshVersionExemptionCommand cmd, Func<long> nextSeq, CancellationToken ct = default)
    {
        EnsureProfileInitialized();
        if (cmd.Enabled && !cmd.AcceptRisk)
        {
            return BuildChangeError(cmd.RequestId, nextSeq(), "enable", $"{cmd.PackageName}@{cmd.PackageVersion}",
                "operation-error", "授予版本不兼容豁免必须显式确认 acceptRisk=true。");
        }

        await _profileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var map = LoadExemptions();
            var key = $"{cmd.PackageName}@{cmd.PackageVersion}";
            if (cmd.Enabled)
            {
                if (!map.TryGetValue(key, out var list))
                {
                    list = [];
                    map[key] = list;
                }
                if (!list.Contains(_runtimeVersion.Raw, StringComparer.Ordinal))
                    list.Add(_runtimeVersion.Raw);
            }
            else if (map.TryGetValue(key, out var list))
            {
                list.RemoveAll(v => string.Equals(v, _runtimeVersion.Raw, StringComparison.Ordinal));
                if (list.Count == 0) map.Remove(key);
            }

            SaveExemptions(map);
            return new DshBundleChangedEvent
            {
                Sequence = nextSeq(),
                RequestId = cmd.RequestId,
                Stage = "enable",
                Target = key,
                Changed = true,
                Application = "applied",
                BundleName = cmd.PackageName,
                Version = cmd.PackageVersion,
                Bundles = ListBundles(),
            };
        }
        finally
        {
            _profileLock.Release();
        }
    }

    /// <summary>返回当前所有已启用且目录可读的 DSH Bundle 绝对路径及 patch 路径，供 M3 Sidecar 加载。</summary>
    public IReadOnlyList<(string Name, string PackageDir, string PatchPath)> GetEnabledBundleLoadTargets()
    {
        EnsureProfileInitialized();
        var (deps, selected) = ReadProfileManifest();
        var list = new List<(string, string, string)>();
        foreach (var name in selected)
        {
            deps.TryGetValue(name, out var depSpec);
            var dir = ResolveInstalledPackageDir(name, depSpec);
            if (dir is null) continue;
            var manifest = TryReadPackageManifest(dir);
            if (manifest is null || !manifest.IsBundle || string.IsNullOrWhiteSpace(manifest.BundlePatch))
                continue;
            var patchPath = Path.GetFullPath(Path.Combine(dir, manifest.BundlePatch.TrimStart('.', '/')));
            if (File.Exists(patchPath))
                list.Add((name, dir, patchPath));
        }
        return list;
    }

    // ── 内部工具方法 ────────────────────────────────────────────

    private void EnsureProfileInitialized()
    {
        Directory.CreateDirectory(_profileDirectory);
        if (!File.Exists(PackageJsonPath))
        {
            var initial = """
            {
              "name": "dougong-dsh-profile",
              "private": true,
              "dependencies": {},
              "dsh": {
                "profile": {
                  "bundles": []
                }
              }
            }
            """;
            File.WriteAllText(PackageJsonPath, initial, Utf8NoBom);
        }
        else
        {
            // 修复历史 UTF-8 BOM：Node/pnpm JSON.parse 不接受首字节 BOM
            try
            {
                var bytes = File.ReadAllBytes(PackageJsonPath);
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                    File.WriteAllBytes(PackageJsonPath, bytes[3..]);
            }
            catch { }
        }
    }

    private (Dictionary<string, string> Dependencies, List<string> SelectedBundles) ReadProfileManifest()
    {
        var deps = new Dictionary<string, string>(StringComparer.Ordinal);
        var bundles = new List<string>();
        if (!File.Exists(PackageJsonPath)) return (deps, bundles);

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PackageJsonPath));
            var root = doc.RootElement;
            if (root.TryGetProperty("dependencies", out var depsEl) && depsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in depsEl.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        deps[p.Name] = p.Value.GetString()!;
                }
            }
            if (root.TryGetProperty("dsh", out var dshEl) && dshEl.ValueKind == JsonValueKind.Object
                && dshEl.TryGetProperty("profile", out var profEl) && profEl.ValueKind == JsonValueKind.Object
                && profEl.TryGetProperty("bundles", out var bEl) && bEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in bEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        bundles.Add(item.GetString()!);
                }
            }
        }
        catch
        {
            // 受损清单保持空集合，后续校验回报诊断
        }

        return (deps, bundles);
    }

    private void SetBundleSelectionInManifest(string packageName, bool enabled)
    {
        var root = JsonNode.Parse(File.ReadAllText(PackageJsonPath)) as JsonObject ?? new JsonObject();
        var dsh = root["dsh"] as JsonObject ?? new JsonObject();
        root["dsh"] = dsh;
        var profile = dsh["profile"] as JsonObject ?? new JsonObject();
        dsh["profile"] = profile;
        var arr = profile["bundles"] as JsonArray ?? new JsonArray();
        profile["bundles"] = arr;

        var existing = arr.Select(n => n?.GetValue<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        existing.RemoveAll(s => string.Equals(s, packageName, StringComparison.Ordinal));
        if (enabled) existing.Add(packageName);

        var nextArr = new JsonArray();
        foreach (var item in existing) nextArr.Add(item);
        profile["bundles"] = nextArr;

        WriteManifestAtomically(root);
    }

    private void RemoveDependencyFromManifest(string packageName)
    {
        var root = JsonNode.Parse(File.ReadAllText(PackageJsonPath)) as JsonObject;
        if (root is null) return;
        if (root["dependencies"] is JsonObject deps)
            deps.Remove(packageName);
        WriteManifestAtomically(root);
    }

    private void WriteManifestAtomically(JsonObject root)
    {
        var tmp = PackageJsonPath + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(PrettyJson), Utf8NoBom);
        File.Move(tmp, PackageJsonPath, overwrite: true);
    }

    private Dictionary<string, List<string>> LoadExemptions()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!File.Exists(CompatibilityPath)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(CompatibilityPath));
            if (doc.RootElement.TryGetProperty("exemptions", out var exEl) && exEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in exEl.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Array) continue;
                    var list = p.Value.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!)
                        .ToList();
                    if (list.Count > 0) result[p.Name] = list;
                }
            }
        }
        catch { }
        return result;
    }

    private void SaveExemptions(Dictionary<string, List<string>> map)
    {
        var tmp = CompatibilityPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new { exemptions = map }, PrettyJson), Utf8NoBom);
        File.Move(tmp, CompatibilityPath, overwrite: true);
    }

    private string? ResolveInstalledPackageDir(string packageName, string? depSpec)
    {
        var nmDir = Path.Combine(NodeModulesPath, packageName.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(nmDir)) return nmDir;

        if (!string.IsNullOrWhiteSpace(depSpec)
            && (depSpec.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                || depSpec.StartsWith("link:", StringComparison.OrdinalIgnoreCase)))
        {
            var local = ResolveLocalPathSpec(depSpec);
            if (Directory.Exists(local)) return local;
        }
        return null;
    }

    private string ResolveLocalPathSpec(string spec)
    {
        var raw = spec;
        if (raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) raw = raw[5..];
        else if (raw.StartsWith("link:", StringComparison.OrdinalIgnoreCase)) raw = raw[5..];
        if (raw.StartsWith("~/", StringComparison.Ordinal))
            raw = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), raw[2..]);
        return Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(_profileDirectory, raw));
    }

    private sealed record PackageManifestInfo(
        string? Name,
        string? Version,
        string? Description,
        string? Icon,
        bool IsBundle,
        string? BundlePatch,
        string? EnginesDsh);

    private static PackageManifestInfo? TryReadPackageManifest(string packageDir)
    {
        var pkgPath = Path.Combine(packageDir, "package.json");
        if (!File.Exists(pkgPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pkgPath));
            return ParsePackageManifestElement(doc.RootElement);
        }
        catch
        {
            return null;
        }
    }

    private static PackageManifestInfo? TryParsePnpmViewJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var el = doc.RootElement;
            if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0)
                el = el[el.GetArrayLength() - 1];
            if (el.ValueKind != JsonValueKind.Object) return null;
            return ParsePackageManifestElement(el);
        }
        catch
        {
            return null;
        }
    }

    private static PackageManifestInfo ParsePackageManifestElement(JsonElement root)
    {
        var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
        var version = root.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : null;
        var desc = root.TryGetProperty("description", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
        var icon = root.TryGetProperty("icon", out var iEl) && iEl.ValueKind == JsonValueKind.String ? iEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(icon)
            && root.TryGetProperty("dsh", out var dshMetaHost) && dshMetaHost.ValueKind == JsonValueKind.Object
            && dshMetaHost.TryGetProperty("meta", out var dshMetaEl) && dshMetaEl.ValueKind == JsonValueKind.Object
            && dshMetaEl.TryGetProperty("icon", out var dshIconEl) && dshIconEl.ValueKind == JsonValueKind.String)
        {
            icon = dshIconEl.GetString();
        }
        if (string.IsNullOrWhiteSpace(icon)
            && root.TryGetProperty("exports", out var expEl) && expEl.ValueKind == JsonValueKind.Object
            && expEl.TryGetProperty("./icon", out var expIconEl) && expIconEl.ValueKind == JsonValueKind.String)
        {
            icon = expIconEl.GetString();
        }

        var isBundle = false;
        string? patch = null;
        if (root.TryGetProperty("dsh", out var dshEl) && dshEl.ValueKind == JsonValueKind.Object
            && dshEl.TryGetProperty("bundle", out var bEl))
        {
            if (bEl.ValueKind == JsonValueKind.Object)
            {
                isBundle = true;
                patch = bEl.TryGetProperty("patch", out var pEl) && pEl.ValueKind == JsonValueKind.String
                    ? pEl.GetString()
                    : "./cordis.patch.yml";
            }
            else if (bEl.ValueKind == JsonValueKind.True)
            {
                isBundle = true;
                patch = "./cordis.patch.yml";
            }
        }

        string? enginesDsh = null;
        if (root.TryGetProperty("engines", out var eEl) && eEl.ValueKind == JsonValueKind.Object
            && eEl.TryGetProperty("dsh", out var edEl) && edEl.ValueKind == JsonValueKind.String)
        {
            enginesDsh = edEl.GetString()?.Trim();
        }

        return new PackageManifestInfo(name, version, desc, icon, isBundle, patch, enginesDsh);
    }

    private static string? ReadLocalizedMetaField(string packageDir, string language, string field)
    {
        var lang = string.IsNullOrWhiteSpace(language) ? "zh" : language.Trim().ToLowerInvariant();
        var candidates = lang.StartsWith("zh", StringComparison.Ordinal)
            ? new[] { "zh.json", "en.json" }
            : new[] { $"{lang}.json", "en.json" };

        foreach (var file in candidates)
        {
            var path = Path.Combine(packageDir, "locale", file);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("meta", out var metaEl) && metaEl.ValueKind == JsonValueKind.Object
                    && metaEl.TryGetProperty(field, out var fEl) && fEl.ValueKind == JsonValueKind.String)
                {
                    return fEl.GetString();
                }
            }
            catch { }
        }
        return null;
    }

    private static string? TryReadIconDataUrl(string packageDir, string? iconRel)
    {
        if (string.IsNullOrWhiteSpace(iconRel)) return null;
        var full = Path.GetFullPath(Path.Combine(packageDir, iconRel.TrimStart('.', '/')));
        if (!full.StartsWith(Path.GetFullPath(packageDir), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return null;
        try
        {
            var bytes = File.ReadAllBytes(full);
            // 1:1 对齐 DSH @deepseek-ai/dsh-app-boot package-meta.ts MAX_ICON_BYTES = 256 * 1024
            if (bytes.Length == 0 || bytes.Length > 256 * 1024) return null;
            var mime = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => null,
            };
            return mime is null ? null : $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>轻量解析 <c>cordis.patch.yml</c> 中声明的 <c>id</c> + <c>name</c> 行，供插件详情展示。</summary>
    private static IReadOnlyList<DshBundleRowInfo> ParsePatchRows(string patchPath)
    {
        if (!File.Exists(patchPath)) return [];
        var rows = new List<DshBundleRowInfo>();
        string? curId = null;
        string? curName = null;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(curId) && !string.IsNullOrWhiteSpace(curName)
                && !string.Equals(curName, "cordis:group", StringComparison.Ordinal))
            {
                rows.Add(new DshBundleRowInfo(curId!, curName!, "declared"));
            }
            curId = null;
            curName = null;
        }

        try
        {
            foreach (var rawLine in File.ReadLines(patchPath))
            {
                var line = rawLine.TrimEnd();
                if (line.TrimStart().StartsWith('#')) continue;
                var idMatch = PatchRowIdRegex.Match(line);
                if (idMatch.Success)
                {
                    if (curId is not null) Flush();
                    curId = idMatch.Groups[1].Value.Trim();
                    continue;
                }
                var nameMatch = PatchRowNameRegex.Match(line);
                if (nameMatch.Success && curId is not null)
                {
                    curName = nameMatch.Groups[1].Value.Trim();
                    Flush();
                }
            }
            Flush();
        }
        catch { }

        return rows;
    }

    private (bool Compatible, string? Reason) CheckCompatibility(string packageName, string? version, string? enginesDsh)
    {
        if (string.IsNullOrWhiteSpace(enginesDsh)) return (true, null);
        if (!string.IsNullOrWhiteSpace(version) && IsVersionExempt(packageName, version))
            return (true, null);
        if (DshSemVer.SatisfiesRange(_runtimeVersion, enginesDsh))
            return (true, null);
        return (false, $"需要 DSH {enginesDsh}（当前兼容版本 {_runtimeVersion.Raw}）");
    }

    private static IReadOnlyList<string> BuildRegistryPlan(string? preferred)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var norm = preferred.Trim();
            list.Add(norm);
            var lower = norm.TrimEnd('/').ToLowerInvariant();
            // 对齐 DSH：私有源只问自己，不回退公共源
            if (lower != OfficialNpmRegistry.TrimEnd('/') && lower != NpmMirrorRegistry.TrimEnd('/'))
                return list;
        }
        if (!list.Any(r => string.Equals(r.TrimEnd('/'), OfficialNpmRegistry.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            list.Add(OfficialNpmRegistry);
        if (!list.Any(r => string.Equals(r.TrimEnd('/'), NpmMirrorRegistry.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            list.Add(NpmMirrorRegistry);
        return list;
    }

    private static string? InferPackageNameFromSpec(string spec, IEnumerable<string> installedKeys)
    {
        var s = spec.Trim();
        var atIdx = s.StartsWith('@') ? s.IndexOf('@', 1) : s.IndexOf('@');
        var candidate = atIdx > 0 ? s[..atIdx] : s;
        return installedKeys.FirstOrDefault(k => string.Equals(k, candidate, StringComparison.Ordinal));
    }

    private static string ClassifyInstallFailure(DshCommandResult? res)
    {
        if (res is null) return "unknown";
        if (res.BinaryMissing) return "pnpm-missing";
        if (res.TimedOut) return "timeout";
        var o = res.Output;
        if (o.Contains("E404", StringComparison.OrdinalIgnoreCase) || o.Contains("ERR_PNPM_FETCH_404", StringComparison.OrdinalIgnoreCase))
            return "not-found";
        if (o.Contains("ERR_PNPM_NO_MATCHING_VERSION", StringComparison.OrdinalIgnoreCase))
            return "no-matching-version";
        if (o.Contains("Ignored build scripts", StringComparison.OrdinalIgnoreCase))
            return "build-blocked";
        if (o.Contains("EAI_AGAIN", StringComparison.OrdinalIgnoreCase)
            || o.Contains("ENOTFOUND", StringComparison.OrdinalIgnoreCase)
            || o.Contains("ETIMEDOUT", StringComparison.OrdinalIgnoreCase)
            || o.Contains("ECONNREFUSED", StringComparison.OrdinalIgnoreCase))
            return "network";
        if (o.Contains("ENOSPC", StringComparison.OrdinalIgnoreCase))
            return "disk-full";
        if (o.Contains("EACCES", StringComparison.OrdinalIgnoreCase) || o.Contains("EPERM", StringComparison.OrdinalIgnoreCase))
            return "permission";
        return "unknown";
    }

    private static DshBundleChangedEvent BuildChangeError(
        string requestId, long seq, string stage, string target, string code, string error, string? output = null) =>
        new()
        {
            Sequence = seq,
            RequestId = requestId,
            Stage = stage,
            Target = target,
            Changed = false,
            Application = "failed",
            ErrorCode = code,
            Error = error,
            Output = output,
        };

    private static string FirstLine(string text)
    {
        var idx = text.IndexOfAny(['\r', '\n']);
        return (idx >= 0 ? text[..idx] : text).Trim();
    }
}
