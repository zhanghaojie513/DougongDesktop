using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using DougongDesktop.App.Services;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcAlert = TKCode.Arc.Alert;
using ArcBadge = TKCode.Arc.Badge;
using ArcButton = TKCode.Arc.Button;
using ArcEmptyState = TKCode.Arc.EmptyState;
using ArcInput = TKCode.Arc.Input;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 右栏内置浏览器面板（P8f F5）：地址栏 + 导航控制 + 跨平台原生 WebView 宿主。
/// </summary>
/// <remarks>
/// <b>安全与诚实两条原则</b>：
/// <list type="bullet">
///   <item>所有导航先经过 <see cref="BrowserUrlValidator"/> 白名单校验，阻止 <c>file://</c> / <c>javascript:</c> / <c>data:</c>；</item>
///   <item>macOS 直接嵌入系统原生 <c>WKWebView</c>；若当前承载环境（无头测试、或缺少 WebView2/WebKitGTK 运行时）
///   未附着原生视图，则诚实展示引擎诊断并提供「在系统浏览器打开」，绝不假装页面已加载。</item>
/// </list>
/// </remarks>
public sealed class BrowserPanel : UserControl, IDisposable
{
    private readonly IBrowserEngineAdapter _adapter;
    private readonly BrowserNavigationState _navigation = new();
    private readonly DispatcherTimer _syncTimer;

    private readonly ArcButton _backButton;
    private readonly ArcButton _forwardButton;
    private readonly ArcButton _reloadButton;
    private readonly LucideIcon _reloadIcon;
    private readonly ArcInput _addressInput;
    private readonly ArcButton _goButton;
    private readonly ArcButton _openExternalButton;
    private readonly ArcAlert _alert;
    private readonly ContentControl _viewportHost = new();
    private readonly Control _landingView;
    private readonly Control? _nativeHostControl;
    private readonly Border _fallbackHost;
    private readonly ArcEmptyState _fallbackEmptyState;
    private readonly ArcBadge _engineBadge;
    private readonly TextBlock _statusText;

    private bool _disposed;

    /// <summary>用户通过外开按钮请求在系统浏览器打开指定 URL（供外部测试拦截或观察）。</summary>
    public event Action<Uri>? ExternalOpenRequested;

    /// <summary>纯导航状态机（地址历史、标题、错误与加载态）。</summary>
    public BrowserNavigationState Navigation => _navigation;

    /// <summary>底层引擎适配器（供诊断与无头检查断言）。</summary>
    public IBrowserEngineAdapter Adapter => _adapter;

    /// <summary>地址栏输入框（供无头检查驱动）。</summary>
    public ArcInput AddressInput => _addressInput;

    /// <summary>状态/告警条（供无头检查断言安全拦截与错误展示）。</summary>
    public ArcAlert StatusAlert => _alert;

    /// <summary>是否已附着原生 WebView 句柄。</summary>
    public bool IsNativeAttached => _adapter.IsNativeAttached;

    public BrowserPanel(IBrowserEngineAdapter? adapter = null)
    {
        _adapter = adapter ?? new NativeWebViewHost();
        _nativeHostControl = _adapter as Control;
        _adapter.AttachmentChanged += OnAdapterAttachmentChanged;

        _backButton = IconNavButton(LucideIconKind.ArrowLeft, "后退", GoBack);
        _forwardButton = IconNavButton(LucideIconKind.ArrowRight, "前进", GoForward);

        _reloadIcon = new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 14 };
        _reloadButton = new ArcButton
        {
            Content = _reloadIcon,
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_reloadButton, "刷新页面");
        _reloadButton.Click += (_, _) => ReloadOrStop();

