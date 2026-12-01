namespace DougongDesktop.Ui.Core;

/// <summary>地址栏校验与导航决策结果（P8f F5）。</summary>
public sealed record BrowserNavigateDecision(
    bool Accepted,
    Uri? NormalizedUri,
    string? Error = null);

/// <summary>快捷入口预设（用于空白态一键打开常见本地服务或文档）。</summary>
public sealed record BrowserQuickPreset(
    string Label,
    string Url,
    string Description);

/// <summary>
/// 内置浏览器的 URL 安全白名单校验器（P8f F5）。
/// </summary>
/// <remarks>
/// <b>安全边界</b>：内嵌浏览器只允许沙箱 HTTP(S) 与 <c>about:blank</c>，
/// 显式拦截 <c>file://</c>、<c>javascript:</c>、<c>data:</c>、<c>vbscript:</c> 等方案，
/// 防止对话内容或误粘贴链接触发本地文件读取或脚本注入。
/// </remarks>
public static class BrowserUrlValidator
{
    public static readonly IReadOnlyList<BrowserQuickPreset> DefaultPresets =
    [
        new("Localhost :3000", "http://localhost:3000", "常见 React / Next.js 本地开发服务"),
        new("Localhost :5173", "http://localhost:5173", "常见 Vite 前端开发服务"),
        new("TKCode.Arc 文档", "https://docs.tkcode.si", "组件与主题参考文档"),
    ];

    /// <summary>
    /// 规范化并校验用户输入或跳转的 URL。
    /// </summary>
    public static BrowserNavigateDecision ValidateAndNormalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new(false, null, "请输入要访问的网页地址（例如 http://localhost:3000 或 https://example.com）。");

        var trimmed = raw.Trim();

