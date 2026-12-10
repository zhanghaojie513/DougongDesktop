using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.App.Services;

/// <summary>当前平台原生 WebView 内核探测结果（P8f F5）。</summary>
public sealed record BrowserEngineProbe(
    bool IsSupported,
    string EngineName,
    string Detail);

/// <summary>从原生 WebView 实例读取的实时导航快照。</summary>
public sealed record BrowserEngineSnapshot(
    string? Url,
    string? Title,
    bool IsLoading,
    bool CanGoBack,
    bool CanGoForward);

/// <summary>
/// 内置浏览器底层内核抽象（与 <see cref="IPtySession"/> 同构，便于跨平台适配与无头测试注入）。
/// </summary>
public interface IBrowserEngineAdapter : IDisposable
{
    /// <summary>内核名称（如 <c>WKWebView (macOS)</c>、<c>WebView2 (Windows)</c>、<c>WebKitGTK (Linux)</c>）。</summary>
    string EngineName { get; }

    /// <summary>原生 WebView 句柄是否已创建并附着到窗口。</summary>
    bool IsNativeAttached { get; }

    /// <summary>当前不可附着原生视图时的诚实原因说明；就绪时为 null。</summary>
    string? UnavailableReason { get; }

    /// <summary>原生视图附着或状态变化时通知上层面板。</summary>
    event Action? AttachmentChanged;

    void Navigate(Uri uri);
    void GoBack();
    void GoForward();
    void Reload();
    void StopLoading();
    BrowserEngineSnapshot? ReadSnapshot();
}

/// <summary>
/// 基于 Avalonia <see cref="NativeControlHost"/> 的跨平台原生 WebView 宿主（P8f F5）。
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><b>macOS</b>：直接通过 Objective-C runtime 桥接系统内置 <c>WebKit.framework</c> 的
///   <c>WKWebView</c>，零第三方包依赖，随系统 Safari 引擎自动更新，原生支持 HiDPI 与 localhost 调试；</item>
///   <item><b>Windows / Linux</b>：动态探测 <c>WebView2Loader.dll</c> / <c>libwebkit2gtk</c> 运行时，
///   在 Avalonia 12 无第三方 WebView 包装器可用时诚实上报运行时状态并提供系统浏览器外开入口；</item>
///   <item><b>无头测试环境</b>：不会因缺少 Cocoa/Win32 顶层窗口而崩溃，同时支持通过
///   <see cref="ProbePlatformEngine"/> 实测本机原生 WebKit 符号绑定。</item>
/// </list>
/// </remarks>
public sealed class NativeWebViewHost : NativeControlHost, IBrowserEngineAdapter
{
    private nint _wkWebView;
    private Uri? _pendingUri;
    private bool _disposed;
    private readonly BrowserEngineProbe _probe;

    public NativeWebViewHost()
    {
        _probe = ProbePlatformEngine();
        if (!_probe.IsSupported)
            UnavailableReason = _probe.Detail;
    }

    public string EngineName => _probe.EngineName;

    public bool IsNativeAttached => _wkWebView != nint.Zero;

    public string? UnavailableReason { get; private set; }

    public event Action? AttachmentChanged;

