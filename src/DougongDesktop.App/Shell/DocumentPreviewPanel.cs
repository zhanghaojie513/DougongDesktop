using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Editor;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 文档预览面板（P8e E7）：Markdown / 代码（Arc <see cref="CodeEditor"/>，含 Monarch 高亮、行号、
/// 折叠、粘性作用域、页内查找、自动换行与宽屏 Minimap）/ 图片 / 纯文本预览，
/// 对 PDF/Office/二进制文件如实提示格式与大小，不灌乱码。
/// </summary>
public sealed class DocumentPreviewPanel : UserControl, IDisposable
{
    private const double MinimapWidthThreshold = 520;

    private readonly TextBlock _pathLabel;
    private readonly TextBlock _metaLabel;
    private readonly ArcButton _backButton;
    private readonly ArcButton _findButton;
    private readonly ArcButton _wrapToggleButton;
    private readonly ArcButton _editToggleButton;
    private readonly ArcButton _saveButton;
    private readonly ArcButton _sourceToggleButton;
    private readonly ArcButton _openExternalButton;
    private readonly ArcButton _saveAsButton;
    private readonly CopyButton _copyButton;
    private readonly ContentControl _bodyHost;
    private readonly ScrollArea _scrollBody;
    private readonly ContentControl _viewportHost;

    private FileReadEvent? _current;
    private DocumentPreviewKind _currentKind = DocumentPreviewKind.PlainText;
    private bool _showMarkdownSource;
    private bool _wordWrap;
    private bool _isEditing;
    private bool _isDirty;
    private string _savedText = string.Empty;
    private int? _pendingRevealLine;
    private int? _pendingRevealColumn;
    private CodeEditor? _activeCodeEditor;
    private Bitmap? _activeBitmap;

    /// <summary>用户点击「返回列表」关闭预览。</summary>
    public event Action? CloseRequested;

    /// <summary>用户点击「外部打开」用系统默认应用打开当前文件（参数为相对工作区路径）。</summary>
    public event Action<string>? OpenExternallyRequested;

    /// <summary>用户在编辑模式下请求保存文件（参数：相对路径、完整文本内容）。</summary>
    public event Action<string, string>? SaveRequested;

    public DocumentPreviewPanel()
    {
        // StreamMark 1.3.3+：对右栏 Markdown 文档图片启用缩略尺寸解码上限（点击灯箱仍看原图）。
        SetValue(StreamMark.Avalonia.Extensions.MarkdownServices.ImageMaxSizeProperty, new Size(720, 520));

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

        _findButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(5, 3),
            IsVisible = false,
            Content = new LucideIcon { Kind = LucideIconKind.Search, Size = 13 },
        };
        var findHint = OperatingSystem.IsMacOS() ? "在文件中查找（⌘F）" : "在文件中查找（Ctrl+F）";
        ToolTip.SetTip(_findButton, findHint);
        AutomationProperties.SetName(_findButton, "在文件中查找");
        _findButton.Click += (_, _) => _activeCodeEditor?.ShowFind();

