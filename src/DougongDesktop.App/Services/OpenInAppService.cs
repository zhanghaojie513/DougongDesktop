using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.App.Services;

/// <summary>
/// 已探测到的本地「在应用中打开」目标（1:1 对齐 DSH <c>dsh-host-open-in-app</c> + <c>dsh-client-ui-open-in-app</c>）。
/// </summary>
public sealed record OpenInAppTarget(
    string Id,
    string Label,
    string? BundleOrExecutablePath = null,
    IImage? Icon = null);

/// <summary>
/// 本地目录打开应用探测、图标提取与隔离环境启动器（1:1 对齐 DSH <c>OPEN_IN_APP_CATALOG</c>）。
/// </summary>
public static class OpenInAppService
{
    private sealed record CatalogEntry(
        string Id,
        string Label,
        string[] MacBundles,
        string[]? WindowsExes = null,
        string[]? LinuxCommands = null,
        string? FixedMacIconPath = null,
        bool IsShellOpen = false,
        bool IsXcode = false,
        string[]? LaunchArgsPrefix = null);

    // 严格按 DSH catalog.ts 菜单顺序与 locales.ts 简体中文文案排列
    private static readonly CatalogEntry[] Catalog =
    [
        new("finder", "访达", [], FixedMacIconPath: "/System/Library/CoreServices/Finder.app", IsShellOpen: true),
        new("explorer", "文件资源管理器", [], WindowsExes: ["explorer.exe"], IsShellOpen: true),
        new("filemanager", "文件管理器", [], LinuxCommands: ["xdg-open"], IsShellOpen: true),
        new("cursor", "Cursor", ["Cursor.app"], WindowsExes: ["Cursor.exe"], LinuxCommands: ["cursor"]),
        new("vscode", "VS Code", ["Visual Studio Code.app"], WindowsExes: ["Code.exe"], LinuxCommands: ["code"]),
        new("vscodeinsiders", "VS Code Insiders", ["Visual Studio Code - Insiders.app"], WindowsExes: ["Code - Insiders.exe"], LinuxCommands: ["code-insiders"]),
        new("windsurf", "Windsurf", ["Windsurf.app"], WindowsExes: ["Windsurf.exe"], LinuxCommands: ["windsurf"]),
        new("zed", "Zed", ["Zed.app", "Zed Preview.app"], LinuxCommands: ["zed"]),
        new("sublimetext", "Sublime Text", ["Sublime Text.app"], WindowsExes: ["sublime_text.exe"], LinuxCommands: ["subl"]),
        new("xcode", "Xcode", ["Xcode.app"], IsXcode: true),
        new("androidstudio", "Android Studio", ["Android Studio.app"], WindowsExes: ["studio64.exe"], LinuxCommands: ["studio"]),
        new("intellij", "IntelliJ IDEA", ["IntelliJ IDEA.app", "IntelliJ IDEA Ultimate.app", "IntelliJ IDEA CE.app"], WindowsExes: ["idea64.exe"], LinuxCommands: ["idea"]),
        new("pycharm", "PyCharm", ["PyCharm.app", "PyCharm Professional.app", "PyCharm CE.app", "PyCharm Community.app"], WindowsExes: ["pycharm64.exe"], LinuxCommands: ["pycharm"]),
        new("webstorm", "WebStorm", ["WebStorm.app"], WindowsExes: ["webstorm64.exe"], LinuxCommands: ["webstorm"]),
        new("phpstorm", "PhpStorm", ["PhpStorm.app"], WindowsExes: ["phpstorm64.exe"], LinuxCommands: ["phpstorm"]),
        new("goland", "GoLand", ["GoLand.app"], WindowsExes: ["goland64.exe"], LinuxCommands: ["goland"]),
        new("rider", "Rider", ["Rider.app", "JetBrains Rider.app"], WindowsExes: ["rider64.exe"], LinuxCommands: ["rider"]),
        new("rustrover", "RustRover", ["RustRover.app"], WindowsExes: ["rustrover64.exe"], LinuxCommands: ["rustrover"]),
        new("fork", "Fork", ["Fork.app"], WindowsExes: ["Fork.exe"]),
        new("sourcetree", "Sourcetree", ["Sourcetree.app"]),
        new("github", "GitHub Desktop", ["GitHub Desktop.app"], WindowsExes: ["GitHubDesktop.exe"]),
        new("tower", "Tower", ["Tower.app"]),
        new("gitkraken", "GitKraken", ["GitKraken.app"]),
        new("smartgit", "SmartGit", ["SmartGit.app"]),
        new("sublimemerge", "Sublime Merge", ["Sublime Merge.app"], WindowsExes: ["sublime_merge.exe"], LinuxCommands: ["smerge"]),
        new("ghostty", "Ghostty", ["Ghostty.app"], LinuxCommands: ["ghostty"]),
        new("warp", "Warp", ["Warp.app"]),
        new("iterm", "iTerm2", ["iTerm.app"]),
        new("kitty", "kitty", ["kitty.app"], LinuxCommands: ["kitty"]),
        new("terminal", "终端", [], FixedMacIconPath: "/System/Applications/Utilities/Terminal.app", LaunchArgsPrefix: ["-a", "Terminal"]),
        new("windowsterminal", "Windows Terminal", [], WindowsExes: ["wt.exe"], LaunchArgsPrefix: ["-d"]),
        new("gitbash", "Git Bash", [], WindowsExes: ["git-bash.exe"]),
        new("gnometerminal", "GNOME Terminal", [], LinuxCommands: ["gnome-terminal"]),
        new("konsole", "Konsole", [], LinuxCommands: ["konsole"]),
    ];