    /// <summary>探测当前操作系统上的原生 WebView 内核可用性（不创建窗口，无头测试也可安全调用）。</summary>
    public static BrowserEngineProbe ProbePlatformEngine()
    {
        if (OperatingSystem.IsMacOS())
            return MacWkWebViewInterop.Probe();

        if (OperatingSystem.IsWindows())
        {
            if (NativeLibrary.TryLoad("WebView2Loader.dll", out var handle))
            {
                NativeLibrary.Free(handle);
                return new(false, "WebView2 (Windows)",
                    "已检测到 WebView2Loader.dll，当前构建尚未启用 Win32 COM 宿主桥接，可通过右上角「外部打开」在系统浏览器查看。");
            }

            return new(false, "WebView2 (Windows)",
                "未检测到 WebView2 运行时（WebView2Loader.dll）。可安装 Microsoft Edge WebView2 Runtime 或点击「外部打开」。");
        }

        if (OperatingSystem.IsLinux())
        {
            foreach (var lib in new[] { "libwebkit2gtk-4.1.so.0", "libwebkit2gtk-4.0.so.37" })
            {
                if (NativeLibrary.TryLoad(lib, out var handle))
                {
                    NativeLibrary.Free(handle);
                    return new(false, $"WebKitGTK ({lib})",
                        $"已检测到 {lib}，当前构建尚未启用 X11/GTK 宿主桥接，可点击「外部打开」在系统浏览器查看。");
                }
            }

            return new(false, "WebKitGTK (Linux)",
                "未检测到 libwebkit2gtk-4.1 / 4.0 运行时库，可安装 webkit2gtk 或点击「外部打开」。");
        }

        return new(false, "未支持平台", "当前操作系统未提供原生 WebView 适配。");
    }