        _wrapToggleButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(5, 3),
            IsVisible = false,
            Content = new LucideIcon { Kind = LucideIconKind.WrapText, Size = 13 },
        };
        ToolTip.SetTip(_wrapToggleButton, "切换自动换行");
        AutomationProperties.SetName(_wrapToggleButton, "切换自动换行");
        _wrapToggleButton.Click += (_, _) =>
        {
            _wordWrap = !_wordWrap;
            SyncWrapToggleVisual();
            if (_activeCodeEditor is not null)
                _activeCodeEditor.WordWrap = _wordWrap;
        };

        _editToggleButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "编辑",
            Padding = new Thickness(6, 2),
            IsVisible = false,
        };
        ToolTip.SetTip(_editToggleButton, "切换只读 / 轻编辑模式");
        AutomationProperties.SetName(_editToggleButton, "切换编辑模式");
        _editToggleButton.Click += (_, _) => SetEditingMode(!_isEditing);

        _saveButton = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
            Padding = new Thickness(7, 2),
            IsVisible = false,
        };
        var saveHint = OperatingSystem.IsMacOS() ? "保存修改（⌘S）" : "保存修改（Ctrl+S）";
        ToolTip.SetTip(_saveButton, saveHint);
        AutomationProperties.SetName(_saveButton, "保存文件修改");
        _saveButton.Click += (_, _) => TriggerSave();

        _sourceToggleButton = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "源码",
            Padding = new Thickness(6, 2),
            IsVisible = false,
        };
        _sourceToggleButton.Click += (_, _) =>
        {
            _showMarkdownSource = !_showMarkdownSource;
            _sourceToggleButton.Content = _showMarkdownSource ? "预览" : "源码";
            UpdateHeaderActionVisibility();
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
                            Children = { _findButton, _wrapToggleButton, _editToggleButton, _saveButton, _sourceToggleButton, _openExternalButton, _saveAsButton, _copyButton },
                        },
                        2),
                },
            },
        };
        DshTheme.Bind(header, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        _bodyHost = new ContentControl();

        _scrollBody = new ScrollArea
        {
            Content = _bodyHost,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        // CodeEditor 自带虚拟化滚动、Minimap 与查找浮层，必须直接承接有限视口高度；
        // 放进外层 ScrollArea 会拿到无限高度并破坏虚拟化。
        _viewportHost = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsVisible = false,
        };

        var bodyLayer = new Grid
        {
            Children =
            {
                _scrollBody,
                _viewportHost,
            },
        };

        Content = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                header,
                PlaceRow(bodyLayer, 1),
            },
        };

        SizeChanged += (_, _) => SyncMinimapVisibility();
    }

    /// <summary>当前渲染的预览形态（无头自检用）。</summary>
    public DocumentPreviewKind CurrentKind => _currentKind;

    /// <summary>当前预览的文件相对路径。</summary>
    public string? CurrentPath => _current?.Path;

    /// <summary>当前挂载的 <see cref="CodeEditor"/> 实例（代码/纯文本/Markdown 源码态非空）。</summary>
    public CodeEditor? ActiveCodeEditor => _activeCodeEditor;

    /// <summary>是否处于可编辑模式。</summary>
    public bool IsEditing => _isEditing;

    /// <summary>是否存在未保存的编辑内容。</summary>
    public bool IsDirty => _isDirty;

    /// <summary>跳转到指定行（1-based）；若编辑器模板尚未就绪则暂存至挂载后自动定位。</summary>
    public bool RevealLine(int lineNumber, int column = 1)
    {
        _pendingRevealLine = Math.Max(1, lineNumber);
        _pendingRevealColumn = Math.Max(1, column);
        return TryApplyPendingReveal(_activeCodeEditor);
    }

    private bool TryApplyPendingReveal(CodeEditor? editor)
    {
        if (editor is null || _pendingRevealLine is not > 0)
            return false;
        if (editor.GetPosition() is null)
            return false;

        var targetLine = _pendingRevealLine.Value;
        var targetCol = _pendingRevealColumn ?? 1;
        _pendingRevealLine = null;
        _pendingRevealColumn = null;
        editor.SetPosition(new TextPosition(targetLine, targetCol), "dougong.reveal");
        editor.RevealLineInCenter(targetLine);
        return true;
    }

    /// <summary>切换代码编辑器的只读 / 轻编辑模式（截断文件禁止编辑以防丢数据）。</summary>
    public void SetEditingMode(bool editing)
    {
        if (editing && (!UsesCodeEditor() || !string.IsNullOrEmpty(_current?.Truncated)))
            return;

        _isEditing = editing;
        if (_activeCodeEditor is not null)
        {
            _activeCodeEditor.IsReadOnly = !_isEditing;
            _activeCodeEditor.TabFocusMode = !_isEditing;
        }
        SyncEditVisuals();
    }

    /// <summary>收到引擎写回结果后更新脏态与文件大小元数据。</summary>
    public void NotifySaved(FileSavedEvent saved)
    {
        if (_current is null || !string.Equals(_current.Path, saved.Path, StringComparison.OrdinalIgnoreCase))
            return;

        if (!string.IsNullOrEmpty(saved.Error))
        {
            SyncEditVisuals();
            return;
        }

        var latest = _activeCodeEditor?.Text ?? _savedText;
        _savedText = latest;
        _isDirty = false;
        _current = _current with { TextContent = latest, SizeBytes = saved.SizeBytes };
        _copyButton.Value = latest;
        if (saved.SizeBytes > 0)
            _metaLabel.Text = DocumentPreviewClassifier.FormatFileSize(saved.SizeBytes);
        SyncEditVisuals();
    }

    /// <summary>清空当前预览并释放持有的图片位图内存。</summary>
    public void Clear()
    {
        _current = null;
        _showMarkdownSource = false;
        _isEditing = false;
        _isDirty = false;
        _savedText = string.Empty;
        _pendingRevealLine = null;
        _pendingRevealColumn = null;
        _activeCodeEditor = null;
        _bodyHost.Content = null;
        _viewportHost.Content = null;
        _viewportHost.IsVisible = false;
        _scrollBody.IsVisible = true;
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
        _isEditing = false;
        _isDirty = false;
        _savedText = string.Empty;
        _activeCodeEditor = null;
        _pathLabel.Text = path;
        _metaLabel.Text = string.Empty;
        _findButton.IsVisible = false;
        _wrapToggleButton.IsVisible = false;
        _editToggleButton.IsVisible = false;
        _saveButton.IsVisible = false;
        _sourceToggleButton.IsVisible = false;
        _openExternalButton.IsVisible = false;
        _saveAsButton.IsVisible = false;
        _copyButton.IsVisible = false;
        _viewportHost.Content = null;
        _viewportHost.IsVisible = false;
        _scrollBody.IsVisible = true;
        _bodyHost.Content = Hint($"正在读取 {path}…");
        DisposeActiveBitmap();
    }

    /// <summary>渲染服务端返回的文档载荷（可选定位至指定行列）。</summary>
    public void Apply(FileReadEvent file, int? revealLine = null, int? revealColumn = null)
    {
        _current = file;
        _showMarkdownSource = false;
        _isEditing = false;
        _isDirty = false;
        _savedText = file.TextContent ?? string.Empty;
        if (revealLine is > 0)
        {
            _pendingRevealLine = revealLine;
            _pendingRevealColumn = revealColumn;
        }
        _sourceToggleButton.Content = "源码";

        _currentKind = DocumentPreviewClassifier.Classify(
            file.Path,
            file.IsBinary,
            hasImageContent: file.Base64Content is { Length: > 0 },
            hasError: file.Error is { Length: > 0 });

        _pathLabel.Text = file.Path;
        _metaLabel.Text = file.SizeBytes > 0
            ? DocumentPreviewClassifier.FormatFileSize(file.SizeBytes)
            : string.Empty;

        _sourceToggleButton.IsVisible = _currentKind == DocumentPreviewKind.Markdown;
        _openExternalButton.IsVisible = _currentKind != DocumentPreviewKind.Error && !string.IsNullOrWhiteSpace(file.Path);
        _saveAsButton.IsVisible = file.TextContent is { Length: > 0 } || file.Base64Content is { Length: > 0 };
        _copyButton.Value = _savedText;
        UpdateHeaderActionVisibility();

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

    private bool UsesCodeEditor() =>
        _currentKind is DocumentPreviewKind.Code or DocumentPreviewKind.PlainText
        || (_currentKind == DocumentPreviewKind.Markdown && _showMarkdownSource);

    private void UpdateHeaderActionVisibility()
    {
        var usesEditor = UsesCodeEditor();
        _findButton.IsVisible = usesEditor;
        _wrapToggleButton.IsVisible = usesEditor;
        if (!usesEditor)
        {
            _isEditing = false;
            _isDirty = false;
        }
        SyncWrapToggleVisual();
        SyncEditVisuals();
        // CodeEditor 不带重复的顶部复制按钮，所有文本类预览统一复用头部 CopyButton。
        _copyButton.IsVisible = _current?.TextContent is { Length: > 0 };
    }

    private void SyncEditVisuals()
    {
        var canEdit = UsesCodeEditor() && _current is not null && string.IsNullOrEmpty(_current.Truncated);
        _editToggleButton.IsVisible = canEdit;
        _editToggleButton.Content = _isEditing ? "只读" : "编辑";
        _editToggleButton.Variant = _isEditing ? ButtonVariant.Secondary : ButtonVariant.Ghost;
        _saveButton.IsVisible = canEdit && _isEditing && _isDirty;
        if (_current is not null)
            _pathLabel.Text = _isDirty ? $"{_current.Path} •" : _current.Path;
    }

    private void TriggerSave()
    {
        if (!_isEditing || !_isDirty || _current is null || _activeCodeEditor is null) return;
        SaveRequested?.Invoke(_current.Path, _activeCodeEditor.Text ?? string.Empty);
    }

    private void SyncWrapToggleVisual() =>
        _wrapToggleButton.Variant = _wordWrap ? ButtonVariant.Secondary : ButtonVariant.Ghost;

    private bool ShouldShowMinimap() => Bounds.Width >= MinimapWidthThreshold;

    private void SyncMinimapVisibility()
    {
        if (_activeCodeEditor is not null)
            _activeCodeEditor.ShowMinimap = ShouldShowMinimap();
    }

    private void RenderCurrent()
    {
        if (_current is not { } file) return;

        // 先卸掉旧内容再释放旧位图，防止 Skia 正在绘制已释放句柄
        _activeCodeEditor = null;
        _bodyHost.Content = null;
        _viewportHost.Content = null;
        DisposeActiveBitmap();

        var usesEditor = UsesCodeEditor();
        var content = _currentKind switch
        {
            DocumentPreviewKind.Error => Hint(file.Error ?? "读取文件失败。"),
            DocumentPreviewKind.Markdown => BuildMarkdownView(file),
            DocumentPreviewKind.Code => BuildCodeView(file),
            DocumentPreviewKind.Image => BuildImageView(file),
            DocumentPreviewKind.UnsupportedBinary => BuildBinaryPlaceholder(file),
            _ => BuildPlainTextView(file),
        };

        if (usesEditor)
        {
            _scrollBody.IsVisible = false;
            _viewportHost.IsVisible = true;
            if (file.Truncated is { Length: > 0 } editorNote)
            {
                _viewportHost.Content = new Grid
                {
                    RowDefinitions = new RowDefinitions("Auto,*"),
                    RowSpacing = 6,
                    Children =
                    {
                        BuildTruncatedBanner(editorNote),
                        PlaceRow(content, 1),
                    },
                };
            }
            else
            {
                _viewportHost.Content = content;
            }
            return;
        }

        _viewportHost.IsVisible = false;
        _scrollBody.IsVisible = true;

        if (file.Truncated is { Length: > 0 } note)
        {
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(BuildTruncatedBanner(note));
            stack.Children.Add(content);
            _bodyHost.Content = stack;
            return;
        }

        _bodyHost.Content = content;
    }

    private static Control BuildTruncatedBanner(string note)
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
        return noteBox;
    }

    private Control BuildMarkdownView(FileReadEvent file)
    {
        var text = file.TextContent ?? string.Empty;
        if (_showMarkdownSource)
            return BuildCodeEditor(text, "markdown", Path.GetFileName(file.Path));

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

    private Control BuildCodeView(FileReadEvent file)
    {
        var lang = DocumentPreviewClassifier.EditorLanguageForPath(file.Path);
        return BuildCodeEditor(file.TextContent ?? string.Empty, lang, Path.GetFileName(file.Path));
    }

    private Control BuildPlainTextView(FileReadEvent file) =>
        BuildCodeEditor(file.TextContent ?? string.Empty, "plaintext", Path.GetFileName(file.Path));

    private Control BuildCodeEditor(string code, string languageId, string fileName)
    {
        var editor = new CodeEditor
        {
            Text = code,
            LanguageId = languageId,
            IsReadOnly = !_isEditing,
            ShowLineNumbers = true,
            ShowIndentGuides = true,
            Folding = true,
            StickyScroll = true,
            StickyScrollMaxLineCount = 4,
            WordWrap = _wordWrap,
            ShowMinimap = ShouldShowMinimap(),
            TabFocusMode = !_isEditing,
            FontFamily = DshTheme.MonoFont,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        editor.TextChanged += (_, _) =>
        {
            var latest = editor.Text ?? string.Empty;
            var dirty = !string.Equals(latest, _savedText, StringComparison.Ordinal);
            if (dirty != _isDirty)
            {
                _isDirty = dirty;
                SyncEditVisuals();
            }
        };
        editor.KeyDown += (_, e) =>
        {
            var saveMod = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(saveMod) && _isEditing && _isDirty)
            {
                TriggerSave();
                e.Handled = true;
            }
        };
        AutomationProperties.SetName(editor, string.IsNullOrWhiteSpace(fileName) ? "代码预览" : $"{fileName} 代码预览");
        _activeCodeEditor = editor;

        editor.TemplateApplied += (_, _) => TryApplyPendingReveal(editor);
        editor.AttachedToVisualTree += (_, _) =>
        {
            if (!TryApplyPendingReveal(editor))
                Avalonia.Threading.Dispatcher.UIThread.Post(() => TryApplyPendingReveal(editor), Avalonia.Threading.DispatcherPriority.Loaded);
        };
        TryApplyPendingReveal(editor);

        return editor;
    }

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
