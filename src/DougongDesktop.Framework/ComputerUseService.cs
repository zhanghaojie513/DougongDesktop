using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>
/// 原生桌面操控（Computer Use）macOS 服务（对齐 DSH <c>dsh-cua</c> + <c>dsh-experimental-cua-macos</c>）：
/// <list type="bullet">
/// <item>自动编译并临时签名独立 <c>DougongComputerUse.app</c>（承接 macOS 辅助功能与屏幕录制 TCC 权限）</item>
/// <item>托管常驻 NDJSON JSON-RPC 子进程，崩溃自动恢复</item>
/// <item>维护敏感密码管理器硬黑名单与按应用粒度的会话/持久授权表</item>
/// </list>
/// </summary>
public sealed class ComputerUseService : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>默认硬拒绝的敏感凭证类应用前缀（与安全边界一致，禁止自动操控）。</summary>
    public static readonly string[] BlockedBundlePrefixes =
    [
        "com.apple.keychainaccess",
        "com.apple.passwords",
        "com.1password",
        "com.agilebits.onepassword",
        "com.bitwarden",
        "com.lastpass",
        "com.dashlane",
    ];

    private readonly string _authStorePath;
    private readonly SemaphoreSlim _rpcGate = new(1, 1);
    private readonly object _authSync = new();
    private Dictionary<string, CuaAppAuthorizationInfo> _persistentAuths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _sessionAuths = new(StringComparer.Ordinal);
    private Process? _helperProcess;
    private int _nextRpcId;
    private bool _disposed;

    public ComputerUseService(string? dataRoot = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(home, ".dougong-desktop", "cua")
            : Path.GetFullPath(dataRoot);
        _authStorePath = Path.Combine(root, "authorizations.json");
        LoadPersistentAuthorizations();
    }

    public static bool IsBlockedBundleId(string? bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) return false;
        var norm = bundleId.Trim().ToLowerInvariant();
        return BlockedBundlePrefixes.Any(prefix => norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsAppAuthorized(string sessionId, string bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId) || IsBlockedBundleId(bundleId)) return false;
        lock (_authSync)
        {
            if (_persistentAuths.ContainsKey(bundleId)) return true;
            return _sessionAuths.TryGetValue(sessionId, out var set) && set.Contains(bundleId);
        }
    }

    public void GrantAppAuthorization(string? sessionId, string bundleId, string? appName, bool persistent)
    {
        if (string.IsNullOrWhiteSpace(bundleId) || IsBlockedBundleId(bundleId)) return;
        var cleanId = bundleId.Trim();
        var cleanName = string.IsNullOrWhiteSpace(appName) ? cleanId : appName.Trim();
        lock (_authSync)
        {
            if (persistent)
            {
                SavePersistentAuthorizationsLocked(new(_persistentAuths, _persistentAuths.Comparer)
                {
                    [cleanId] = new CuaAppAuthorizationInfo(cleanId, cleanName, "always", DateTimeOffset.UtcNow)
                });
            }
            else if (!string.IsNullOrWhiteSpace(sessionId))
            {
                if (!_sessionAuths.TryGetValue(sessionId, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    _sessionAuths[sessionId] = set;
                }
                set.Add(cleanId);
            }
        }
    }

    public void RevokeAppAuthorization(string bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) return;
        var cleanId = bundleId.Trim();
        lock (_authSync)
        {
            if (_persistentAuths.ContainsKey(cleanId))
            {
                var updated = new Dictionary<string, CuaAppAuthorizationInfo>(_persistentAuths, _persistentAuths.Comparer);
                updated.Remove(cleanId);
                SavePersistentAuthorizationsLocked(updated);
            }
            foreach (var set in _sessionAuths.Values)
                set.Remove(cleanId);
        }
    }

    public IReadOnlyList<CuaAppAuthorizationInfo> ListAuthorizedApps()
    {
        lock (_authSync)
        {
            var map = new Dictionary<string, CuaAppAuthorizationInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _persistentAuths)
                map[kv.Key] = kv.Value;
            foreach (var set in _sessionAuths.Values)
            {
                foreach (var bid in set)
                {
                    if (!map.ContainsKey(bid))
                        map[bid] = new CuaAppAuthorizationInfo(bid, bid, "session", DateTimeOffset.UtcNow);
                }
            }
            return [.. map.Values.OrderBy(a => a.AppName, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>只读检查系统权限与 Helper 就绪状态（绝不主动弹出系统授权对话框）。</summary>
    public async Task<CuaStatusEvent> GetStatusAsync(long sequence, string? requestId = null, CancellationToken ct = default, bool includeRunningApps = false)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return new CuaStatusEvent
            {
                Sequence = sequence,
                RequestId = requestId,
                Supported = false,
                Platform = Environment.OSVersion.Platform.ToString(),
                HelperReady = false,
                AuthorizedApps = ListAuthorizedApps(),
                Error = "原生桌面操控（Computer Use）当前仅支持 macOS 宿主。",
            };
        }

        var (bundlePath, execPath, buildErr) = EnsureHelperAppBuilt();
        if (execPath is null)
        {
            return new CuaStatusEvent
            {
                Sequence = sequence,
                RequestId = requestId,
                Supported = true,
                Platform = "macos",
                HelperReady = false,
                HelperBundlePath = bundlePath,
                AuthorizedApps = ListAuthorizedApps(),
                Error = buildErr ?? "未能编译或定位 DougongComputerUse.app。",
            };
        }

        try
        {
            var res = await InvokeRpcAsync("check_permissions", new { }, ct).ConfigureAwait(false);
            var ax = res.TryGetProperty("accessibility", out var axEl) && axEl.GetBoolean();
            var sr = res.TryGetProperty("screenRecording", out var srEl) && srEl.GetBoolean();
            return new CuaStatusEvent
            {
                Sequence = sequence,
                RequestId = requestId,
                Supported = true,
                Platform = "macos",
                HelperReady = true,
                RunningApps = includeRunningApps ? await RunningAppsAsync(ct).ConfigureAwait(false) : [],
                HelperBundlePath = bundlePath,
                AccessibilityGranted = ax,
                ScreenRecordingGranted = sr,
                AuthorizedApps = ListAuthorizedApps(),
            };
        }
        catch (Exception ex)
        {
            return new CuaStatusEvent
            {
                Sequence = sequence,
                RequestId = requestId,
                Supported = true,
                Platform = "macos",
                HelperReady = false,
                HelperBundlePath = bundlePath,
                AuthorizedApps = ListAuthorizedApps(),
                Error = ex.Message,
            };
        }
    }

    public async Task<CuaStatusEvent> OpenPrivacySettingsAsync(string pane, long sequence, string? requestId = null, CancellationToken ct = default)
    {
        if (pane is not ("accessibility" or "screen_recording"))
            throw new ArgumentException("未知的隐私设置面板。", nameof(pane));
        var result = await InvokeRpcAsync("open_privacy_settings", new { pane }, ct).ConfigureAwait(false);
        if (!result.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("无法打开系统设置，请手动进入“隐私与安全性”。");
        return await GetStatusAsync(sequence, requestId, ct).ConfigureAwait(false);
    }

    private async Task<CuaRunningAppInfo[]> RunningAppsAsync(CancellationToken ct)
    {
        var result = await InvokeRpcAsync("list_apps", new { }, ct).ConfigureAwait(false);
        return result.GetProperty("apps").EnumerateArray()
            .Select(app => new CuaRunningAppInfo(app.GetProperty("bundleId").GetString() ?? "",
                app.GetProperty("name").GetString() ?? ""))
            .Where(app => !string.IsNullOrWhiteSpace(app.BundleId) && !IsBlockedBundleId(app.BundleId))
            .DistinctBy(app => app.BundleId, StringComparer.OrdinalIgnoreCase)
            .OrderBy(app => app.AppName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public async Task<JsonElement> InvokeRpcAsync(string method, object? @params, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Computer Use 仅支持 macOS。");

        await _rpcGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var proc = EnsureRunningProcessLocked();
            var id = Interlocked.Increment(ref _nextRpcId);
            var payload = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = @params ?? new { },
            });

            await proc.StandardInput.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false)
                    ?? throw new IOException("DougongComputerUse.app 进程已意外退出。");
                var trimmed = line.Trim();
                if (!trimmed.StartsWith('{')) continue;

                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var respId) && respId != id)
                    continue;

                if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null)
                {
                    var msg = errEl.TryGetProperty("message", out var m) ? m.GetString() : errEl.GetRawText();
                    throw new InvalidOperationException(msg ?? "Computer Use RPC 错误。");
                }
                if (root.TryGetProperty("result", out var resEl))
                    return resEl.Clone();
                return JsonDocument.Parse("{\"ok\":true}").RootElement.Clone();
            }
        }
        catch
        {
            KillProcessLocked();
            throw;
        }
        finally
        {
            _rpcGate.Release();
        }
    }

    public static (string BundlePath, string? ExecutablePath, string? Error) EnsureHelperAppBuilt()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var bundlePath = Path.Combine(home, ".dougong-desktop", "native", "DougongComputerUse.app");
        var execPath = Path.Combine(bundlePath, "Contents", "MacOS", "DougongComputerUse");
        if (!OperatingSystem.IsMacOS())
            return (bundlePath, null, "仅支持 macOS。");

        var swiftSource = VoiceInputService.FindNativeSwiftSource("cua-macos", "main.swift");
        if (swiftSource is null)
            return File.Exists(execPath) ? (bundlePath, execPath, null) : (bundlePath, null, "未找到 native/cua-macos/main.swift。");

        var hashPath = Path.Combine(bundlePath, "Contents", "source.sha256");
        var srcHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(swiftSource))).ToLowerInvariant();
        if (File.Exists(execPath) && File.Exists(hashPath)
            && string.Equals(File.ReadAllText(hashPath).Trim(), srcHash, StringComparison.OrdinalIgnoreCase))
        {
            return (bundlePath, execPath, null);
        }

        try
        {
            Directory.CreateDirectory(Path.Combine(bundlePath, "Contents", "MacOS"));
            var plistPath = Path.Combine(bundlePath, "Contents", "Info.plist");
            File.WriteAllText(plistPath, """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                  <key>CFBundleIdentifier</key>
                  <string>ai.dougong.desktop.computer-use</string>
                  <key>CFBundleName</key>
                  <string>Dougong Computer Use</string>
                  <key>CFBundleExecutable</key>
                  <string>DougongComputerUse</string>
                  <key>CFBundleVersion</key>
                  <string>1.0.0</string>
                  <key>CFBundlePackageType</key>
                  <string>APPL</string>
                  <key>LSUIElement</key>
                  <true/>
                </dict>
                </plist>
                """, Utf8NoBom);

            var psi = new ProcessStartInfo("/usr/bin/swiftc")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-O");
            psi.ArgumentList.Add(swiftSource);
            foreach (var fw in new[] { "Foundation", "AppKit", "ApplicationServices", "CoreGraphics", "ImageIO" })
            {
                psi.ArgumentList.Add("-framework");
                psi.ArgumentList.Add(fw);
            }
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(execPath);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法调用 /usr/bin/swiftc。");
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(35_000);
            if (proc.ExitCode != 0 || !File.Exists(execPath))
                return (bundlePath, null, $"编译 DougongComputerUse.app 失败：{stderr.Trim()}");

            // 临时本地签名，确保 macOS TCC 权限稳定绑定到 Bundle ID
            var signPsi = new ProcessStartInfo("/usr/bin/codesign")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            signPsi.ArgumentList.Add("--force");
            signPsi.ArgumentList.Add("--deep");
            signPsi.ArgumentList.Add("--sign");
            signPsi.ArgumentList.Add("-");
            signPsi.ArgumentList.Add(bundlePath);
            using (var signProc = Process.Start(signPsi))
                signProc?.WaitForExit(15_000);

            File.WriteAllText(hashPath, srcHash, Utf8NoBom);
            return (bundlePath, execPath, null);
        }
        catch (Exception ex)
        {
            return (bundlePath, File.Exists(execPath) ? execPath : null, ex.Message);
        }
    }

    private Process EnsureRunningProcessLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_helperProcess is { HasExited: false }) return _helperProcess;

        KillProcessLocked();
        var (_, execPath, err) = EnsureHelperAppBuilt();
        if (execPath is null)
            throw new InvalidOperationException(err ?? "无法启动 DougongComputerUse.app。");

        var psi = new ProcessStartInfo(execPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        _helperProcess = Process.Start(psi)
            ?? throw new InvalidOperationException("启动 DougongComputerUse 进程失败。");
        return _helperProcess;
    }

    private void KillProcessLocked()
    {
        try
        {
            if (_helperProcess is { HasExited: false } p)
                p.Kill(entireProcessTree: true);
        }
        catch { }
        try { _helperProcess?.Dispose(); } catch { }
        _helperProcess = null;
    }

    private void LoadPersistentAuthorizations()
    {
        try
        {
            if (!File.Exists(_authStorePath)) return;
            var json = File.ReadAllText(_authStorePath, Utf8NoBom);
            var list = JsonSerializer.Deserialize<List<CuaAppAuthorizationInfo>>(json, DesktopProtocol.Json);
            if (list is null) return;
            lock (_authSync)
            {
                foreach (var item in list)
                {
                    if (!string.IsNullOrWhiteSpace(item.BundleId) && !IsBlockedBundleId(item.BundleId))
                        _persistentAuths[item.BundleId] = item;
                }
            }
        }
        catch { }
    }

    private void SavePersistentAuthorizationsLocked(Dictionary<string, CuaAppAuthorizationInfo> updated)
    {
        var temp = _authStorePath + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_authStorePath)!);
            var json = JsonSerializer.Serialize(updated.Values.ToArray(),
                new JsonSerializerOptions(DesktopProtocol.Json) { WriteIndented = true });
            File.WriteAllText(temp, json, Utf8NoBom);
            File.Move(temp, _authStorePath, overwrite: true);
            _persistentAuths = updated;
        }
        finally { File.Delete(temp); }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        KillProcessLocked();
        _rpcGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