    private static readonly ConcurrentDictionary<string, IImage?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> PendingIconExtraction = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ProbeGate = new();
    private static IReadOnlyList<OpenInAppTarget>? _cachedTargets;

    /// <summary>探测本机已安装的应用列表（按 DSH 菜单顺序返回）。</summary>
    public static IReadOnlyList<OpenInAppTarget> DetectInstalledTargets(bool forceRefresh = false)
    {
        lock (ProbeGate)
        {
            if (!forceRefresh && _cachedTargets is not null)
                return AttachCachedIcons(_cachedTargets);
        }

        var detected = ProbeInstalledTargetsCore();
        lock (ProbeGate)
            _cachedTargets = detected;

        // 后台异步提取 macOS .app 图标 PNG，不阻塞菜单首次展开
        if (OperatingSystem.IsMacOS())
        {
            foreach (var item in detected)
            {
                if (!string.IsNullOrWhiteSpace(item.BundleOrExecutablePath))
                    QueueMacIconExtraction(item.Id, item.BundleOrExecutablePath);
            }
        }

        return AttachCachedIcons(detected);
    }

    private static IReadOnlyList<OpenInAppTarget> AttachCachedIcons(IReadOnlyList<OpenInAppTarget> raw)
    {
        var result = new List<OpenInAppTarget>(raw.Count);
        foreach (var item in raw)
        {
            var icon = TryGetCachedIcon(item.Id);
            result.Add(icon is null ? item : item with { Icon = icon });
        }
        return result;
    }

    private static IReadOnlyList<OpenInAppTarget> ProbeInstalledTargetsCore()
    {
        var list = new List<OpenInAppTarget>();
        if (OperatingSystem.IsMacOS())
        {
            var homeApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications");
            var roots = new[] { "/Applications", homeApps };

            foreach (var entry in Catalog)
            {
                if (entry.Id == "finder")
                {
                    list.Add(new OpenInAppTarget(entry.Id, entry.Label, entry.FixedMacIconPath));
                    continue;
                }
                if (entry.Id == "terminal")
                {
                    list.Add(new OpenInAppTarget(entry.Id, entry.Label, entry.FixedMacIconPath));
                    continue;
                }
                if (entry.IsXcode)
                {
                    var xcodePath = ResolveXcodeBundle(roots);
                    if (xcodePath is not null)
                        list.Add(new OpenInAppTarget(entry.Id, entry.Label, xcodePath));
                    continue;
                }
                if (entry.MacBundles.Length == 0) continue;

                var resolved = FindMacAppBundle(roots, entry.MacBundles);
                if (resolved is not null)
                    list.Add(new OpenInAppTarget(entry.Id, entry.Label, resolved));
            }
            return list;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var entry in Catalog)
            {
                if (entry.Id == "explorer")
                {
                    list.Add(new OpenInAppTarget(entry.Id, entry.Label));
                    continue;
                }
                if (entry.WindowsExes is not { Length: > 0 }) continue;
                var resolved = FindInPath(entry.WindowsExes);
                if (resolved is not null)
                    list.Add(new OpenInAppTarget(entry.Id, entry.Label, resolved));
            }
            return list;
        }