        // 拦截控制字符与空白（防止响应头/命令注入或无效地址）
        if (trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return new(false, null, "地址不能包含空格或控制字符。");

        if (string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
            return new(true, new Uri("about:blank"));

        // 显式带方案（如 https://、javascript:、file://）时必须严格检查白名单
        if (TryExtractExplicitScheme(trimmed, out var explicitScheme))
        {
            if (!IsAllowedScheme(explicitScheme))
            {
                return new(
                    false,
                    null,
                    $"已阻止不受支持的协议「{explicitScheme}:」——内置浏览器仅允许 http://、https:// 与 about:blank。");
            }

            return TryBuildHttpUri(trimmed);
        }

        // 未写协议时智能补全：本地回环地址默认 http://，公网域名默认 https://
        var inferredScheme = IsLocalHostInput(trimmed) ? "http" : "https";
        return TryBuildHttpUri($"{inferredScheme}://{trimmed}");
    }

    /// <summary>仅允许对真实 http/https 地址调用系统外部浏览器打开。</summary>
    public static bool CanOpenExternally(Uri? uri) =>
        uri is not null
        && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static BrowserNavigateDecision TryBuildHttpUri(string candidate)
    {
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return new(false, null, $"无法解析网址「{candidate}」，请检查主机名与端口格式。");

        if (!IsAllowedScheme(uri.Scheme))
            return new(false, null, $"已阻止不受支持的协议「{uri.Scheme}:」。");

        if (string.IsNullOrWhiteSpace(uri.Host))
            return new(false, null, "网址缺少有效的主机名。");

        // 非 localhost/IP 的裸词（不含点号）大概率是误输入的搜索词，不静默猜成公网主机
        if (!string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            && uri.HostNameType == UriHostNameType.Dns
            && !uri.Host.Contains('.'))
        {
            return new(false, null, $"「{uri.Host}」不是完整域名。请输入完整网址（如 https://{uri.Host}.com 或 http://localhost:3000）。");
        }

        return new(true, uri);
    }

    private static bool TryExtractExplicitScheme(string input, out string scheme)
    {
        scheme = string.Empty;

        // IPv6 字面量（例如 [::1]:8080）不视为 scheme
        if (input.StartsWith('[')) return false;

        var colon = input.IndexOf(':');
        if (colon <= 0) return false;

        var slash = input.IndexOf('/');
        if (slash >= 0 && slash < colon) return false;

        var prefix = input[..colon];

        // host:port（如 localhost:3000、127.0.0.1:8080、example.com:8443）不是 scheme
        var afterColon = input[(colon + 1)..];
        if (!afterColon.StartsWith("//", StringComparison.Ordinal))
        {
            var portEnd = afterColon.IndexOfAny(['/', '?', '#']);
            var portPart = portEnd >= 0 ? afterColon[..portEnd] : afterColon;
            if (portPart.Length > 0 && portPart.All(char.IsAsciiDigit))
                return false;
        }

        // RFC 3986 scheme 语法
        if (!char.IsAsciiLetter(prefix[0])) return false;
        for (var i = 1; i < prefix.Length; i++)
        {
            var c = prefix[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        scheme = prefix.ToLowerInvariant();
        return true;
    }

    private static bool IsAllowedScheme(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalHostInput(string input)
    {
        if (input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
            && (input.Length == 9 || input[9] is ':' or '/' or '?' or '#'))
        {
            return true;
        }

        if (input.StartsWith("127.", StringComparison.Ordinal)
            || input.StartsWith("0.0.0.0", StringComparison.Ordinal)
            || input.StartsWith("[::1]", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }
}

/// <summary>
/// 内置浏览器的纯导航状态机（P8f F5）：维护历史栈、前进/后退、加载态、标题与错误信息。
/// </summary>
public sealed class BrowserNavigationState
{
    private readonly List<Uri> _history = [];
    private int _index = -1;
    private bool? _engineCanGoBack;
    private bool? _engineCanGoForward;

    /// <summary>当前页面地址；未访问任何页面时为 null。</summary>
    public Uri? CurrentUri => _index >= 0 && _index < _history.Count ? _history[_index] : null;

    /// <summary>用于地址栏显示的字符串。</summary>
    public string DisplayUrl => CurrentUri?.AbsoluteUri ?? string.Empty;

    /// <summary>当前页面标题。</summary>
    public string Title { get; private set; } = string.Empty;

    /// <summary>是否正在加载。</summary>
    public bool IsLoading { get; private set; }

    /// <summary>最近一次校验或加载错误。</summary>
    public string? LastError { get; private set; }

    /// <summary>是否可后退（原生引擎报告优先，未报告时回退到本地历史栈）。</summary>
    public bool CanGoBack => _engineCanGoBack ?? (_index > 0);

    /// <summary>是否可前进（原生引擎报告优先，未报告时回退到本地历史栈）。</summary>
    public bool CanGoForward => _engineCanGoForward ?? (_index >= 0 && _index < _history.Count - 1);

    /// <summary>历史记录条数。</summary>
    public int HistoryCount => _history.Count;

    /// <summary>当前历史指针位置（无记录时为 -1）。</summary>
    public int HistoryIndex => _index;

    /// <summary>
    /// 尝试导航到指定地址；校验通过后截断前进历史并压栈。
    /// </summary>
    public BrowserNavigateDecision Navigate(string? rawUrl)
    {
        var decision = BrowserUrlValidator.ValidateAndNormalize(rawUrl);
        if (!decision.Accepted || decision.NormalizedUri is null)
        {
            LastError = decision.Error;
            return decision;
        }

        var target = decision.NormalizedUri;
        LastError = null;
        IsLoading = true;
        _engineCanGoBack = null;
        _engineCanGoForward = null;

        if (CurrentUri is null || !UriEquals(CurrentUri, target))
        {
            if (_index < _history.Count - 1)
                _history.RemoveRange(_index + 1, _history.Count - _index - 1);

            _history.Add(target);
            _index = _history.Count - 1;
        }

        return decision;
    }

    /// <summary>标记当前页面正在重新加载（保留前进/后退能力状态，不闪烁）。</summary>
    public void MarkReloading()
    {
        if (CurrentUri is null) return;
        LastError = null;
        IsLoading = true;
    }

    /// <summary>后退一步并返回目标地址；无法后退返回 null。</summary>
    public Uri? GoBack()
    {
        if (_index <= 0) return null;
        _index--;
        LastError = null;
        IsLoading = true;
        return _history[_index];
    }

    /// <summary>前进一步并返回目标地址；无法前进返回 null。</summary>
    public Uri? GoForward()
    {
        if (_index < 0 || _index >= _history.Count - 1) return null;
        _index++;
        LastError = null;
        IsLoading = true;
        return _history[_index];
    }

    /// <summary>同步来自原生 WebView 引擎的实时重定向、标题、加载态与前进/后退能力。</summary>
    public void SyncFromEngine(
        string? actualUrl,
        string? title,
        bool isLoading,
        bool? canGoBack = null,
        bool? canGoForward = null)
    {
        IsLoading = isLoading;
        if (!string.IsNullOrWhiteSpace(title))
            Title = title.Trim();

        _engineCanGoBack = canGoBack;
        _engineCanGoForward = canGoForward;

        if (!string.IsNullOrWhiteSpace(actualUrl)
            && Uri.TryCreate(actualUrl.Trim(), UriKind.Absolute, out var uri))
        {
            if (CurrentUri is null || !UriEquals(CurrentUri, uri))
            {
                if (_index < _history.Count - 1)
                    _history.RemoveRange(_index + 1, _history.Count - _index - 1);
                _history.Add(uri);
                _index = _history.Count - 1;
            }
        }
    }

    /// <summary>标记页面加载完成。</summary>
    public void MarkLoadCompleted(string? title = null)
    {
        IsLoading = false;
        LastError = null;
        if (!string.IsNullOrWhiteSpace(title))
            Title = title.Trim();
    }

    /// <summary>标记页面加载失败并保留当前历史位置。</summary>
    public void MarkLoadFailed(string error)
    {
        IsLoading = false;
        LastError = error;
    }

    /// <summary>标记停止加载。</summary>
    public void MarkStopped()
    {
        IsLoading = false;
    }

    private static bool UriEquals(Uri a, Uri b) =>
        string.Equals(a.AbsoluteUri, b.AbsoluteUri, StringComparison.Ordinal);
}
