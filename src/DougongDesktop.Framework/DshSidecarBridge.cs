using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>Sidecar 中 DSH 插件注册的一个工具描述符。</summary>
public sealed record DshSidecarToolDescriptor(
    string Name,
    string Description,
    JsonElement InputSchema,
    string BundleName);

/// <summary>Sidecar 中 DSH 插件注册的一个 Skill 描述符。</summary>
public sealed record DshSidecarSkillDescriptor(
    string Name,
    string Description,
    string Provider,
    string BundleName,
    bool UserInvocable,
    bool ModelInvocable);

/// <summary>Sidecar 中 DSH 插件注册的一个斜杠命令描述符。</summary>
public sealed record DshSidecarCommandDescriptor(
    string Name,
    string Description,
    string BundleName);

/// <summary>
/// L2 Node Cordis Sidecar 进程管理器与双向 NDJSON 桥接层：
/// 按需惰性启动 <c>dsh-sidecar/index.mjs</c>，加载已启用的 DSH Bundle，
/// 把 <c>ctx.tools</c> / <c>ctx.skills</c> / <c>ctx.systemPrompt</c> / <c>ctx.commands</c> 实时投影给
/// <c>SessionComposer</c> 与 <c>DshPluginManager</c>，并把反向 <c>ctx.fs</c> / <c>ctx.shell</c> 调用收口到宿主安全边界。
/// 零 Dougong SDK 依赖，支持崩溃隔离与热重载。
/// </summary>
public sealed class DshSidecarBridge : IAsyncDisposable
{
    private static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly DshPluginManager _pluginManager;
    private readonly string _sidecarScriptPath;
    private readonly string _workspace;
    private readonly Func<string, string, int, CancellationToken, Task<object>>? _shellHandler;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new(StringComparer.Ordinal);

    private Process? _process;
    private Task? _readLoop;
    private long _reqSeq;
    private bool _disposed;
    private string? _lastBundleTargetSignature;

    private volatile IReadOnlyList<DshSidecarToolDescriptor> _tools = [];
    private volatile IReadOnlyList<DshSidecarSkillDescriptor> _skills = [];
    private volatile IReadOnlyList<DshSidecarCommandDescriptor> _commands = [];

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Sidecar 本地环回 Web Client 宿主页基址（如 <c>http://127.0.0.1:59211</c>），供桌面端 WebView 直接渲染插件自带 <c>lib/client.js</c>。</summary>
    public string? ClientHostUrl { get; private set; }

    public DshSidecarBridge(
        DshPluginManager pluginManager,
        string workspace,
        string? sidecarScriptPath = null,
        Func<string, string, int, CancellationToken, Task<object>>? shellHandler = null)
    {
        _pluginManager = pluginManager;
        _workspace = string.IsNullOrWhiteSpace(workspace) ? Environment.CurrentDirectory : Path.GetFullPath(workspace);
        _sidecarScriptPath = ResolveSidecarScriptPath(sidecarScriptPath);
        _shellHandler = shellHandler;
    }