        // Linux
        foreach (var entry in Catalog)
        {
            if (entry.LinuxCommands is not { Length: > 0 }) continue;
            var resolved = FindInPath(entry.LinuxCommands);
            if (resolved is not null)
                list.Add(new OpenInAppTarget(entry.Id, entry.Label, resolved));
        }

        return list;
    }

    /// <summary>在指定应用中打开目标工作区目录（带凭据清洗环境变量，对齐 DSH <c>launchDetachedApp</c>）。</summary>
    public static (bool Ok, string? ErrorMessage) Launch(string appId, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return (false, "目标工作区目录不存在");

        var targets = DetectInstalledTargets();
        var target = targets.FirstOrDefault(t => string.Equals(t.Id, appId, StringComparison.OrdinalIgnoreCase));
        var entry = Catalog.FirstOrDefault(c => string.Equals(c.Id, appId, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return (false, "未找到对应本地应用");

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = CreateScrubbedStartInfo("open");
                if (entry.IsShellOpen)
                {
                    psi.ArgumentList.Add(directory);
                }
                else if (entry.Id == "terminal")
                {
                    psi.ArgumentList.Add("-a");
                    psi.ArgumentList.Add("Terminal");
                    psi.ArgumentList.Add(directory);
                }
                else if (!string.IsNullOrWhiteSpace(target?.BundleOrExecutablePath))
                {
                    psi.ArgumentList.Add("-a");
                    psi.ArgumentList.Add(target.BundleOrExecutablePath);
                    psi.ArgumentList.Add(directory);
                }
                else
                {
                    return (false, $"未检测到已安装的 {entry.Label}");
                }

                Process.Start(psi);
                return (true, null);
            }

            if (OperatingSystem.IsWindows())
            {
                if (entry.IsShellOpen)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
                    return (true, null);
                }
                var exe = target?.BundleOrExecutablePath ?? entry.WindowsExes?.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(exe))
                    return (false, $"未检测到已安装的 {entry.Label}");
                var psi = CreateScrubbedStartInfo(exe);
                if (entry.LaunchArgsPrefix is not null)
                {
                    foreach (var arg in entry.LaunchArgsPrefix)
                        psi.ArgumentList.Add(arg);
                }
                psi.ArgumentList.Add(directory);
                Process.Start(psi);
                return (true, null);
            }

            var linuxCmd = target?.BundleOrExecutablePath ?? entry.LinuxCommands?.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(linuxCmd))
                return (false, $"未检测到已安装的 {entry.Label}");
            var lpsi = CreateScrubbedStartInfo(linuxCmd);
            if (entry.Id == "ghostty")
                lpsi.ArgumentList.Add($"--working-directory={directory}");
            else if (entry.Id == "kitty")
            {
                lpsi.ArgumentList.Add("--directory");
                lpsi.ArgumentList.Add(directory);
            }
            else if (entry.Id == "konsole")
            {
                lpsi.ArgumentList.Add("--workdir");
                lpsi.ArgumentList.Add(directory);
            }
            else
            {
                lpsi.ArgumentList.Add(directory);
            }
            Process.Start(lpsi);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static ProcessStartInfo CreateScrubbedStartInfo(string fileName)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // 清洗敏感环境变量，避免宿主 API Key / Secret 泄露给外部编辑器或终端（对齐 DSH scrubbedParentEnv）
        var toRemove = psi.Environment.Keys
            .Where(k =>
                k.Contains("KEY", StringComparison.OrdinalIgnoreCase)
                || k.Contains("SECRET", StringComparison.OrdinalIgnoreCase)
                || k.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)
                || k.Contains("PASS", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var key in toRemove)
            psi.Environment.Remove(key);

        return psi;
    }

    private static string? FindMacAppBundle(string[] roots, string[] bundleNames)
    {
        foreach (var name in bundleNames)
        {
            foreach (var root in roots)
            {
                var full = Path.Combine(root, name);
                if (Directory.Exists(full))
                    return full;
            }
        }
        return null;
    }

    private static string? ResolveXcodeBundle(string[] roots)
    {
        var direct = FindMacAppBundle(roots, ["Xcode.app"]);
        if (direct is not null) return direct;

        try
        {
            var psi = new ProcessStartInfo("xcode-select", "-p")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            var stdout = proc?.StandardOutput.ReadToEnd()?.Trim();
            proc?.WaitForExit(800);
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                var appIdx = stdout.IndexOf(".app", StringComparison.OrdinalIgnoreCase);
                if (appIdx > 0)
                {
                    var bundle = stdout[..(appIdx + 4)];
                    if (Directory.Exists(bundle)) return bundle;
                }
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    private static string? FindInPath(string[] names)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;
        var dirs = pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in names)
        {
            foreach (var dir in dirs)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
        }
        return null;
    }

    private static string IconCachePath(string appId) =>
        Path.Combine(AppSettings.DirectoryPath, "cache", "app-icons", $"{appId}.png");

    private static IImage? TryGetCachedIcon(string appId)
    {
        if (IconCache.TryGetValue(appId, out var cached))
            return cached;

        var path = IconCachePath(appId);
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            var bmp = new Bitmap(fs);
            IconCache[appId] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static void QueueMacIconExtraction(string appId, string bundlePath)
    {
        var outPath = IconCachePath(appId);
        if (File.Exists(outPath) || !PendingIconExtraction.TryAdd(appId, 1))
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var resourcesDir = Path.Combine(bundlePath, "Contents", "Resources");
                if (!Directory.Exists(resourcesDir)) return;

                string? icnsFile = null;
                var plistPath = Path.Combine(bundlePath, "Contents", "Info.plist");
                if (File.Exists(plistPath))
                {
                    var plPsi = new ProcessStartInfo("plutil")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true,
                    };
                    plPsi.ArgumentList.Add("-extract");
                    plPsi.ArgumentList.Add("CFBundleIconFile");
                    plPsi.ArgumentList.Add("raw");
                    plPsi.ArgumentList.Add("-o");
                    plPsi.ArgumentList.Add("-");
                    plPsi.ArgumentList.Add(plistPath);
                    using var pl = Process.Start(plPsi);
                    var raw = pl?.StandardOutput.ReadToEnd()?.Trim();
                    pl?.WaitForExit(1500);
                    if (!string.IsNullOrWhiteSpace(raw))
                        icnsFile = raw.EndsWith(".icns", StringComparison.OrdinalIgnoreCase) ? raw : $"{raw}.icns";
                }

                var icnsPath = !string.IsNullOrWhiteSpace(icnsFile) ? Path.Combine(resourcesDir, icnsFile) : null;
                if (string.IsNullOrWhiteSpace(icnsPath) || !File.Exists(icnsPath))
                {
                    icnsPath = Directory.EnumerateFiles(resourcesDir, "*.icns").FirstOrDefault();
                }
                if (string.IsNullOrWhiteSpace(icnsPath) || !File.Exists(icnsPath))
                    return;

                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                var tmpOut = outPath + ".tmp.png";
                var sipsPsi = new ProcessStartInfo("sips")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                sipsPsi.ArgumentList.Add("-s");
                sipsPsi.ArgumentList.Add("format");
                sipsPsi.ArgumentList.Add("png");
                sipsPsi.ArgumentList.Add("-Z");
                sipsPsi.ArgumentList.Add("64");
                sipsPsi.ArgumentList.Add(icnsPath);
                sipsPsi.ArgumentList.Add("--out");
                sipsPsi.ArgumentList.Add(tmpOut);
                using var sips = Process.Start(sipsPsi);
                sips?.WaitForExit(2500);
                if (sips?.ExitCode == 0 && File.Exists(tmpOut))
                    File.Move(tmpOut, outPath, overwrite: true);
            }
            catch
            {
                // 图标提取失败时回退 Lucide 通用图标
            }
            finally
            {
                PendingIconExtraction.TryRemove(appId, out _);
            }
        });
    }
}
