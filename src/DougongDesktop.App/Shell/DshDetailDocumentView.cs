using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 原生 Avalonia 插件详情文档渲染器（1:1 对齐 DSH <c>DetailDocument</c> + <c>MarkdownText</c> <c>_13jw0_</c> 样式）：
/// <list type="bullet">
///   <item>全原生渲染标题（H1–H6，全宽不异常折行、无多余底线）、段落、引用块、无序/有序列表、水平分隔线；</item>
///   <item>递归行内富文本：支持 DSH 蓝色高亮链接（<c>DshTheme.Accent</c>，悬停下划线，支持 <c>http/https/mailto</c>）、粗体嵌套链接、代码链接（<c>[`code`](url)</c>）、行内代码胶囊、粗体/斜体/删除线，且避免 <c>LineHeight</c> 裁切底部字形；</item>
///   <item>原生 GFM 表格（平铺细线，对齐 DSH <c>._tableScroll</c>，支持单元格内图片/Logo、可点击图片外链与 <c>&lt;br&gt;</c> 折行）；</item>
///   <item>图片块（本地相对路径防逃逸 + <c>data:image/*</c>/SVG + 远程异步缓存 + 外链跳转 / 点击放大灯箱）；</item>
///   <item>围栏代码块（DSH 圆角卡片 + 语言头 + 自动换行切换 + 一键复制 + 多语言词法高亮）。</item>
/// </list>
/// </summary>
internal static class DshDetailDocumentView
{
    private static readonly HttpClient RemoteImageHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly ConcurrentDictionary<string, byte[]> RemoteImageCache = new(StringComparer.Ordinal);
    private const int MaxCachedImages = 48;
    private const int MaxRemoteImageBytes = 4 * 1024 * 1024;

    private static readonly Regex LinkedImageLineRegex = new(
        @"^\s*\[!\[(?<alt>[^\]]*)\]\((?<src>[^)\s]+)(?:\s+""[^""]*"")?\)\]\((?<href>[^)\s]+)\)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex StandaloneImageLineRegex = new(
        @"^\s*!\[(?<alt>[^\]]*)\]\((?<src>[^)\s]+)(?:\s+""[^""]*"")?\)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex HeadingRegex = new(
        @"^(?<hashes>#{1,6})\s+(?<text>.+?)\s*#*$",
        RegexOptions.Compiled);

    private static readonly Regex HrRegex = new(
        @"^\s*(?:---+|\*\*\*+|___+)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex UnorderedListRegex = new(
        @"^(?<indent>\s*)[-*+]\s+(?<text>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex OrderedListRegex = new(
        @"^(?<indent>\s*)(?<num>\d+)\.\s+(?<text>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex TableDelimiterRegex = new(
        @"^\s*\|?(?:\s*:?-{3,}:?\s*\|)+\s*:?-{3,}:?\s*\|?\s*$",
        RegexOptions.Compiled);

    // 递归行内匹配：优先匹配带代码链接 [`code`](url)、粗体 **...**（内部递归解析链接/代码）、普通链接 [text](url)、行内代码 `code`、删除线 ~~...~~、斜体 *...*
    private static readonly Regex InlineTokenRegex = new(
        @"(?<codelink>\[`(?<clcode>[^`]+)`\]\((?<clurl>[^)\s]+)\))"
        + @"|(?<bold>\*\*(?<btext>(?:(?!\*\*).)+)\*\*)"
        + @"|(?<link>\[(?<ltext>[^\]]+)\]\((?<lurl>[^)\s]+)\))"
        + @"|(?<code>`(?<ctext>[^`]+)`)"
        + @"|(?<strike>~~(?<stext>[^~]+)~~)"
        + @"|(?<italic>(?<!\*)\*(?!\*)(?<itext>[^*\n]+)(?<!\*)\*(?!\*))",
        RegexOptions.Compiled);

    private abstract record DocBlock;
    private sealed record HeadingBlock(int Level, string Text) : DocBlock;
    private sealed record ParagraphBlock(string Text) : DocBlock;
    private sealed record BlockquoteBlock(IReadOnlyList<string> Lines) : DocBlock;
    private sealed record ListBlock(bool Ordered, IReadOnlyList<(int Indent, string Marker, string Text)> Items) : DocBlock;
    private sealed record HrBlock : DocBlock;
    private sealed record CodeBlock(string Language, string Code) : DocBlock;
    private sealed record ImageBlock(string Alt, string Source, string? LinkHref) : DocBlock;
    private sealed record TableBlock(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) : DocBlock;

    public static Control Build(
        string markdown,
        string? packageDir,
        Action<Bitmap, string>? onImageClick = null)
    {
        var blocks = ParseBlocks(markdown);
        var host = new StackPanel
        {
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var isFirst = i == 0;
            Control? ctrl = block switch
            {
                HeadingBlock h => BuildHeadingBlock(h, isFirst, markdown),
                ParagraphBlock p => BuildParagraphBlock(p, isFirst, markdown),
                BlockquoteBlock q => BuildBlockquoteBlock(q, isFirst, markdown),
                ListBlock l => BuildListBlock(l, isFirst, markdown),
                HrBlock => BuildHrBlock(isFirst),
                CodeBlock c => WrapMargin(BuildCodeBlock(c.Language, c.Code), isFirst ? 0 : 14),
                ImageBlock img => WrapMargin(BuildImageBlock(img.Alt, img.Source, img.LinkHref, packageDir, onImageClick, maxWidth: 640, maxHeight: 360), isFirst ? 0 : 12),
                TableBlock t => WrapMargin(BuildTableBlock(t, packageDir, onImageClick, markdown), isFirst ? 0 : 14),
                _ => null,
            };
            if (ctrl is not null)
                host.Children.Add(ctrl);
        }

        return host;
    }

