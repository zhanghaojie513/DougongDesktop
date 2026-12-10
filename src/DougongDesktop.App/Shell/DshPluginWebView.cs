using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using DougongDesktop.App.Services;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 通用 DSH Web 客户端插件宿主视图：
/// 在 Avalonia 内直接嵌入系统原生 <see cref="NativeWebViewHost"/>（macOS <c>WKWebView</c>），
/// 加载 Sidecar 本地环回网关（<c>http://127.0.0.1:&lt;port&gt;/</c>）上运行的真实插件自带
/// <c>lib/client.js</c> React 界面，支持任意 DSH 第三方插件（如 <c>dsh-context</c>、
/// <c>dsh-media-desk</c>、<c>dsh-guizang-design</c> 等），并与宿主实时同步会话与明暗主题。
/// </summary>
public sealed class DshPluginWebView : UserControl, IDisposable
{
    private readonly NativeWebViewHost _webView = new();
    private string? _clientHostUrl;
    private string? _bundleName;
    private string? _slotName;
    private string? _slotId;
    private string? _sessionId;
    private string? _loadedUrl;
    private string? _loadedBundleKey;
    private bool _disposed;

    public DshPluginWebView()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        DshTheme.Bind(this, BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(this, SyncThemeToLiveWebView);

        _webView.HorizontalAlignment = HorizontalAlignment.Stretch;
        _webView.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(_webView, "DshPluginNativeWebView");
        _webView.AttachmentChanged += () => LiveAttachmentChanged?.Invoke();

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _webView.Dispose();
    }
}
