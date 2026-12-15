using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using DougongDesktop.App.Services;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 通用 DSH Web 客户端插件宿主视图：
/// 在 Avalonia 内直接嵌入系统原生 <see cref="NativeWebViewHost"/>（macOS <c>WKWebView</c>），
/// 加载 Sidecar 本地环回网关（<c>http://127.0.0.1:&lt;port&gt;/</c>）上运行的真实插件自带
/// <c>lib/client.js</c> React 界面，支持任意 DSH 第三方插件（如 <c>dsh-context</c>、
/// <c>dsh-image-gen</c>、<c>dsh-media-desk</c> 等），并与宿主实时同步会话、明暗主题与内嵌配置页高度。
/// </summary>
public sealed class DshPluginWebView : UserControl, IDisposable
{
    private static readonly HttpClient HeightProbeHttp = new() { Timeout = TimeSpan.FromSeconds(2) };

    private readonly NativeWebViewHost _webView = new();
    private DispatcherTimer? _heightPollTimer;
    private bool _heightPollInFlight;
    private string? _clientHostUrl;
    private string? _bundleName;
    private string? _slotName;
    private string? _slotId;
    private string? _sessionId;
    private string? _loadedUrl;
    private string? _loadedBundleKey;
    private bool _disposed;

    /// <summary>是否根据前端宿主上报的 <c>ResizeObserver</c> 内容高度自动伸缩（用于详情页内嵌配置区 <c>plugins.bundle.config</c>）。</summary>
    public bool AutoSizeHeight { get; set; }

    public DshPluginWebView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        DshTheme.Bind(this, BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(this, SyncThemeToLiveWebView);

        _webView.HorizontalAlignment = HorizontalAlignment.Stretch;
        _webView.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(_webView, "DshPluginNativeWebView");
        _webView.AttachmentChanged += () =>
        {
            SyncHeightPolling();
            LiveAttachmentChanged?.Invoke();
        };
        AttachedToVisualTree += (_, _) => SyncHeightPolling();
        DetachedFromVisualTree += (_, _) => StopHeightPolling();

        Content = _webView;
    }

    /// <summary>当前目标插件页面的完整本地环回 URL。</summary>
    public string? CurrentUrl => _loadedUrl;

    /// <summary>原生 WebView 是否已附着且正在承载真实插件前端页面。</summary>
    public bool IsLiveAttached => _webView.IsNativeAttached && !string.IsNullOrWhiteSpace(_loadedUrl);

    /// <summary>原生 WebView 不可用时的诚实说明。</summary>
    public string? UnavailableReason => _webView.UnavailableReason;

    /// <summary>原生 WebView 附着状态变化时触发，便于父容器在原生回退与真实插件 WebView 间无缝切换。</summary>
    public event Action? LiveAttachmentChanged;

    /// <summary>
    /// 加载或无刷新更新目标 DSH 插件的指定前端槽位（例如 <c>main</c> 或 <c>conversation.view</c>/<c>context</c>）。
    /// </summary>
    public void LoadSlot(
        string? clientHostUrl,
        string bundleName,
        string slotName,
        string? slotId = null,
        string? sessionId = null)
    {
        _clientHostUrl = string.IsNullOrWhiteSpace(clientHostUrl) ? null : clientHostUrl.TrimEnd('/');
        _bundleName = bundleName;
        _slotName = slotName;
        _slotId = slotId ?? string.Empty;
        _sessionId = sessionId ?? string.Empty;

        if (string.IsNullOrWhiteSpace(_clientHostUrl) || string.IsNullOrWhiteSpace(_bundleName))
        {
            _loadedUrl = null;
            _loadedBundleKey = null;
            LiveAttachmentChanged?.Invoke();
            return;
        }

        var url = BuildTargetUrl(_clientHostUrl, _bundleName, _slotName, _slotId, _sessionId, DshTheme.IsDark);
        var bundleKey = $"{_clientHostUrl}|{_bundleName}";

        // 同一插件实例已加载且 WebView 已附着：优先无刷新更新槽位 / 会话 / 主题，避免闪烁
        if (_webView.IsNativeAttached && string.Equals(_loadedBundleKey, bundleKey, StringComparison.Ordinal))
        {
            _loadedUrl = url;
            PushLivePatch();
            LiveAttachmentChanged?.Invoke();
            return;
        }

        if (string.Equals(_loadedUrl, url, StringComparison.Ordinal))
            return;

        _loadedUrl = url;
        _loadedBundleKey = bundleKey;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            _webView.Navigate(uri);
        SyncHeightPolling();
        LiveAttachmentChanged?.Invoke();
    }

