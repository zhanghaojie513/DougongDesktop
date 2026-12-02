using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 文档预览面板（P8e E7）：Markdown / 代码高亮 / 图片 / 纯文本预览，
/// 对 PDF/Office/二进制文件如实提示格式与大小，不灌乱码。
/// </summary>
public sealed class DocumentPreviewPanel : UserControl, IDisposable
{
    private readonly TextBlock _pathLabel;
    private readonly TextBlock _metaLabel;
    private readonly ArcButton _backButton;
    private readonly ArcButton _sourceToggleButton;
    private readonly ArcButton _openExternalButton;
    private readonly ArcButton _saveAsButton;
    private readonly CopyButton _copyButton;
    private readonly ContentControl _bodyHost;

    private FileReadEvent? _current;
    private DocumentPreviewKind _currentKind = DocumentPreviewKind.PlainText;
    private bool _showMarkdownSource;
    private Bitmap? _activeBitmap;

    /// <summary>用户点击「返回列表」关闭预览。</summary>
    public event Action? CloseRequested;

    /// <summary>用户点击「外部打开」用系统默认应用打开当前文件（参数为相对工作区路径）。</summary>
    public event Action<string>? OpenExternallyRequested;

    public DocumentPreviewPanel()
    {
        _backButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Padding = new Thickness(6, 3),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.ArrowLeft, Size = 13 },
                    new TextBlock { Text = "返回", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetName(_backButton, "返回文件列表");
        ToolTip.SetTip(_backButton, "返回文件列表（Esc）");
        _backButton.Click += (_, _) => CloseRequested?.Invoke();

        _pathLabel = new TextBlock
        {
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_pathLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _metaLabel = new TextBlock
        {
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_metaLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _sourceToggleButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "源码",
            Padding = new Thickness(6, 2),
            IsVisible = false,
        };
        ToolTip.SetTip(_sourceToggleButton, "切换 Markdown 源码与渲染预览");
        _sourceToggleButton.Click += (_, _) =>
        {
            _showMarkdownSource = !_showMarkdownSource;
            _sourceToggleButton.Content = _showMarkdownSource ? "预览" : "源码";
            UpdateHeaderCopyVisibility();
            RenderCurrent();
        };

        _openExternalButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(5, 3),
            IsVisible = false,
            Content = new LucideIcon { Kind = LucideIconKind.ExternalLink, Size = 13 },
        };
        ToolTip.SetTip(_openExternalButton, "用外部默认应用打开");
        AutomationProperties.SetName(_openExternalButton, "用外部默认应用打开");
        _openExternalButton.Click += (_, _) =>
        {
            if (_current?.Path is { Length: > 0 } p)
                OpenExternallyRequested?.Invoke(p);
        };

        _saveAsButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(5, 3),
            IsVisible = false,
            Content = new LucideIcon { Kind = LucideIconKind.Download, Size = 13 },
        };
        ToolTip.SetTip(_saveAsButton, "另存为…");
        AutomationProperties.SetName(_saveAsButton, "另存为");
        _saveAsButton.Click += (_, _) => _ = SaveCurrentAsAsync();

        _copyButton = new CopyButton
        {
            IsIconOnly = true,
            Variant = CopyButtonVariant.Plain,
            Label = "复制全文",
            CopiedLabel = "复制成功",
            FailedLabel = "复制失败",
            ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
            IsVisible = false,
        };
        ToolTip.SetTip(_copyButton, "复制全文");
        AutomationProperties.SetName(_copyButton, "复制文件内容");