    private static Control WrapMargin(Control child, double top)
    {
        if (top <= 0) return child;
        return new Border
        {
            Margin = new Thickness(0, top, 0, 0),
            Background = Brushes.Transparent,
            Child = child,
        };
    }

    // ── Markdown 块级解析 ───────────────────────────────────────

    private static List<DocBlock> ParseBlocks(string markdown)
    {
        var blocks = new List<DocBlock>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paraBuf = new List<string>();

        void FlushPara()
        {
            if (paraBuf.Count == 0) return;
            var text = string.Join(" ", paraBuf).Trim();
            paraBuf.Clear();
            if (text.Length > 0)
                blocks.Add(new ParagraphBlock(text));
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (trimmed.Length == 0)
            {
                FlushPara();
                continue;
            }

            // 1. 围栏代码块
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushPara();
                var fence = trimmed[..3];
                var lang = trimmed[3..].Trim();
                var sp = lang.IndexOfAny([' ', '\t']);
                if (sp > 0) lang = lang[..sp];
                var codeSb = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    codeSb.Append(lines[i]).Append('\n');
                    i++;
                }
                blocks.Add(new CodeBlock(lang, codeSb.ToString().TrimEnd('\n')));
                continue;
            }

            // 2. GFM 表格
            if (trimmed.StartsWith('|') && i + 1 < lines.Length && TableDelimiterRegex.IsMatch(lines[i + 1]))
            {
                FlushPara();
                var headers = SplitTableRow(rawLine);
                var rows = new List<IReadOnlyList<string>>();
                i += 2;
                while (i < lines.Length && lines[i].TrimStart().StartsWith('|'))
                {
                    var cells = SplitTableRow(lines[i]);
                    if (cells.Count > 0) rows.Add(cells);
                    i++;
                }
                i--;
                blocks.Add(new TableBlock(headers, rows));
                continue;
            }

            // 3. 独立带链图片 / 独立图片
            var linkedImg = LinkedImageLineRegex.Match(rawLine);
            if (linkedImg.Success)
            {
                FlushPara();
                blocks.Add(new ImageBlock(
                    linkedImg.Groups["alt"].Value.Trim(),
                    linkedImg.Groups["src"].Value.Trim(),
                    linkedImg.Groups["href"].Value.Trim()));
                continue;
            }
            var soloImg = StandaloneImageLineRegex.Match(rawLine);
            if (soloImg.Success)
            {
                FlushPara();
                blocks.Add(new ImageBlock(
                    soloImg.Groups["alt"].Value.Trim(),
                    soloImg.Groups["src"].Value.Trim(),
                    LinkHref: null));
                continue;
            }

            // 4. 标题 H1-H6
            var heading = HeadingRegex.Match(trimmed);
            if (heading.Success)
            {
                FlushPara();
                blocks.Add(new HeadingBlock(heading.Groups["hashes"].Length, heading.Groups["text"].Value.Trim()));
                continue;
            }

            // 5. 水平分隔线
            if (HrRegex.IsMatch(trimmed))
            {
                FlushPara();
                blocks.Add(new HrBlock());
                continue;
            }