    public static string ResolveSidecarScriptPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath);

        var candidate = Path.Combine(AppContext.BaseDirectory, "dsh-sidecar", "index.mjs");
        if (File.Exists(candidate)) return candidate;

        // 开发/测试模式下从仓库源码树回退查找
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var srcCandidate = Path.Combine(dir.FullName, "src", "DougongDesktop.AgentHost", "dsh-sidecar", "index.mjs");
            if (File.Exists(srcCandidate)) return srcCandidate;
            dir = dir.Parent;
        }

        return candidate;
    }

    public IReadOnlyList<DshSidecarToolDescriptor> GetRegisteredTools() => _tools;
    public IReadOnlyList<DshSidecarSkillDescriptor> GetRegisteredSkills() => _skills;
    public IReadOnlyList<DshSidecarCommandDescriptor> GetRegisteredCommands() => _commands;

    /// <summary>
    /// 按当前已启用的 DSH Bundle 清单启动或热重载 Sidecar。
    /// 若没有任何启用的 Bundle，则保持待机（零额外进程与内存开销）并清空已注册表。
    /// 当 <paramref name="restartProcess"/> 为 true，或检测到任意 Bundle 的符号链接真实目录/版本已变化（如 pnpm 升级替换 `.pnpm/pkg@old`）时，
    /// 会主动重启 Node Sidecar 进程以彻底清除 V8 ESM 图与 Node 内部 realpath 缓存，避免升级后报 ENOENT。
    /// </summary>
    public async Task ReloadAsync(CancellationToken ct = default, bool restartProcess = false)
    {
        if (_disposed) return;

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var targets = _pluginManager.GetEnabledBundleLoadTargets();
            if (targets.Count == 0)
            {
                _tools = [];
                _skills = [];
                _commands = [];
                ClientHostUrl = null;
                _lastBundleTargetSignature = null;
                await StopProcessLockedAsync().ConfigureAwait(false);
                _pluginManager.UpdateRuntimeState("idle", null, new Dictionary<string, DshBundleRuntimeOverlay>(), null);
                return;
            }

            if (!File.Exists(_sidecarScriptPath))
            {
                var err = $"找不到 DSH Sidecar 脚本：{_sidecarScriptPath}";
                _pluginManager.UpdateRuntimeState("error", err);
                return;
            }

            var resolvedTargets = targets
                .Select(t => (
                    t.Name,
                    PackageDir: ResolveCanonicalPath(t.PackageDir),
                    PatchPath: ResolveCanonicalPath(t.PatchPath)))
                .ToArray();
            var targetSignature = ComputeTargetSignature(resolvedTargets);
            var mustRestart = restartProcess
                || (_lastBundleTargetSignature is not null
                    && !string.Equals(_lastBundleTargetSignature, targetSignature, StringComparison.Ordinal));
            if (mustRestart && _process is { HasExited: false })
            {
                await StopProcessLockedAsync().ConfigureAwait(false);
            }

            _pluginManager.UpdateRuntimeState("starting", null);
            var started = await EnsureProcessStartedLockedAsync().ConfigureAwait(false);
            if (!started) return;

            var profileParent = Path.GetDirectoryName(_pluginManager.ProfileDirectory) ?? _pluginManager.ProfileDirectory;
            var payload = new
            {
                profileDir = _pluginManager.ProfileDirectory,
                sessionsDir = Path.Combine(profileParent, "sessions"),
                workspace = _workspace,
                bundles = resolvedTargets.Select(t => new
                {
                    name = t.Name,
                    packageDir = t.PackageDir,
                    patchPath = t.PatchPath,
                }),
            };

            var res = await SendRequestAsync("host/reload", payload, TimeSpan.FromSeconds(30), ct)
                .ConfigureAwait(false);
            ApplyReloadResult(res);
            ClientHostUrl = res.TryGetProperty("clientHostUrl", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()
                : null;
            _lastBundleTargetSignature = targetSignature;
            _pluginManager.UpdateRuntimeState("running", null, BuildOverlaysFromResult(res), ClientHostUrl);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[dsh-sidecar] 重载失败：{ex.Message}");
            _pluginManager.UpdateRuntimeState("error", ex.Message);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>调用 Sidecar 中由 DSH 插件通过 ctx.connection.fetch.register 注册的 HTTP 路由。</summary>
    public async Task<JsonElement> InvokeRouteAsync(
        string routePath,
        object? body = null,
        string method = "POST",
        CancellationToken ct = default)
    {
        if (!IsRunning)
            await ReloadAsync(ct).ConfigureAwait(false);
        if (!IsRunning)
            return JsonSerializer.SerializeToElement(new { status = 503, ok = false, body = new { ok = false, error = "DSH Sidecar 未运行" } });

        return await SendRequestAsync("route/invoke", new
        {
            path = routePath,
            method,
            body = body ?? new { },
        }, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
    }

    /// <summary>执行 Sidecar 中注册的 DSH 工具，并透传取消信号（tool/cancel → AbortController）。</summary>
    public async Task<JsonElement> ExecuteToolAsync(
        string toolName,
        JsonElement arguments,
        string sessionId,
        string workspace,
        CancellationToken ct = default)
    {
        if (!IsRunning)
            await ReloadAsync(ct).ConfigureAwait(false);

        if (!IsRunning)
            return JsonSerializer.SerializeToElement(new { error = "DSH 插件 Sidecar 未运行，无法执行工具。" });

        var callId = $"call-{Guid.NewGuid():N}";
        using var cancelReg = ct.Register(() =>
        {
            _ = SendFireAndForgetAsync("tool/cancel", new { callId });
        });

        try
        {
            var res = await SendRequestAsync("tool/execute", new
            {
                callId,
                toolName,
                arguments,
                sessionId,
                workspace,
            }, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);

            return res.TryGetProperty("output", out var outEl) ? outEl.Clone() : res.Clone();
        }
        catch (OperationCanceledException)
        {
            return JsonSerializer.SerializeToElement(new { error = "工具调用已取消。" });
        }
        catch (Exception ex)
        {
            return JsonSerializer.SerializeToElement(new { error = $"DSH 插件工具执行失败：{ex.Message}" });
        }
    }

    /// <summary>读取 Sidecar 中 DSH Skill Provider 提供的 Skill 正文。</summary>
    public async Task<string?> ReadSkillContentAsync(string name, string? provider = null, CancellationToken ct = default)
    {
        if (!IsRunning) return null;
        try
        {
            var res = await SendRequestAsync("skill/read", new { name, provider }, TimeSpan.FromSeconds(15), ct)
                .ConfigureAwait(false);
            return res.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>向 Sidecar 收集所有已注册的 <c>ctx.systemPrompt</c> 动态提示词段落。</summary>
    public async Task<IReadOnlyList<string>> AssembleSystemPromptsAsync(
        string sessionId, string workspace, CancellationToken ct = default)
    {
        if (!IsRunning) return [];
        try
        {
            var res = await SendRequestAsync("prompt/assemble", new { sessionId, workspace }, TimeSpan.FromSeconds(10), ct)
                .ConfigureAwait(false);
            if (res.TryGetProperty("sections", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                return arr.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                    .Select(e => e.GetString()!)
                    .ToArray();
            }
            return [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>供崩溃恢复测试主动终止子进程，验证宿主不崩且自动恢复。</summary>
    public void KillSidecarForTest()
    {
        try { _process?.Kill(entireProcessTree: true); } catch { }
    }

    // ── 进程管理与双向 NDJSON 帧分发 ────────────────────────────

    private Task<bool> EnsureProcessStartedLockedAsync()
    {
        if (_process is { HasExited: false })
            return Task.FromResult(true);

        var psi = new ProcessStartInfo
        {
            FileName = DshPluginManager.ResolveNodeCommand(),
            WorkingDirectory = _pluginManager.ProfileDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        psi.ArgumentList.Add(_sidecarScriptPath);

        try
        {
            var proc = Process.Start(psi);
            if (proc is null)
            {
                _pluginManager.UpdateRuntimeState("error", "无法启动 Node Sidecar 进程。");
                return Task.FromResult(false);
            }
            _process = proc;
            _readLoop = Task.Run(() => ReadStdoutLoopAsync(proc));
            _ = Task.Run(() => DrainStderrAsync(proc));
            return Task.FromResult(true);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            _pluginManager.UpdateRuntimeState(
                "error",
                "未检测到本机 Node.js（需要 Node 20+），请安装 Node 或配置 DOUGONG_NODE_PATH。");
            return Task.FromResult(false);
        }
    }

    private async Task ReadStdoutLoopAsync(Process proc)
    {
        try
        {
            while (!proc.HasExited)
            {
                var line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch { continue; }

                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("event", out var evtEl) && evtEl.ValueKind == JsonValueKind.String)
                    {
                        if (evtEl.GetString() == "host/log")
                        {
                            var lvl = root.TryGetProperty("level", out var l) ? l.GetString() : "info";
                            var plg = root.TryGetProperty("plugin", out var p) ? p.GetString() : "dsh";
                            var msg = root.TryGetProperty("message", out var m) ? m.GetString() : "";
                            Console.Error.WriteLine($"[dsh-sidecar:{lvl}:{plg}] {msg}");
                        }
                        continue;
                    }

                    if (root.TryGetProperty("reverse", out var revEl) && revEl.ValueKind == JsonValueKind.True)
                    {
                        var revId = root.TryGetProperty("id", out var rid) ? rid.GetString() ?? "" : "";
                        var method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() ?? "" : "";
                        var pClone = root.TryGetProperty("params", out var pEl) ? pEl.Clone() : default;
                        _ = Task.Run(() => HandleReverseRpcAsync(revId, method, pClone));
                        continue;
                    }

                    if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    {
                        var id = idEl.GetString()!;
                        if (_pending.TryRemove(id, out var tcs))
                        {
                            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
                                tcs.TrySetException(new InvalidOperationException(errEl.GetString()));
                            else if (root.TryGetProperty("result", out var resEl))
                                tcs.TrySetResult(resEl.Clone());
                            else
                                tcs.TrySetResult(JsonSerializer.SerializeToElement(new { }));
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[dsh-sidecar] 读循环异常退出：{ex.Message}");
        }
        finally
        {
            // 进程退出：所有挂起调用立即失败，绝不永久悬挂
            foreach (var key in _pending.Keys.ToArray())
            {
                if (_pending.TryRemove(key, out var tcs))
                    tcs.TrySetException(new IOException("DSH Sidecar 进程已退出。"));
            }
            if (!_disposed && ReferenceEquals(_process, proc))
            {
                _pluginManager.UpdateRuntimeState("error", "DSH Sidecar 意外退出，下次调用或重载将自动恢复。");
            }
        }
    }

    private static async Task DrainStderrAsync(Process proc)
    {
        try
        {
            while (!proc.HasExited)
            {
                var line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                Console.Error.WriteLine($"[dsh-sidecar:stderr] {line}");
            }
        }
        catch { }
    }

    /// <summary>处理 Sidecar 发来的反向宿主委托（ctx.fs / ctx.shell），严格守住工作区与权限边界。</summary>
    private async Task HandleReverseRpcAsync(string id, string method, JsonElement parameters)
    {
        try
        {
            object? result;
            if (method == "host/fs-request")
            {
                result = await HandleReverseFsAsync(parameters).ConfigureAwait(false);
            }
            else if (method == "host/shell-request")
            {
                var command = parameters.TryGetProperty("command", out var c) ? c.GetString() ?? "" : "";
                var cwd = parameters.TryGetProperty("cwd", out var d) ? d.GetString() ?? _workspace : _workspace;
                var timeoutMs = parameters.TryGetProperty("timeoutMs", out var t) && t.TryGetInt32(out var ms) ? ms : 30_000;
                if (_shellHandler is null)
                    throw new InvalidOperationException("当前宿主未授予 DSH 插件执行 Shell 命令的权限。");
                result = await _shellHandler(command, cwd, timeoutMs, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidOperationException($"不支持的反向 RPC：{method}");
            }

            await WriteFrameAsync(new { id, reverseResponse = true, result }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteFrameAsync(new { id, reverseResponse = true, error = ex.Message }).ConfigureAwait(false);
        }
    }

    private async Task<object> HandleReverseFsAsync(JsonElement p)
    {
        var op = p.TryGetProperty("op", out var opEl) ? opEl.GetString() ?? "" : "";
        var rel = p.TryGetProperty("path", out var pathEl) ? pathEl.GetString() ?? "" : "";
        var ws = p.TryGetProperty("workspace", out var wsEl) && !string.IsNullOrWhiteSpace(wsEl.GetString())
            ? wsEl.GetString()!
            : _workspace;

        var root = Path.GetFullPath(ws);
        var target = string.IsNullOrWhiteSpace(rel) ? root : Path.GetFullPath(Path.Combine(root, rel));
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                     || target.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase);
        if (!inside)
            throw new UnauthorizedAccessException($"拒绝访问工作区之外的路径：'{rel}'");

        return op switch
        {
            "read" => await File.ReadAllTextAsync(target, Encoding.UTF8).ConfigureAwait(false),
            "write" => await WriteFileWithinWorkspaceAsync(target, p.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "").ConfigureAwait(false),
            "list" => Directory.GetFileSystemEntries(target).Select(Path.GetFileName).ToArray(),
            _ => throw new InvalidOperationException($"不支持的文件操作：{op}"),
        };
    }

    private static async Task<object> WriteFileWithinWorkspaceAsync(string target, string content)
    {
        var parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        await File.WriteAllTextAsync(target, content, Encoding.UTF8).ConfigureAwait(false);
        return new { ok = true };
    }

    private async Task<JsonElement> SendRequestAsync(string method, object payload, TimeSpan timeout, CancellationToken ct)
    {
        var id = $"req-{Interlocked.Increment(ref _reqSeq)}";
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            await WriteFrameAsync(new { id, method, @params = payload }).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendFireAndForgetAsync(string method, object payload)
    {
        try
        {
            var id = $"ff-{Interlocked.Increment(ref _reqSeq)}";
            await WriteFrameAsync(new { id, method, @params = payload }).ConfigureAwait(false);
        }
        catch { }
    }

    private async Task WriteFrameAsync(object frame)
    {
        var proc = _process;
        if (proc is null || proc.HasExited)
            throw new IOException("DSH Sidecar 进程未运行。");

        var line = JsonSerializer.Serialize(frame, WireJson);
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await proc.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void ApplyReloadResult(JsonElement res)
    {
        var tools = new List<DshSidecarToolDescriptor>();
        if (res.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in toolsEl.EnumerateArray())
            {
                var name = t.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var desc = t.TryGetProperty("description", out var d) ? d.GetString() ?? name : name;
                var schema = t.TryGetProperty("inputSchema", out var s) && s.ValueKind == JsonValueKind.Object
                    ? s.Clone()
                    : JsonSerializer.SerializeToElement(new { type = "object", properties = new { } });
                var bundle = t.TryGetProperty("bundle", out var b) ? b.GetString() ?? "" : "";
                tools.Add(new DshSidecarToolDescriptor(name, desc, schema, bundle));
            }
        }
        _tools = tools;

        var skills = new List<DshSidecarSkillDescriptor>();
        if (res.TryGetProperty("skills", out var skillsEl) && skillsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in skillsEl.EnumerateArray())
            {
                var name = s.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var desc = s.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                var provider = s.TryGetProperty("provider", out var p) ? p.GetString() ?? "" : "";
                var bundle = s.TryGetProperty("bundle", out var b) ? b.GetString() ?? "" : "";
                var userInv = !s.TryGetProperty("userInvocable", out var u) || u.ValueKind != JsonValueKind.False;
                var modelInv = !s.TryGetProperty("modelInvocable", out var m) || m.ValueKind != JsonValueKind.False;
                skills.Add(new DshSidecarSkillDescriptor(name, desc, provider, bundle, userInv, modelInv));
            }
        }
        _skills = skills;

        var commands = new List<DshSidecarCommandDescriptor>();
        if (res.TryGetProperty("commands", out var cmdsEl) && cmdsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cmdsEl.EnumerateArray())
            {
                var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var desc = c.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                var bundle = c.TryGetProperty("bundle", out var b) ? b.GetString() ?? "" : "";
                commands.Add(new DshSidecarCommandDescriptor(name, desc, bundle));
            }
        }
        _commands = commands;
    }

    private static Dictionary<string, DshBundleRuntimeOverlay> BuildOverlaysFromResult(JsonElement res)
    {
        var map = new Dictionary<string, DshBundleRuntimeOverlay>(StringComparer.Ordinal);
        if (!res.TryGetProperty("bundles", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return map;

        foreach (var b in arr.EnumerateArray())
        {
            var name = b.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var status = b.TryGetProperty("status", out var st) ? st.GetString() ?? "active" : "active";
            var err = b.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            var tc = b.TryGetProperty("toolCount", out var tEl) && tEl.TryGetInt32(out var tv) ? tv : 0;
            var sc = b.TryGetProperty("skillCount", out var sEl) && sEl.TryGetInt32(out var sv) ? sv : 0;
            var cc = b.TryGetProperty("commandCount", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 0;
            var pc = b.TryGetProperty("projectionCount", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
            var rc = b.TryGetProperty("routeCount", out var rEl) && rEl.TryGetInt32(out var rv) ? rv : 0;
            var hasClient = b.TryGetProperty("hasClientBundle", out var hcEl) && hcEl.ValueKind == JsonValueKind.True;

            var rows = new List<DshBundleRowInfo>();
            if (b.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rowsEl.EnumerateArray())
                {
                    var rid = r.TryGetProperty("rowId", out var ri) ? ri.GetString() ?? "" : "";
                    var mod = r.TryGetProperty("moduleName", out var rm) ? rm.GetString() ?? "" : "";
                    var rst = r.TryGetProperty("status", out var rs) ? rs.GetString() ?? "" : "";
                    var diag = r.TryGetProperty("diagnostic", out var rd) && rd.ValueKind == JsonValueKind.String ? rd.GetString() : null;
                    IReadOnlyList<string>? missing = null;
                    if (r.TryGetProperty("missingServices", out var ms) && ms.ValueKind == JsonValueKind.Array)
                        missing = ms.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
                    rows.Add(new DshBundleRowInfo(rid, mod, rst, Diagnostic: diag, MissingServices: missing));
                }
            }

            map[name] = new DshBundleRuntimeOverlay(status, err, tc, sc, cc, rows, pc, rc, hasClient);
        }

        return map;
    }

    private static string ResolveCanonicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        try
        {
            var full = Path.GetFullPath(path);
            if (Directory.Exists(full))
            {
                var target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                return target is not null ? Path.GetFullPath(target.FullName) : full;
            }
            if (File.Exists(full))
            {
                var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                return target is not null ? Path.GetFullPath(target.FullName) : full;
            }
            return full;
        }
        catch
        {
            return path;
        }
    }

    private static string ComputeTargetSignature(
        IReadOnlyList<(string Name, string PackageDir, string PatchPath)> targets)
    {
        var sb = new StringBuilder();
        foreach (var t in targets.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            sb.Append(t.Name).Append('|').Append(t.PackageDir).Append('|').Append(t.PatchPath);
            var pkgJson = Path.Combine(t.PackageDir, "package.json");
            try
            {
                if (File.Exists(pkgJson))
                {
                    var fi = new FileInfo(pkgJson);
                    sb.Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append(':').Append(fi.Length);
                }
            }
            catch { }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private async Task StopProcessLockedAsync()
    {
        var proc = _process;
        _process = null;
        if (proc is null) return;
        try
        {
            try { proc.StandardInput.Close(); } catch { }
            if (!proc.HasExited)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                catch { try { proc.Kill(entireProcessTree: true); } catch { } }
            }
        }
        finally
        {
            proc.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopProcessLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
        _lifecycleGate.Dispose();
        _writeGate.Dispose();
    }
}