        var titleGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _pathLabel,
                PlaceCol(_metaLabel, 1),
            },
        };

        var header = new Border
        {
            Padding = new Thickness(8, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 6,
                Children =
                {
                    _backButton,
                    PlaceCol(titleGrid, 1),
                    PlaceCol(
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 4,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children = { _sourceToggleButton, _openExternalButton, _saveAsButton, _copyButton },
                        },
                        2),
                },
            },
        };
        DshTheme.Bind(header, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        _bodyHost = new ContentControl();

        var scroll = new ScrollArea
        {
            Content = _bodyHost,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        Content = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                header,
                PlaceRow(scroll, 1),
            },
        };
    }

    /// <summary>当前渲染的预览形态（无头自检用）。</summary>
    public DocumentPreviewKind CurrentKind => _currentKind;

    /// <summary>当前预览的文件相对路径。</summary>
    public string? CurrentPath => _current?.Path;

    /// <summary>清空当前预览并释放持有的图片位图内存。</summary>
    public void Clear()
    {
        _current = null;
        _showMarkdownSource = false;
        _bodyHost.Content = null;
        DisposeActiveBitmap();
    }

    public void Dispose() => Clear();

    private void DisposeActiveBitmap()
    {
        _activeBitmap?.Dispose();
        _activeBitmap = null;
    }

    /// <summary>显示加载中状态。</summary>
    public void ShowLoading(string path)
    {
        _current = null;
        _showMarkdownSource = false;
        _pathLabel.Text = path;
        ToolTip.SetTip(_pathLabel, path);
        _metaLabel.Text = string.Empty;
        _sourceToggleButton.IsVisible = false;
        _openExternalButton.IsVisible = false;
        _saveAsButton.IsVisible = false;
        _copyButton.IsVisible = false;
        _bodyHost.Content = Hint($"正在读取 {path}…");
        DisposeActiveBitmap();
    }

    /// <summary>渲染服务端返回的文档载荷。</summary>
    public void Apply(FileReadEvent file)
    {
        _current = file;
        _showMarkdownSource = false;
        _sourceToggleButton.Content = "源码";

        _currentKind = DocumentPreviewClassifier.Classify(
            file.Path,
            file.IsBinary,
            hasImageContent: file.Base64Content is { Length: > 0 },
            hasError: file.Error is { Length: > 0 });

        _pathLabel.Text = file.Path;
        ToolTip.SetTip(_pathLabel, file.Path);
        _metaLabel.Text = file.SizeBytes > 0
            ? DocumentPreviewClassifier.FormatFileSize(file.SizeBytes)
            : string.Empty;

        _sourceToggleButton.IsVisible = _currentKind == DocumentPreviewKind.Markdown;
        _openExternalButton.IsVisible = _currentKind != DocumentPreviewKind.Error && !string.IsNullOrWhiteSpace(file.Path);
        _saveAsButton.IsVisible = file.TextContent is { Length: > 0 } || file.Base64Content is { Length: > 0 };
        _copyButton.Value = file.TextContent ?? string.Empty;
        UpdateHeaderCopyVisibility();

        RenderCurrent();
    }

    private async Task SaveCurrentAsAsync()
    {
        if (_current is not { } file) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { } provider) return;

        try
        {
            var suggestedName = Path.GetFileName(file.Path);
            var target = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "另存为",
                SuggestedFileName = string.IsNullOrWhiteSpace(suggestedName) ? "document.txt" : suggestedName,
            });
            if (target is null) return;

            await using var stream = await target.OpenWriteAsync();
            if (file.Base64Content is { Length: > 0 } b64)
            {
                var bytes = Convert.FromBase64String(b64);
                await stream.WriteAsync(bytes);
            }
            else if (file.TextContent is { } text)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                await stream.WriteAsync(bytes);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 另存为失败：{ex.Message}");
        }
    }

    private void UpdateHeaderCopyVisibility()
    {
        // CodeBlock 自带复制按钮；仅在 Markdown 渲染态显示头部复制按钮，避免两颗复制按钮并列
        var usesCodeBlock = _currentKind is DocumentPreviewKind.Code or DocumentPreviewKind.PlainText
            || (_currentKind == DocumentPreviewKind.Markdown && _showMarkdownSource);
        _copyButton.IsVisible = !usesCodeBlock && _current?.TextContent is { Length: > 0 };
    }

    private void RenderCurrent()
    {
        if (_current is not { } file) return;

        // 先卸掉旧内容再释放旧位图，防止 Skia 正在绘制已释放句柄
        _bodyHost.Content = null;
        DisposeActiveBitmap();

        var content = _currentKind switch
        {
            DocumentPreviewKind.Error => Hint(file.Error ?? "读取文件失败。"),
            DocumentPreviewKind.Markdown => BuildMarkdownView(file),
            DocumentPreviewKind.Code => BuildCodeView(file),
            DocumentPreviewKind.Image => BuildImageView(file),
            DocumentPreviewKind.UnsupportedBinary => BuildBinaryPlaceholder(file),
            _ => BuildPlainTextView(file),
        };

        if (file.Truncated is { Length: > 0 } note)
        {
            var noteText = new TextBlock
            {
                Text = note,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(noteText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            var noteBox = new Border
            {
                Margin = new Thickness(10, 8, 10, 0),
                Padding = new Thickness(10, 6),
                CornerRadius = new CornerRadius(6),
                Child = noteText,
            };
            DshTheme.Bind(noteBox, Border.BackgroundProperty, () => DshTheme.Layer2);

            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(noteBox);
            stack.Children.Add(content);
            _bodyHost.Content = stack;
            return;
        }

        _bodyHost.Content = content;
    }

    private Control BuildMarkdownView(FileReadEvent file)
    {
        var text = file.TextContent ?? string.Empty;
        if (_showMarkdownSource)
            return BuildCodeBlock(text, "markdown", Path.GetFileName(file.Path));

        // 走 Arc Markdown 默认服务（含语法高亮与代码块工具栏，符合 markdown-codeblock-uses-arc-defaults）。
        return new Border
        {
            Padding = new Thickness(12, 10),
            Child = new Markdown
            {
                Text = text,
            },
        };
    }

    private static Control BuildCodeView(FileReadEvent file)
    {
        var lang = DocumentPreviewClassifier.LanguageForPath(file.Path) ?? "text";
        return BuildCodeBlock(file.TextContent ?? string.Empty, lang, Path.GetFileName(file.Path));
    }

    private static Control BuildPlainTextView(FileReadEvent file) =>
        BuildCodeBlock(file.TextContent ?? string.Empty, "text", Path.GetFileName(file.Path));

    private static Control BuildCodeBlock(string code, string language, string fileName) =>
        new Border
        {
            Padding = new Thickness(8),
            Child = new CodeBlock
            {
                Code = code,
                Language = language,
                FileName = fileName,
                ShowLineNumbers = true,
                IsCollapsible = false,
                CopyLabel = "复制",
                SourceCodeLabel = "源码",
            },
        };

    private Control BuildImageView(FileReadEvent file)
    {
        try
        {
            var bytes = Convert.FromBase64String(file.Base64Content ?? string.Empty);
            using var ms = new MemoryStream(bytes);
            var bitmap = new Bitmap(ms);
            _activeBitmap = bitmap;
            var dims = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}";
            var size = DocumentPreviewClassifier.FormatFileSize(file.SizeBytes);

            var imgBorder = new Border
            {
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(Columns.RadiusSm),
                BorderThickness = new Thickness(1),
                Child = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    MaxHeight = 460,
                },
            };
            DshTheme.Bind(imgBorder, Border.BackgroundProperty, () => DshTheme.Layer2);
            DshTheme.Bind(imgBorder, Border.BorderBrushProperty, () => DshTheme.BorderL1);

            var caption = new TextBlock
            {
                Text = $"{dims} · {size}",
                FontSize = 11,
                FontFamily = DshTheme.MonoFont,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            DshTheme.Bind(caption, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            return new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(12),
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { imgBorder, caption },
            };
        }
        catch (Exception ex)
        {
            return Hint($"图片解码失败：{ex.Message}");
        }
    }

    private static Control BuildBinaryPlaceholder(FileReadEvent file)
    {
        var ext = Path.GetExtension(file.Path);
        var kindLabel = string.IsNullOrWhiteSpace(ext) ? "二进制文件" : $"{ext.TrimStart('.').ToUpperInvariant()} 文件";
        var size = DocumentPreviewClassifier.FormatFileSize(file.SizeBytes);

        var icon = new LucideIcon
        {
            Kind = LucideIconKind.FileText,
            Size = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var meta = new TextBlock
        {
            Text = $"{kindLabel} · {size}",
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(meta, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var desc = new TextBlock
        {
            Text = "该格式暂不支持内嵌预览（不以乱码文本强行展示），请在外部应用中打开。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var box = new Border
        {
            Margin = new Thickness(12),
            Padding = new Thickness(16, 18),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = Path.GetFileName(file.Path),
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    meta,
                    desc,
                },
            },
        };
        DshTheme.Bind(box, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(box, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        return box;
    }

    private static Control Hint(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return new Border
        {
            Padding = new Thickness(14, 18),
            Child = tb,
        };
    }

    private static Control PlaceRow(Control c, int row)
    {
        Grid.SetRow(c, row);
        return c;
    }

    private static Control PlaceCol(Control c, int col)
    {
        Grid.SetColumn(c, col);
        return c;
    }
}