    /// <summary>在系统默认浏览器中安全打开受白名单保护的 HTTP(S) 地址。</summary>
    public static bool TryOpenInSystemBrowser(Uri? uri, out string? error)
    {
        if (!BrowserUrlValidator.CanOpenExternally(uri))
        {
            error = "仅允许在系统浏览器打开 http:// 或 https:// 地址。";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri!.AbsoluteUri)
            {
                UseShellExecute = true,
            });
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"无法拉起系统浏览器：{ex.Message}";
            return false;
        }
    }

    public void Navigate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        _pendingUri = uri;

        if (_disposed || _wkWebView == nint.Zero) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.LoadUrl(_wkWebView, uri.AbsoluteUri);
    }

    public void GoBack()
    {
        if (_disposed || _wkWebView == nint.Zero) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.GoBack(_wkWebView);
    }

    public void GoForward()
    {
        if (_disposed || _wkWebView == nint.Zero) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.GoForward(_wkWebView);
    }

    public void Reload()
    {
        if (_disposed || _wkWebView == nint.Zero) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.Reload(_wkWebView);
    }

    public void StopLoading()
    {
        if (_disposed || _wkWebView == nint.Zero) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.StopLoading(_wkWebView);
    }

    /// <summary>在已附着的原生 WebView 中异步执行一段 JavaScript（用于无刷新同步会话与主题）。</summary>
    public void EvaluateJavaScript(string script)
    {
        if (_disposed || _wkWebView == nint.Zero || string.IsNullOrWhiteSpace(script)) return;
        if (OperatingSystem.IsMacOS())
            MacWkWebViewInterop.EvaluateJavaScript(_wkWebView, script);
    }

    public BrowserEngineSnapshot? ReadSnapshot()
    {
        if (_disposed || _wkWebView == nint.Zero) return null;
        if (OperatingSystem.IsMacOS())
            return MacWkWebViewInterop.ReadSnapshot(_wkWebView);
        return null;
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (OperatingSystem.IsMacOS()
            && string.Equals(parent.HandleDescriptor, "NSView", StringComparison.OrdinalIgnoreCase)
            && _probe.IsSupported)
        {
            try
            {
                var view = MacWkWebViewInterop.CreateWebView();
                if (view != nint.Zero)
                {
                    _wkWebView = view;
                    UnavailableReason = null;
                    if (_pendingUri is not null)
                        MacWkWebViewInterop.LoadUrl(_wkWebView, _pendingUri.AbsoluteUri);

                    AttachmentChanged?.Invoke();
                    return new PlatformHandle(_wkWebView, "NSView");
                }
            }
            catch (Exception ex)
            {
                UnavailableReason = $"创建 macOS WKWebView 失败：{ex.Message}";
                AttachmentChanged?.Invoke();
            }
        }
        else if (_probe.IsSupported)
        {
            UnavailableReason = $"当前承载环境（{parent.HandleDescriptor}）未提供原生 NSView 宿主，仅保留地址栏与外部打开。";
            AttachmentChanged?.Invoke();
        }

        return base.CreateNativeControlCore(parent);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (OperatingSystem.IsMacOS() && _wkWebView != nint.Zero && control.Handle == _wkWebView)
        {
            var ptr = _wkWebView;
            _wkWebView = nint.Zero;
            try
            {
                MacWkWebViewInterop.DestroyWebView(ptr);
            }
            catch
            {
                // 销毁阶段不向 Avalonia 视觉树抛异常
            }

            AttachmentChanged?.Invoke();
            return;
        }

        base.DestroyNativeControlCore(control);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (OperatingSystem.IsMacOS() && _wkWebView != nint.Zero)
        {
            var ptr = _wkWebView;
            _wkWebView = nint.Zero;
            try { MacWkWebViewInterop.DestroyWebView(ptr); } catch { }
        }
    }

    /// <summary>
    /// macOS <c>WebKit.framework</c>（<c>WKWebView</c>）的精简 Objective-C 运行时互操作层。
    /// </summary>
    private static class MacWkWebViewInterop
    {
        private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
        private const string WebKitFramework = "/System/Library/Frameworks/WebKit.framework/WebKit";

        private static bool _frameworkLoaded;

        [StructLayout(LayoutKind.Sequential)]
        private struct CGRect
        {
            public double X;
            public double Y;
            public double Width;
            public double Height;
        }

        [DllImport(ObjCLib)]
        private static extern nint objc_getClass(string name);

        [DllImport(ObjCLib)]
        private static extern nint sel_registerName(string name);

        [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static extern nint MsgSend(nint receiver, nint selector);

        [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static extern byte MsgSendBool(nint receiver, nint selector);

        [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static extern nint MsgSendPtr(nint receiver, nint selector, nint arg1);

        [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static extern nint MsgSendPtrPtr(nint receiver, nint selector, nint arg1, nint arg2);

        [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
        private static extern nint MsgSendRectPtr(nint receiver, nint selector, CGRect rect, nint arg2);

        public static BrowserEngineProbe Probe()
        {
            try
            {
                if (!_frameworkLoaded)
                {
                    if (!NativeLibrary.TryLoad(WebKitFramework, out _))
                        return new(false, "WKWebView (macOS)", $"无法加载 {WebKitFramework}");
                    _frameworkLoaded = true;
                }

                var wkClass = objc_getClass("WKWebView");
                var cfgClass = objc_getClass("WKWebViewConfiguration");
                var nsUrlClass = objc_getClass("NSURL");
                var nsReqClass = objc_getClass("NSURLRequest");
                var nsStrClass = objc_getClass("NSString");

                if (wkClass == nint.Zero || cfgClass == nint.Zero
                    || nsUrlClass == nint.Zero || nsReqClass == nint.Zero || nsStrClass == nint.Zero)
                {
                    return new(false, "WKWebView (macOS)", "Objective-C 运行时未找到 WKWebView 或 Foundation 所需类。");
                }

                return new(true, "WKWebView (macOS)", "已就绪（系统原生 WebKit.framework）。");
            }
            catch (Exception ex)
            {
                return new(false, "WKWebView (macOS)", $"探测 macOS WebKit 失败：{ex.Message}");
            }
        }

        public static nint CreateWebView()
        {
            var probe = Probe();
            if (!probe.IsSupported) return nint.Zero;

            var selAlloc = sel_registerName("alloc");
            var selInit = sel_registerName("init");
            var selInitWithFrameConfig = sel_registerName("initWithFrame:configuration:");
            var selRelease = sel_registerName("release");

            var cfgClass = objc_getClass("WKWebViewConfiguration");
            var cfg = MsgSend(MsgSend(cfgClass, selAlloc), selInit);
            if (cfg == nint.Zero) return nint.Zero;

            try
            {
                var wkClass = objc_getClass("WKWebView");
                var allocView = MsgSend(wkClass, selAlloc);
                var frame = new CGRect { X = 0, Y = 0, Width = 320, Height = 240 };
                return MsgSendRectPtr(allocView, selInitWithFrameConfig, frame, cfg);
            }
            finally
            {
                // WKWebView 内部会 copy configuration，本地引用须释放
                MsgSend(cfg, selRelease);
            }
        }

        public static void DestroyWebView(nint wkWebView)
        {
            if (wkWebView == nint.Zero) return;
            MsgSend(wkWebView, sel_registerName("stopLoading"));
            MsgSend(wkWebView, sel_registerName("release"));
        }

        public static void LoadUrl(nint wkWebView, string url)
        {
            if (wkWebView == nint.Zero || string.IsNullOrWhiteSpace(url)) return;

            var nsStr = CreateNsString(url);
            if (nsStr == nint.Zero) return;

            var nsUrl = MsgSendPtr(objc_getClass("NSURL"), sel_registerName("URLWithString:"), nsStr);
            if (nsUrl == nint.Zero) return;

            var nsReq = MsgSendPtr(objc_getClass("NSURLRequest"), sel_registerName("requestWithURL:"), nsUrl);
            if (nsReq == nint.Zero) return;

            MsgSendPtr(wkWebView, sel_registerName("loadRequest:"), nsReq);
        }

        public static void GoBack(nint wkWebView) =>
            MsgSend(wkWebView, sel_registerName("goBack"));

        public static void GoForward(nint wkWebView) =>
            MsgSend(wkWebView, sel_registerName("goForward"));

        public static void Reload(nint wkWebView) =>
            MsgSend(wkWebView, sel_registerName("reload"));

        public static void StopLoading(nint wkWebView) =>
            MsgSend(wkWebView, sel_registerName("stopLoading"));

        public static void EvaluateJavaScript(nint wkWebView, string script)
        {
            if (wkWebView == nint.Zero || string.IsNullOrWhiteSpace(script)) return;
            var nsStr = CreateNsString(script);
            if (nsStr == nint.Zero) return;
            MsgSendPtrPtr(wkWebView, sel_registerName("evaluateJavaScript:completionHandler:"), nsStr, nint.Zero);
        }

        public static BrowserEngineSnapshot ReadSnapshot(nint wkWebView)
        {
            var isLoading = MsgSendBool(wkWebView, sel_registerName("isLoading")) != 0;
            var canGoBack = MsgSendBool(wkWebView, sel_registerName("canGoBack")) != 0;
            var canGoForward = MsgSendBool(wkWebView, sel_registerName("canGoForward")) != 0;

            string? url = null;
            var nsUrl = MsgSend(wkWebView, sel_registerName("URL"));
            if (nsUrl != nint.Zero)
            {
                var absStr = MsgSend(nsUrl, sel_registerName("absoluteString"));
                url = ReadNsString(absStr);
            }

            var title = ReadNsString(MsgSend(wkWebView, sel_registerName("title")));
            return new BrowserEngineSnapshot(url, title, isLoading, canGoBack, canGoForward);
        }

        private static nint CreateNsString(string text)
        {
            var utf8 = Encoding.UTF8.GetBytes(text + "\0");
            var handle = GCHandle.Alloc(utf8, GCHandleType.Pinned);
            try
            {
                return MsgSendPtr(
                    objc_getClass("NSString"),
                    sel_registerName("stringWithUTF8String:"),
                    handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private static string? ReadNsString(nint nsString)
        {
            if (nsString == nint.Zero) return null;
            var utf8Ptr = MsgSend(nsString, sel_registerName("UTF8String"));
            return utf8Ptr == nint.Zero ? null : Marshal.PtrToStringUTF8(utf8Ptr);
        }
    }
}