        _addressInput = new ArcInput
        {
            Label = "网址",
            IsLabelVisible = false,
            Placeholder = "输入 http(s):// 地址，例如 http://localhost:3000",
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _addressInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Navigate(_addressInput.Text);
            }
        };

        _goButton = new ArcButton
        {
            Content = "前往",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _goButton.Click += (_, _) => Navigate(_addressInput.Text);

        _openExternalButton = IconNavButton(LucideIconKind.ExternalLink, "在系统浏览器打开", OpenExternally);

        _alert = new ArcAlert
        {
            IsOpen = false,
            IsDismissible = true,
            Tone = AlertTone.Warning,
            Margin = new Thickness(8, 6, 8, 0),
        };

        _landingView = BuildLandingView();

        var fallbackAction = new ArcButton
        {
            Content = "在系统浏览器打开",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        fallbackAction.Click += (_, _) => OpenExternally();

        _fallbackEmptyState = new ArcEmptyState
        {
            Title = "当前环境未附着原生 WebView",
            Description = _adapter.UnavailableReason ?? "可点击下方按钮在系统默认浏览器中打开此地址。",
            Action = fallbackAction,
            Size = ControlSize.Small,
        };
        _fallbackHost = new Border
        {
            Padding = new Thickness(16),
            Child = _fallbackEmptyState,
        };

        _engineBadge = new ArcBadge
        {
            Content = _adapter.EngineName,
            Tone = BadgeTone.Neutral,
            Size = BadgeSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _statusText = new TextBlock
        {
            Text = "就绪",
            FontSize = 11,
            Opacity = 0.7,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var toolbar = BuildToolbar();
        var statusBar = BuildStatusBar();

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            Children =
            {
                PlaceRow(toolbar, 0),
                PlaceRow(_alert, 1),
                PlaceRow(_viewportHost, 2),
                PlaceRow(statusBar, 3),
            },
        };

        Content = layout;

        _syncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _syncTimer.Tick += (_, _) => SyncFromNativeEngine();

        UpdateUiState();
    }

    /// <summary>校验并导航到指定网址（支持缺省协议智能补全与危险协议拦截）。</summary>
    public bool Navigate(string? rawUrl)
    {
        var decision = _navigation.Navigate(rawUrl);
        if (!decision.Accepted || decision.NormalizedUri is null)
        {
            _addressInput.IsInvalid = true;
            _addressInput.ErrorMessage = decision.Error;
            ShowAlert(AlertTone.Warning, "网址已拦截", decision.Error ?? "无效的网址。");
            UpdateUiState();
            return false;
        }

        _addressInput.IsInvalid = false;
        _addressInput.ErrorMessage = null;
        _addressInput.Text = decision.NormalizedUri.AbsoluteUri;
        _alert.IsOpen = false;

        _adapter.Navigate(decision.NormalizedUri);

        if (_adapter.IsNativeAttached && !_syncTimer.IsEnabled)
            _syncTimer.Start();

        UpdateUiState();
        return true;
    }

    /// <summary>后退到上一页。</summary>
    public void GoBack()
    {
        if (!_navigation.CanGoBack) return;

        if (_adapter.IsNativeAttached)
        {
            _adapter.GoBack();
            SyncFromNativeEngine();
        }
        else
        {
            var prev = _navigation.GoBack();
            if (prev is not null)
            {
                _addressInput.Text = prev.AbsoluteUri;
                _adapter.Navigate(prev);
            }
        }

        UpdateUiState();
    }

    /// <summary>前进到下一页。</summary>
    public void GoForward()
    {
        if (!_navigation.CanGoForward) return;

        if (_adapter.IsNativeAttached)
        {
            _adapter.GoForward();
            SyncFromNativeEngine();
        }
        else
        {
            var next = _navigation.GoForward();
            if (next is not null)
            {
                _addressInput.Text = next.AbsoluteUri;
                _adapter.Navigate(next);
            }
        }

        UpdateUiState();
    }

    /// <summary>正在加载时停止加载，否则重新加载当前页面。</summary>
    public void ReloadOrStop()
    {
        if (_navigation.CurrentUri is null) return;

        if (_navigation.IsLoading)
        {
            _adapter.StopLoading();
            _navigation.MarkStopped();
        }
        else
        {
            _adapter.Reload();
            _navigation.Navigate(_navigation.CurrentUri.AbsoluteUri);
        }

        UpdateUiState();
    }

    /// <summary>主动拉取一次底层原生 WebView 的 URL/标题/加载态快照并同步 UI。</summary>
    public void SyncFromNativeEngine()
    {
        if (_disposed || !_adapter.IsNativeAttached) return;

        var snap = _adapter.ReadSnapshot();
        if (snap is null) return;

        _navigation.SyncFromEngine(
            snap.Url,
            snap.Title,
            snap.IsLoading,
            snap.CanGoBack,
            snap.CanGoForward);

        // 仅在输入框未聚焦时同步重定向后的地址，不打断用户打字
        if (!_addressInput.IsFocused && !string.IsNullOrWhiteSpace(_navigation.DisplayUrl))
            _addressInput.Text = _navigation.DisplayUrl;

        UpdateUiState();
    }

    private void OpenExternally()
    {
        var uri = _navigation.CurrentUri;
        if (uri is null && !string.IsNullOrWhiteSpace(_addressInput.Text))
        {
            var check = BrowserUrlValidator.ValidateAndNormalize(_addressInput.Text);
            uri = check.NormalizedUri;
        }

        if (!BrowserUrlValidator.CanOpenExternally(uri))
        {
            ShowAlert(AlertTone.Warning, "无法在系统浏览器打开", "请先输入或访问有效的 http:// 或 https:// 地址。");
            return;
        }

        if (ExternalOpenRequested is not null)
        {
            ExternalOpenRequested.Invoke(uri!);
            return;
        }

        if (!NativeWebViewHost.TryOpenInSystemBrowser(uri, out var error))
            ShowAlert(AlertTone.Danger, "外部打开失败", error ?? "无法拉起系统浏览器。");
    }

    private void OnAdapterAttachmentChanged()
    {
        if (_disposed) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (_adapter.IsNativeAttached && _navigation.CurrentUri is not null && !_syncTimer.IsEnabled)
                _syncTimer.Start();
            else if (!_adapter.IsNativeAttached && _syncTimer.IsEnabled)
                _syncTimer.Stop();

            UpdateUiState();
        });
    }

    private void UpdateUiState()
    {
        _backButton.IsEnabled = _navigation.CanGoBack;
        _forwardButton.IsEnabled = _navigation.CanGoForward;
        _reloadButton.IsEnabled = _navigation.CurrentUri is not null;
        _openExternalButton.IsEnabled = BrowserUrlValidator.CanOpenExternally(_navigation.CurrentUri);

        _reloadIcon.Kind = _navigation.IsLoading ? LucideIconKind.X : LucideIconKind.RefreshCw;
        AutomationProperties.SetName(_reloadButton, _navigation.IsLoading ? "停止加载" : "刷新页面");

        _engineBadge.Content = _adapter.IsNativeAttached
            ? $"{_adapter.EngineName} · 已附着"
            : _adapter.EngineName;
        _engineBadge.Tone = _adapter.IsNativeAttached ? BadgeTone.Success : BadgeTone.Neutral;

        if (_navigation.CurrentUri is null)
        {
            _viewportHost.Content = _landingView;
            _statusText.Text = _adapter.UnavailableReason ?? "就绪 · 输入地址或选择下方快捷入口";
            return;
        }

        if (_nativeHostControl is not null && (_adapter.IsNativeAttached || _adapter.UnavailableReason is null))
        {
            _viewportHost.Content = _nativeHostControl;
        }
        else
        {
            _fallbackEmptyState.Title = _navigation.CurrentUri.Host;
            _fallbackEmptyState.Description =
                $"{_navigation.DisplayUrl}\n{_adapter.UnavailableReason ?? "当前宿主未附着原生 WebView，可在系统浏览器打开。"}";
            _viewportHost.Content = _fallbackHost;
        }

        var stateWord = _navigation.IsLoading ? "加载中…" : "已就绪";
        _statusText.Text = string.IsNullOrWhiteSpace(_navigation.Title)
            ? $"{stateWord} · {_navigation.DisplayUrl}"
            : $"{_navigation.Title} · {stateWord}";
    }

    private void ShowAlert(AlertTone tone, string title, string content)
    {
        _alert.Tone = tone;
        _alert.Title = title;
        _alert.Content = content;
        _alert.IsOpen = true;
    }

    private Control BuildToolbar()
    {
        var navButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _backButton,
                _forwardButton,
                _reloadButton,
            },
        };

        var trailingButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _goButton,
                _openExternalButton,
            },
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 6,
            Children =
            {
                PlaceColumn(navButtons, 0),
                PlaceColumn(_addressInput, 1),
                PlaceColumn(trailingButtons, 2),
            },
        };

        return new Border
        {
            Padding = new Thickness(8, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL1),
            Child = row,
        };
    }

    private Control BuildLandingView()
    {
        var presetButtons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        foreach (var preset in BrowserUrlValidator.DefaultPresets)
        {
            var url = preset.Url;
            var btn = new ArcButton
            {
                Content = preset.Label,
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Margin = new Thickness(4),
            };
            btn.Click += (_, _) => Navigate(url);
            presetButtons.Children.Add(btn);
        }

        return new Border
        {
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new ArcEmptyState
                    {
                        Title = "内置浏览器",
                        Description = "在右栏直接预览本地开发服务或网页文档。仅允许 http(s):// 沙箱导航。",
                        Size = ControlSize.Small,
                    },
                    presetButtons,
                },
            },
        };
    }

    private Control BuildStatusBar() => new Border
    {
        Padding = new Thickness(8, 4),
        BorderThickness = new Thickness(0, 1, 0, 0),
        BorderBrush = DshTheme.Brush(DshTheme.BorderL1),
        Child = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children =
            {
                PlaceColumn(_engineBadge, 0),
                PlaceColumn(_statusText, 1),
            },
        },
    };

    private static ArcButton IconNavButton(LucideIconKind iconKind, string accessibleName, Action onClick)
    {
        var button = new ArcButton
        {
            Content = new LucideIcon { Kind = iconKind, Size = 14 },
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Control PlaceRow(Control control, int row)
    {
        Grid.SetRow(control, row);
        return control;
    }

    private static Control PlaceColumn(Control control, int col)
    {
        Grid.SetColumn(control, col);
        return control;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _syncTimer.Stop();
        _adapter.AttachmentChanged -= OnAdapterAttachmentChanged;
        _adapter.Dispose();
    }
}