    /// <summary>仅更新当前活跃会话 Id（无需整页重载）。</summary>
    public void UpdateSessionId(string? sessionId)
    {
        var next = sessionId ?? string.Empty;
        if (string.Equals(_sessionId, next, StringComparison.Ordinal)) return;
        _sessionId = next;
        if (!string.IsNullOrWhiteSpace(_clientHostUrl) && !string.IsNullOrWhiteSpace(_bundleName) && !string.IsNullOrWhiteSpace(_slotName))
        {
            _loadedUrl = BuildTargetUrl(_clientHostUrl, _bundleName, _slotName, _slotId ?? string.Empty, _sessionId, DshTheme.IsDark);
            if (_webView.IsNativeAttached)
                PushLivePatch();
            else if (Uri.TryCreate(_loadedUrl, UriKind.Absolute, out var uri))
                _webView.Navigate(uri);
        }
    }

    public void Reload()
    {
        if (_webView.IsNativeAttached)
            _webView.Reload();
        else if (!string.IsNullOrWhiteSpace(_loadedUrl) && Uri.TryCreate(_loadedUrl, UriKind.Absolute, out var uri))
            _webView.Navigate(uri);
    }

    public bool TryOpenInSystemBrowser(out string? error)
    {
        if (string.IsNullOrWhiteSpace(_loadedUrl) || !Uri.TryCreate(_loadedUrl, UriKind.Absolute, out var uri))
        {
            error = "插件本地 Web 宿主尚未就绪。";
            return false;
        }
        return NativeWebViewHost.TryOpenInSystemBrowser(uri, out error);
    }

    public static string BuildTargetUrl(
        string clientHostUrl,
        string bundleName,
        string slotName,
        string slotId,
        string sessionId,
        bool isDark)
    {
        var query = new List<string>
        {
            $"bundle={Uri.EscapeDataString(bundleName)}",
            $"slot={Uri.EscapeDataString(slotName)}",
            $"theme={(isDark ? "dark" : "light")}",
            "lang=zh",
        };
        if (!string.IsNullOrWhiteSpace(slotId))
            query.Add($"id={Uri.EscapeDataString(slotId)}");
        if (!string.IsNullOrWhiteSpace(sessionId))
            query.Add($"sessionId={Uri.EscapeDataString(sessionId)}");

        return $"{clientHostUrl.TrimEnd('/')}/?{string.Join("&", query)}";
    }

    private void SyncThemeToLiveWebView()
    {
        if (_disposed || !_webView.IsNativeAttached || string.IsNullOrWhiteSpace(_loadedBundleKey))
            return;
        PushLivePatch();
    }

    private void PushLivePatch()
    {
        var payload = JsonSerializer.Serialize(new
        {
            theme = DshTheme.IsDark ? "dark" : "light",
            lang = "zh",
            slot = _slotName ?? "main",
            slotId = _slotId ?? string.Empty,
            sessionId = _sessionId ?? string.Empty,
        });
        _webView.EvaluateJavaScript($"window.__DSH_HOST_UPDATE__?.({payload});");
    }

    private void SyncHeightPolling()
    {
        if (_disposed || !AutoSizeHeight || !_webView.IsNativeAttached || string.IsNullOrWhiteSpace(_clientHostUrl) || string.IsNullOrWhiteSpace(_bundleName))
        {
            StopHeightPolling();
            return;
        }

        if (_heightPollTimer is null)
        {
            _heightPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            _heightPollTimer.Tick += (_, _) => _ = PollReportedHeightAsync();
        }
        if (!_heightPollTimer.IsEnabled)
            _heightPollTimer.Start();
    }

    private void StopHeightPolling()
    {
        _heightPollTimer?.Stop();
    }

    private async Task PollReportedHeightAsync()
    {
        if (_disposed || !AutoSizeHeight || _heightPollInFlight || !_webView.IsNativeAttached)
            return;
        var host = _clientHostUrl;
        var bundle = _bundleName;
        var slot = _slotName;
        var slotId = _slotId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(bundle) || string.IsNullOrWhiteSpace(slot))
            return;

        _heightPollInFlight = true;
        try
        {
            var probeUrl = $"{host}/__dsh_host__/slot-height?bundle={Uri.EscapeDataString(bundle)}&slot={Uri.EscapeDataString(slot)}&id={Uri.EscapeDataString(slotId)}";
            using var res = await HeightProbeHttp.GetAsync(probeUrl).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return;
            var json = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("height", out var hEl) && hEl.ValueKind == JsonValueKind.Number)
            {
                var clamped = Math.Clamp(hEl.GetDouble(), 240, 2600);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed || !AutoSizeHeight) return;
                    if (double.IsNaN(Height) || Math.Abs(Height - clamped) >= 4)
                        Height = clamped;
                });
            }
        }
        catch { }
        finally
        {
            _heightPollInFlight = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopHeightPolling();
        _webView.Dispose();
    }
}