            // 6. 引用块（合并连续 > 行）
            if (trimmed.StartsWith('>'))
            {
                FlushPara();
                var qLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var content = lines[i].TrimStart()[1..].Trim();
                    if (content.Length > 0) qLines.Add(content);
                    i++;
                }
                i--;
                if (qLines.Count > 0)
                    blocks.Add(new BlockquoteBlock(qLines));
                continue;
            }

            // 7. 无序列表
            var ulMatch = UnorderedListRegex.Match(rawLine);
            if (ulMatch.Success)
            {
                FlushPara();
                var items = new List<(int Indent, string Marker, string Text)>();
                while (i < lines.Length)
                {
                    var m = UnorderedListRegex.Match(lines[i]);
                    if (!m.Success) break;
                    items.Add((m.Groups["indent"].Length / 2, "•", m.Groups["text"].Value.Trim()));
                    i++;
                }
                i--;
                blocks.Add(new ListBlock(Ordered: false, items));
                continue;
            }

            // 8. 有序列表
            var olMatch = OrderedListRegex.Match(rawLine);
            if (olMatch.Success)
            {
                FlushPara();
                var items = new List<(int Indent, string Marker, string Text)>();
                while (i < lines.Length)
                {
                    var m = OrderedListRegex.Match(lines[i]);
                    if (!m.Success) break;
                    items.Add((m.Groups["indent"].Length / 2, $"{m.Groups["num"].Value}.", m.Groups["text"].Value.Trim()));
                    i++;
                }
                i--;
                blocks.Add(new ListBlock(Ordered: true, items));
                continue;
            }

            paraBuf.Add(trimmed);
        }

        FlushPara();
        return blocks;
    }

    // ── 块级渲染（1:1 对齐 DSH _markdown_13jw0_ CSS）───────────

    private static Control BuildHeadingBlock(HeadingBlock h, bool isFirst, string fullMarkdown)
    {
        var (fontSize, topMargin) = h.Level switch
        {
            1 => (21.0, 24.0),
            2 => (17.5, 22.0),
            3 => (15.0, 18.0),
            4 => (14.0, 14.0),
            _ => (13.5, 12.0),
        };
        // 全宽 Stretch，彻底杜绝 emoji 标题（如 ## ❤️ 赞助商）在窄测量框下被异常折成两行；且对齐 DSH 无多余底边横线
        var tb = BuildRichTextBlock(h.Text, fontSize: fontSize, baseWeight: FontWeight.SemiBold, isMuted: false, fullMarkdown: fullMarkdown);
        tb.HorizontalAlignment = HorizontalAlignment.Stretch;
        tb.Margin = new Thickness(0, isFirst ? 0 : topMargin, 0, 4);
        AutomationProperties.SetAutomationId(tb, $"DshDetailDocHeadingH{h.Level}");
        return tb;
    }

    private static Control BuildParagraphBlock(ParagraphBlock p, bool isFirst, string fullMarkdown)
    {
        var tb = BuildRichTextBlock(p.Text, fontSize: 13.5, baseWeight: FontWeight.Normal, isMuted: false, fullMarkdown: fullMarkdown);
        tb.HorizontalAlignment = HorizontalAlignment.Stretch;
        tb.Margin = new Thickness(0, isFirst ? 0 : 10, 0, 0);
        return tb;
    }

    private static Control BuildBlockquoteBlock(BlockquoteBlock q, bool isFirst, string fullMarkdown)
    {
        var inner = new StackPanel { Spacing = 6 };
        foreach (var line in q.Lines)
        {
            var tb = BuildRichTextBlock(line, fontSize: 13.5, baseWeight: FontWeight.Normal, isMuted: false, fullMarkdown: fullMarkdown);
            tb.HorizontalAlignment = HorizontalAlignment.Stretch;
            inner.Children.Add(tb);
        }
        var border = new Border
        {
            BorderThickness = new Thickness(2.5, 0, 0, 0),
            Padding = new Thickness(14, 2, 0, 2),
            Margin = new Thickness(0, isFirst ? 0 : 12, 0, 0),
            Child = inner,
        };
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return border;
    }

    private static Control BuildListBlock(ListBlock list, bool isFirst, string fullMarkdown)
    {
        var stack = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, isFirst ? 0 : 10, 0, 0),
        };
        foreach (var (indent, marker, text) in list.Items)
        {
            var markerTb = new TextBlock
            {
                Text = marker,
                FontSize = 13.5,
                MinWidth = list.Ordered ? 20 : 12,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 0, 0),
            };
            DshTheme.Bind(markerTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var bodyTb = BuildRichTextBlock(text, fontSize: 13.5, baseWeight: FontWeight.Normal, isMuted: false, fullMarkdown: fullMarkdown);
            bodyTb.HorizontalAlignment = HorizontalAlignment.Stretch;

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 8,
                Margin = new Thickness(Math.Min(indent, 4) * 16 + 4, 0, 0, 0),
            };
            Grid.SetColumn(markerTb, 0);
            Grid.SetColumn(bodyTb, 1);
            row.Children.Add(markerTb);
            row.Children.Add(bodyTb);
            stack.Children.Add(row);
        }
        return stack;
    }

    private static Control BuildHrBlock(bool isFirst)
    {
        var hr = new Border
        {
            Height = 0.5,
            Margin = new Thickness(0, isFirst ? 8 : 20, 0, 8),
        };
        DshTheme.Bind(hr, Border.BackgroundProperty, () => DshTheme.BorderL2);
        return hr;
    }

    // ── 递归行内富文本（可选中复制 + DSH 蓝色高亮链接 + 代码高亮 Run + 零字形裁切）──

    private static SelectableTextBlock BuildRichTextBlock(
        string text,
        double fontSize,
        FontWeight baseWeight,
        bool isMuted,
        string fullMarkdown)
    {
        // 使用 SelectableTextBlock 对齐 DSH DetailDocument：详情滚动区内所有正文/标题/列表/表格均支持鼠标划选、⌘C 与右键复制；
        // 不设紧绷固定 LineHeight，避免 InlineUIContainer 导致底部字形（g/p/。）被裁切
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Inlines = new InlineCollection(),
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => isMuted ? DshTheme.LabelSecondary : DshTheme.LabelPrimary);
        DshPopupSurface.AttachSelectableTextMenu(tb, copyAllText: fullMarkdown, copyAllLabel: "复制文档全文");
        AppendRichInlines(tb, tb.Inlines, text, fontSize, bold: baseWeight >= FontWeight.SemiBold, italic: false);
        return tb;
    }

    private static void AppendRichInlines(
        SelectableTextBlock owner,
        InlineCollection inlines,
        string text,
        double fontSize,
        bool bold,
        bool italic)
    {
        var pos = 0;
        foreach (Match m in InlineTokenRegex.Matches(text))
        {
            if (m.Index > pos)
                inlines.Add(MakeStyledRun(text[pos..m.Index], bold, italic));

            if (m.Groups["codelink"].Success)
            {
                inlines.Add(CreateInlineCodePill(
                    m.Groups["clcode"].Value,
                    fontSize,
                    href: m.Groups["clurl"].Value));
            }
            else if (m.Groups["bold"].Success)
            {
                // 递归解析粗体内部的链接/行内代码，例如 **最佳 [DeepSeek Harness 插件](https://...)**
                AppendRichInlines(owner, inlines, m.Groups["btext"].Value, fontSize, bold: true, italic: italic);
            }
            else if (m.Groups["link"].Success)
            {
                inlines.Add(CreateInlineLinkContainer(
                    m.Groups["ltext"].Value,
                    m.Groups["lurl"].Value,
                    fontSize,
                    bold: bold));
            }
            else if (m.Groups["code"].Success)
            {
                // 非链接行内代码使用带底色 Run 而非 InlineUIContainer，确保鼠标跨代码词划选复制时完整保留代码文本
                var codeRun = new Run(m.Groups["ctext"].Value)
                {
                    FontFamily = DshTheme.MonoFont,
                    FontSize = Math.Max(11, fontSize * 0.875),
                };
                DshTheme.Bind(owner, () =>
                {
                    codeRun.Background = DshTheme.Brush(DshTheme.Layer2);
                    codeRun.Foreground = DshTheme.Brush(DshTheme.LabelPrimary);
                });
                inlines.Add(codeRun);
            }
            else if (m.Groups["strike"].Success)
            {
                var r = MakeStyledRun(m.Groups["stext"].Value, bold, italic);
                r.TextDecorations = TextDecorations.Strikethrough;
                inlines.Add(r);
            }
            else if (m.Groups["italic"].Success)
            {
                AppendRichInlines(owner, inlines, m.Groups["itext"].Value, fontSize, bold: bold, italic: true);
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            inlines.Add(MakeStyledRun(text[pos..], bold, italic));
    }

    private static Run MakeStyledRun(string text, bool bold, bool italic)
    {
        var run = new Run(text);
        if (bold) run.FontWeight = FontWeight.SemiBold;
        if (italic) run.FontStyle = FontStyle.Italic;
        return run;
    }

    private static InlineUIContainer CreateInlineCodePill(string code, double baseFontSize, string? href)
    {
        var isLink = !string.IsNullOrWhiteSpace(href);
        var codeText = new TextBlock
        {
            Text = code,
            FontFamily = DshTheme.MonoFont,
            FontSize = Math.Max(11, baseFontSize * 0.875),
            FontWeight = isLink ? FontWeight.Medium : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(codeText, TextBlock.ForegroundProperty, () => isLink ? DshTheme.Accent : DshTheme.LabelPrimary);

        var pill = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(5, 1),
            Margin = new Thickness(2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = codeText,
        };
        DshTheme.Bind(pill, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(pill, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        Control child = pill;
        if (isLink)
        {
            var btn = new Avalonia.Controls.Button
            {
                Theme = DshPopupSurface.MenuItemTheme,
                Padding = new Thickness(0),
                MinHeight = 0,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Content = pill,
            };
            ToolTip.SetTip(btn, href);
            AutomationProperties.SetAutomationId(btn, "DshDetailDocInlineLink");
            AutomationProperties.SetName(btn, code);
            btn.PointerEntered += (_, _) => codeText.TextDecorations = TextDecorations.Underline;
            btn.PointerExited += (_, _) => codeText.TextDecorations = null;
            btn.Click += (_, _) => OpenExternalLink(href);
            AttachLinkCopyMenu(btn, code, href!);
            child = btn;
        }

        return new InlineUIContainer
        {
            Child = child,
            BaselineAlignment = BaselineAlignment.Center,
        };
    }

    private static InlineUIContainer CreateInlineLinkContainer(string label, string href, double fontSize, bool bold)
    {
        // 1:1 对齐 DSH ._markdown_13jw0_5 a: 蓝色高亮 + Medium 字重 + 常态无下划线 + 悬停下划线 + 与同行文字底线平齐
        var linkTb = new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(linkTb, TextBlock.ForegroundProperty, () => DshTheme.Accent);

        var linkBtn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            Margin = new Thickness(0, 0, 0, -1),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Bottom,
            Content = linkTb,
        };
        linkBtn.PointerEntered += (_, _) => linkTb.TextDecorations = TextDecorations.Underline;
        linkBtn.PointerExited += (_, _) => linkTb.TextDecorations = null;
        ToolTip.SetTip(linkBtn, href);
        AutomationProperties.SetAutomationId(linkBtn, "DshDetailDocInlineLink");
        AutomationProperties.SetName(linkBtn, label);
        linkBtn.Click += (_, _) => OpenExternalLink(href);
        AttachLinkCopyMenu(linkBtn, label, href);

        return new InlineUIContainer
        {
            Child = linkBtn,
            BaselineAlignment = BaselineAlignment.TextBottom,
        };
    }

    private static void AttachLinkCopyMenu(Control host, string label, string href)
    {
        var menu = new Avalonia.Controls.ContextMenu();
        var copyLabel = new MenuItem { Header = "复制链接文字" };
        copyLabel.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(host)?.Clipboard;
            if (cb is not null) { try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, label); } catch { } }
        };
        var copyHref = new MenuItem { Header = "复制链接地址" };
        copyHref.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(host)?.Clipboard;
            if (cb is not null) { try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, href); } catch { } }
        };
        menu.Items.Add(copyLabel);
        menu.Items.Add(copyHref);
        host.ContextMenu = menu;
    }

    private static void OpenExternalLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
    }

    // ── 原生 GFM 表格（1:1 对齐 DSH ._tableScroll 平铺细线样式）──

    private static List<string> SplitTableRow(string line)
    {
        var s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|') && !s.EndsWith(@"\|", StringComparison.Ordinal)) s = s[..^1];

        var cells = new List<string>();
        var cur = new StringBuilder();
        var inCode = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < s.Length && s[i + 1] == '|')
            {
                cur.Append('|');
                i++;
                continue;
            }
            if (ch == '`') inCode = !inCode;
            if (ch == '|' && !inCode)
            {
                cells.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
            {
                cur.Append(ch);
            }
        }
        cells.Add(cur.ToString().Trim());
        return cells;
    }

    private static Control BuildTableBlock(
        TableBlock table,
        string? packageDir,
        Action<Bitmap, string>? onImageClick,
        string fullMarkdown)
    {
        var colCount = Math.Max(table.Headers.Count, table.Rows.Count > 0 ? table.Rows.Max(r => r.Count) : 0);
        if (colCount == 0) return new Border();

        var colIsImageOnly = new bool[colCount];
        for (var c = 0; c < colCount; c++)
        {
            colIsImageOnly[c] = table.Rows.Count > 0 && table.Rows.All(r =>
            {
                var cell = c < r.Count ? r[c] : string.Empty;
                return LinkedImageLineRegex.IsMatch(cell) || StandaloneImageLineRegex.IsMatch(cell);
            });
        }

        ColumnDefinitions MakeColumns()
        {
            var defs = new ColumnDefinitions();
            for (var c = 0; c < colCount; c++)
            {
                if (colIsImageOnly[c])
                    defs.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 76 });
                else if (colCount == 2 && c == 0 && !colIsImageOnly[1])
                    defs.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 120 });
                else
                    defs.Add(new ColumnDefinition(c == colCount - 1 ? 2.6 : 1.0, GridUnitType.Star) { MinWidth = 100 });
            }
            return defs;
        }

        var rowsStack = new StackPanel { Spacing = 0 };

        // 表头：对齐 DSH ._tableScroll th（平铺无灰底框、padding-left 0、底边 0.5px BorderL3）
        var headGrid = new Grid { ColumnDefinitions = MakeColumns() };
        for (var c = 0; c < colCount; c++)
        {
            var text = c < table.Headers.Count ? table.Headers[c] : string.Empty;
            var cell = BuildRichCellContent(text, packageDir, onImageClick, isHeader: true, fullMarkdown: fullMarkdown);
            var cellWrap = new Border
            {
                Padding = new Thickness(c == 0 ? 0 : 12, 8, c == colCount - 1 ? 0 : 12, 8),
                Child = cell,
            };
            Grid.SetColumn(cellWrap, c);
            headGrid.Children.Add(cellWrap);
        }
        var headBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Child = headGrid,
        };
        DshTheme.Bind(headBorder, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        rowsStack.Children.Add(headBorder);

        // 数据行：对齐 DSH ._tableScroll td（padding 10px 12px，底边 0.5px BorderL2）
        for (var rIdx = 0; rIdx < table.Rows.Count; rIdx++)
        {
            var row = table.Rows[rIdx];
            var rowGrid = new Grid { ColumnDefinitions = MakeColumns() };
            for (var c = 0; c < colCount; c++)
            {
                var cellText = c < row.Count ? row[c] : string.Empty;
                var cell = BuildRichCellContent(cellText, packageDir, onImageClick, isHeader: false, fullMarkdown: fullMarkdown);
                var cellWrap = new Border
                {
                    Padding = new Thickness(c == 0 ? 0 : 12, 10, c == colCount - 1 ? 0 : 12, 10),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = colIsImageOnly[c] ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                    Child = cell,
                };
                Grid.SetColumn(cellWrap, c);
                rowGrid.Children.Add(cellWrap);
            }

            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                Child = rowGrid,
            };
            DshTheme.Bind(rowBorder, Border.BorderBrushProperty, () => DshTheme.BorderL2);
            rowsStack.Children.Add(rowBorder);
        }

        var tableHost = new Border
        {
            Background = Brushes.Transparent,
            Child = rowsStack,
        };
        AutomationProperties.SetAutomationId(tableHost, "DshDetailDocTable");
        return tableHost;
    }

    private static Control BuildRichCellContent(
        string cellText,
        string? packageDir,
        Action<Bitmap, string>? onImageClick,
        bool isHeader,
        string fullMarkdown)
    {
        var trimmed = cellText.Trim();
        var linkedImg = LinkedImageLineRegex.Match(trimmed);
        if (linkedImg.Success)
        {
            return BuildImageBlock(
                linkedImg.Groups["alt"].Value.Trim(),
                linkedImg.Groups["src"].Value.Trim(),
                linkedImg.Groups["href"].Value.Trim(),
                packageDir,
                onImageClick,
                maxWidth: 64,
                maxHeight: 64);
        }

        var soloImg = StandaloneImageLineRegex.Match(trimmed);
        if (soloImg.Success)
        {
            return BuildImageBlock(
                soloImg.Groups["alt"].Value.Trim(),
                soloImg.Groups["src"].Value.Trim(),
                linkHref: null,
                packageDir,
                onImageClick,
                maxWidth: 64,
                maxHeight: 64);
        }

        // 支持单元格内 <br> 分行
        var parts = Regex.Split(trimmed, @"<br\s*/?>", RegexOptions.IgnoreCase);
        if (parts.Length == 1)
            return BuildRichTextBlock(parts[0].Trim(), fontSize: isHeader ? 12.5 : 13, baseWeight: isHeader ? FontWeight.SemiBold : FontWeight.Normal, isMuted: isHeader, fullMarkdown: fullMarkdown);

        var stack = new StackPanel { Spacing = 4 };
        foreach (var part in parts)
        {
            var p = part.Trim();
            if (p.Length > 0)
                stack.Children.Add(BuildRichTextBlock(p, fontSize: isHeader ? 12.5 : 13, baseWeight: isHeader ? FontWeight.SemiBold : FontWeight.Normal, isMuted: isHeader, fullMarkdown: fullMarkdown));
        }
        return stack;
    }

    // ── 图片块（本地相对路径 + DataURL/SVG + 远程异步加载 + 外链跳转 / 点击放大）──

    private static Control BuildImageBlock(
        string alt,
        string source,
        string? linkHref,
        string? packageDir,
        Action<Bitmap, string>? onImageClick,
        double maxWidth,
        double maxHeight)
    {
        var slot = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
        };
        AutomationProperties.SetAutomationId(slot, "DshDetailDocImageBlock");

        Control WrapWithOptionalLink(Control inner, Bitmap? zoomBitmap)
        {
            if (!string.IsNullOrWhiteSpace(linkHref))
            {
                var btn = new Avalonia.Controls.Button
                {
                    Theme = DshPopupSurface.MenuItemTheme,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Content = inner,
                };
                ToolTip.SetTip(btn, linkHref);
                AutomationProperties.SetAutomationId(btn, "DshDetailDocImageLink");
                AutomationProperties.SetName(btn, string.IsNullOrWhiteSpace(alt) ? linkHref! : alt);
                btn.Click += (_, _) => OpenExternalLink(linkHref);
                return btn;
            }
            if (zoomBitmap is not null && onImageClick is not null)
            {
                var btn = new Avalonia.Controls.Button
                {
                    Theme = DshPopupSurface.MenuItemTheme,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Content = inner,
                };
                AutomationProperties.SetName(btn, string.IsNullOrWhiteSpace(alt) ? "放大查看图片" : $"放大查看 {alt}");
                btn.Click += (_, _) => onImageClick(zoomBitmap, string.IsNullOrWhiteSpace(alt) ? source : alt);
                return btn;
            }
            return inner;
        }

        void ShowFallback()
        {
            var text = string.IsNullOrWhiteSpace(alt) ? source : alt;
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                FontStyle = FontStyle.Italic,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(tb, TextBlock.ForegroundProperty, () =>
                string.IsNullOrWhiteSpace(linkHref) ? DshTheme.LabelTertiary : DshTheme.Accent);
            slot.Child = WrapWithOptionalLink(tb, zoomBitmap: null);
        }

        void ShowBitmap(Bitmap bmp)
        {
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                MaxWidth = maxWidth,
                MaxHeight = maxHeight,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);

            var frame = new Border
            {
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                BorderThickness = new Thickness(0.5),
                Child = img,
            };
            DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL2);
            DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.PageBackground);
            slot.Child = WrapWithOptionalLink(frame, zoomBitmap: bmp);
        }

        // 1. data:image/*（含 SVG）
        if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var ctrl = DshArtworkRenderer.TryCreateIconControl(source, Math.Min(maxWidth, maxHeight));
            if (ctrl is not null)
            {
                slot.Child = WrapWithOptionalLink(ctrl, zoomBitmap: null);
                return slot;
            }
            ShowFallback();
            return slot;
        }

        // 2. 远程 http(s) 图片：异步拉取并缓存，不阻塞 UI
        if (source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            if (RemoteImageCache.TryGetValue(source, out var cachedBytes) && TryDecodeBitmap(cachedBytes, out var cachedBmp))
            {
                ShowBitmap(cachedBmp!);
                return slot;
            }

            ShowFallback();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, source);
                    req.Headers.TryAddWithoutValidation("User-Agent", "DougongDesktop/1.0");
                    using var res = await RemoteImageHttp.SendAsync(req).ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode) return;
                    var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes.Length == 0 || bytes.Length > MaxRemoteImageBytes) return;
                    if (RemoteImageCache.Count >= MaxCachedImages)
                        RemoteImageCache.Clear();
                    RemoteImageCache[source] = bytes;

                    var isSvg = source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                        || res.Content.Headers.ContentType?.MediaType?.Contains("svg", StringComparison.OrdinalIgnoreCase) == true;

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (isSvg)
                        {
                            var svgUrl = "data:image/svg+xml;base64," + Convert.ToBase64String(bytes);
                            var svgCtrl = DshArtworkRenderer.TryCreateIconControl(svgUrl, Math.Min(maxWidth, maxHeight));
                            if (svgCtrl is not null) slot.Child = WrapWithOptionalLink(svgCtrl, zoomBitmap: null);
                        }
                        else if (TryDecodeBitmap(bytes, out var bmp))
                        {
                            ShowBitmap(bmp!);
                        }
                    });
                }
                catch { }
            });
            return slot;
        }

        // 3. 插件包内相对路径本地图片（严格限制在 packageDir 内）
        var localPath = ResolveSafeLocalImagePath(packageDir, source);
        if (localPath is not null)
        {
            try
            {
                var bytes = File.ReadAllBytes(localPath);
                if (localPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    var svgUrl = "data:image/svg+xml;base64," + Convert.ToBase64String(bytes);
                    var svgCtrl = DshArtworkRenderer.TryCreateIconControl(svgUrl, Math.Min(maxWidth, maxHeight));
                    if (svgCtrl is not null)
                    {
                        slot.Child = WrapWithOptionalLink(svgCtrl, zoomBitmap: null);
                        return slot;
                    }
                }
                else if (TryDecodeBitmap(bytes, out var localBmp))
                {
                    ShowBitmap(localBmp!);
                    return slot;
                }
            }
            catch { }
        }

        ShowFallback();
        return slot;
    }

    private static string? ResolveSafeLocalImagePath(string? packageDir, string source)
    {
        if (string.IsNullOrWhiteSpace(packageDir)) return null;
        var clean = source.Split('?', '#')[0].Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.StartsWith('/') || clean.Contains(':'))
            return null;
        try
        {
            var root = Path.GetFullPath(packageDir);
            if (!root.EndsWith(Path.DirectorySeparatorChar))
                root += Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(root, clean.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return null;
            return File.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryDecodeBitmap(byte[] bytes, out Bitmap? bitmap)
    {
        bitmap = null;
        try
        {
            using var ms = new MemoryStream(bytes);
            bitmap = new Bitmap(ms);
            return true;
        }
        catch
        {
            bitmap = null;
            return false;
        }
    }

    // ── 代码块卡片（DSH 风格：语言头 + 自动换行切换 + 复制 + 多语言词法高亮）──

    private static Control BuildCodeBlock(string language, string code)
    {
        var langDisplay = string.IsNullOrWhiteSpace(language) ? "text" : language;
        var langLabel = new TextBlock
        {
            Text = langDisplay,
            FontSize = 11.5,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(langLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var wrapped = false;
        var codeText = new SelectableTextBlock
        {
            FontFamily = DshTheme.MonoFont,
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(14, 4, 14, 14),
        };
        DshPopupSurface.AttachSelectableTextMenu(codeText, copyAllText: code, copyAllLabel: "复制整段代码");
        void PopulateHighlightedInlines()
        {
            codeText.Inlines?.Clear();
            codeText.Inlines ??= new InlineCollection();
            foreach (var (text, kind) in TokenizeCode(langDisplay, code))
            {
                var run = new Run(text)
                {
                    Foreground = DshTheme.Brush(ResolveTokenColor(kind)),
                };
                if (kind == TokenKind.Comment)
                    run.FontStyle = FontStyle.Italic;
                codeText.Inlines.Add(run);
            }
        }
        DshTheme.Bind(codeText, PopulateHighlightedInlines);

        var codeScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = codeText,
        };

        var wrapIcon = new LucideIcon { Kind = LucideIconKind.WrapText, Size = 13 };
        DshTheme.Bind(wrapIcon, LucideIcon.ForegroundProperty, () => wrapped ? DshTheme.LabelPrimary : DshTheme.LabelTertiary);
        var wrapBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 26,
            Height = 26,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = wrapIcon,
        };
        AutomationProperties.SetAutomationId(wrapBtn, "DshDetailCodeWrapButton");
        AutomationProperties.SetName(wrapBtn, "切换自动换行");
        ToolTip.SetTip(wrapBtn, "切换自动换行");
        wrapBtn.Click += (_, _) =>
        {
            wrapped = !wrapped;
            codeText.TextWrapping = wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;
            codeScroller.HorizontalScrollBarVisibility = wrapped
                ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
            wrapIcon.Foreground = DshTheme.Brush(wrapped ? DshTheme.LabelPrimary : DshTheme.LabelTertiary);
        };

        var copyIcon = new LucideIcon { Kind = LucideIconKind.Copy, Size = 13 };
        DshTheme.Bind(copyIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
        var copyBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 26,
            Height = 26,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = copyIcon,
        };
        AutomationProperties.SetAutomationId(copyBtn, "DshDetailCodeCopyButton");
        AutomationProperties.SetName(copyBtn, "复制代码");
        ToolTip.SetTip(copyBtn, "复制代码");
        copyBtn.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(copyBtn)?.Clipboard;
            if (clipboard is not null)
            {
                try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, code); } catch { }
            }
            copyIcon.Kind = LucideIconKind.Check;
            copyIcon.Foreground = DshTheme.Brush(DshTheme.Success);
            await Task.Delay(1400);
            Dispatcher.UIThread.Post(() =>
            {
                copyIcon.Kind = LucideIconKind.Copy;
                copyIcon.Foreground = DshTheme.Brush(DshTheme.LabelTertiary);
            });
        };

        var toolsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { wrapBtn, copyBtn },
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 10, 10, 4),
        };
        Grid.SetColumn(langLabel, 0);
        Grid.SetColumn(toolsRow, 1);
        header.Children.Add(langLabel);
        header.Children.Add(toolsRow);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0.5),
            ClipToBounds = true,
            Child = new StackPanel
            {
                Spacing = 0,
                Children = { header, codeScroller },
            },
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        AutomationProperties.SetAutomationId(card, "DshDetailCodeBlock");
        return card;
    }

    // ── 轻量级多语言词法高亮（对齐 DSH 浅/深色语法配色）──────

    private enum TokenKind { Plain, Keyword, String, Number, Comment, Command, Flag, Property, Type }

    private static Color ResolveTokenColor(TokenKind kind) => (DshTheme.IsDark, kind) switch
    {
        (false, TokenKind.Comment) => Color.Parse("#8B949E"),
        (true, TokenKind.Comment) => Color.Parse("#6E7681"),
        (false, TokenKind.Keyword) => Color.Parse("#2563EB"),
        (true, TokenKind.Keyword) => Color.Parse("#79C0FF"),
        (false, TokenKind.String) => Color.Parse("#117F55"),
        (true, TokenKind.String) => Color.Parse("#7EE787"),
        (false, TokenKind.Command) => Color.Parse("#117F55"),
        (true, TokenKind.Command) => Color.Parse("#7EE787"),
        (false, TokenKind.Flag) => Color.Parse("#0550AE"),
        (true, TokenKind.Flag) => Color.Parse("#A5D6FF"),
        (false, TokenKind.Property) => Color.Parse("#0E7490"),
        (true, TokenKind.Property) => Color.Parse("#56D4DD"),
        (false, TokenKind.Number) => Color.Parse("#7C3AED"),
        (true, TokenKind.Number) => Color.Parse("#D2A8FF"),
        (false, TokenKind.Type) => Color.Parse("#B45309"),
        (true, TokenKind.Type) => Color.Parse("#FFA657"),
        _ => DshTheme.LabelPrimary,
    };

    private static readonly HashSet<string> CommonKeywords = new(StringComparer.Ordinal)
    {
        "const", "let", "var", "function", "return", "if", "else", "for", "while", "switch", "case", "break",
        "continue", "import", "export", "from", "default", "async", "await", "new", "try", "catch", "finally",
        "throw", "class", "interface", "type", "extends", "implements", "public", "private", "protected", "static",
        "readonly", "sealed", "record", "struct", "enum", "namespace", "using", "def", "lambda", "with", "as",
        "in", "not", "and", "or", "pass", "yield", "true", "false", "null", "undefined", "None", "True", "False",
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "UPDATE", "DELETE", "JOIN", "ORDER", "BY", "LIMIT",
    };

    private static readonly Regex GenericCodeRegex = new(
        @"(?<comment>//[^\n]*|#[^\n]*|/\*[\s\S]*?\*/)|(?<str>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|`(?:\\.|[^`\\])*`)|(?<flag>(?<=^|\s)--?[A-Za-z0-9][A-Za-z0-9_-]*)|(?<prop>""(?:\\.|[^""\\])*""(?=\s*:)|(?<=^|\n)[ \t]*[A-Za-z_][A-Za-z0-9_.-]*(?=\s*:))|(?<num>\b\d+(?:\.\d+)?\b)|(?<word>\b[A-Za-z_][A-Za-z0-9_]*\b)",
        RegexOptions.Compiled);

    private static List<(string Text, TokenKind Kind)> TokenizeCode(string lang, string code)
    {
        var lower = lang.ToLowerInvariant();
        if (lower is "bash" or "sh" or "zsh" or "shell" or "shellscript" or "console")
            return TokenizeShell(code);

        var tokens = new List<(string, TokenKind)>();
        var pos = 0;
        foreach (Match m in GenericCodeRegex.Matches(code))
        {
            if (m.Index > pos)
                tokens.Add((code[pos..m.Index], TokenKind.Plain));

            TokenKind kind;
            if (m.Groups["comment"].Success)
                kind = TokenKind.Comment;
            else if (m.Groups["prop"].Success)
                kind = TokenKind.Property;
            else if (m.Groups["str"].Success)
                kind = TokenKind.String;
            else if (m.Groups["flag"].Success)
                kind = TokenKind.Flag;
            else if (m.Groups["num"].Success)
                kind = TokenKind.Number;
            else if (m.Groups["word"].Success)
            {
                var w = m.Value;
                if (CommonKeywords.Contains(w))
                    kind = TokenKind.Keyword;
                else if (w.Length > 1 && char.IsUpper(w[0]) && w.Any(char.IsLower))
                    kind = TokenKind.Type;
                else
                    kind = TokenKind.Plain;
            }
            else
            {
                kind = TokenKind.Plain;
            }

            tokens.Add((m.Value, kind));
            pos = m.Index + m.Length;
        }
        if (pos < code.Length)
            tokens.Add((code[pos..], TokenKind.Plain));
        return tokens;
    }

    private static readonly Regex ShellTokenRegex = new(
        @"(?<comment>#[^\n]*)|(?<str>""(?:\\.|[^""\\])*""|'[^']*')|(?<var>\$\{[^}]+\}|\$[A-Za-z_][A-Za-z0-9_]*)|(?<flag>(?<=^|\s)--?[A-Za-z0-9][A-Za-z0-9_.-]*)|(?<op>&&|\|\||[|;>])|(?<word>[^\s""'#]+)",
        RegexOptions.Compiled);

    private static List<(string Text, TokenKind Kind)> TokenizeShell(string code)
    {
        var tokens = new List<(string, TokenKind)>();
        var lines = code.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var pos = 0;
            var expectCommand = true;
            foreach (Match m in ShellTokenRegex.Matches(line))
            {
                if (m.Index > pos)
                    tokens.Add((line[pos..m.Index], TokenKind.Plain));

                TokenKind kind;
                if (m.Groups["comment"].Success)
                    kind = TokenKind.Comment;
                else if (m.Groups["str"].Success)
                    kind = TokenKind.String;
                else if (m.Groups["var"].Success)
                    kind = TokenKind.Number;
                else if (m.Groups["flag"].Success)
                    kind = TokenKind.Flag;
                else if (m.Groups["op"].Success)
                {
                    kind = TokenKind.Keyword;
                    expectCommand = true;
                }
                else
                {
                    kind = expectCommand ? TokenKind.Command : TokenKind.String;
                    expectCommand = false;
                }

                tokens.Add((m.Value, kind));
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
                tokens.Add((line[pos..], TokenKind.Plain));
            if (i < lines.Length - 1)
                tokens.Add(("\n", TokenKind.Plain));
        }
        return tokens;
    }
}
