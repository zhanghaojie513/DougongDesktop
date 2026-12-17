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
    private static readonly ConcurrentDictionary<string, IImage?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> PendingIconExtraction = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>探测本机已安装的应用列表（按 DSH 菜单顺序返回）。</summary>
    public static IReadOnlyList<OpenInAppTarget> DetectInstalledTargets(bool forceRefresh = false)
    {
        var detected = DesktopApplications.DetectInstalledTargets(forceRefresh)
            .Select(t => new OpenInAppTarget(t.Id, t.Label, t.BundleOrExecutablePath)).ToArray();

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

    public static (bool Ok, string? ErrorMessage) Launch(string appId, string directory) =>
        DesktopApplications.Launch(appId, directory);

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
