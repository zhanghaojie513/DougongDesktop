namespace DougongDesktop.Ui.Core;

/// <summary>右栏文档预览的渲染形态（P8e E7）。</summary>
public enum DocumentPreviewKind
{
    Markdown,
    Code,
    Image,
    PlainText,
    UnsupportedBinary,
    Error,
}

/// <summary>
/// 按文件路径与载荷属性判别预览形态与语法高亮语言（纯逻辑，零 UI 依赖）。
/// </summary>
public static class DocumentPreviewClassifier
{
    public static DocumentPreviewKind Classify(
        string? path,
        bool isBinary,
        bool hasImageContent,
        bool hasError)
    {
        if (hasError) return DocumentPreviewKind.Error;
        if (hasImageContent) return DocumentPreviewKind.Image;
        if (isBinary) return DocumentPreviewKind.UnsupportedBinary;

        var ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        if (ext is ".md" or ".markdown" or ".mdx")
            return DocumentPreviewKind.Markdown;

        if (LanguageForPath(path) is not null)
            return DocumentPreviewKind.Code;

        return DocumentPreviewKind.PlainText;
    }

    /// <summary>按扩展名/文件名映射到语法高亮语言标识符；纯文本返回 null。</summary>
    public static string? LanguageForPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var fileName = Path.GetFileName(path);
        if (fileName.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase)) return "dockerfile";
        if (fileName.Equals("Makefile", StringComparison.OrdinalIgnoreCase)) return "makefile";

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".cs" => "csharp",
            ".fs" or ".fsx" => "fsharp",
            ".ts" or ".mts" or ".cts" => "typescript",
            ".tsx" => "tsx",
            ".js" or ".mjs" or ".cjs" => "javascript",
            ".jsx" => "jsx",
            ".json" or ".jsonc" => "json",
            ".xml" or ".axaml" or ".xaml" or ".csproj" or ".props" or ".targets" or ".slnx" or ".svg" => "xml",
            ".yml" or ".yaml" => "yaml",
            ".toml" => "toml",
            ".py" => "python",
            ".rs" => "rust",
            ".go" => "go",
            ".java" => "java",
            ".kt" or ".kts" => "kotlin",
            ".swift" => "swift",
            ".c" or ".h" => "c",
            ".cpp" or ".cc" or ".cxx" or ".hpp" => "cpp",
            ".sh" or ".bash" or ".zsh" => "bash",
            ".ps1" => "powershell",
            ".css" or ".scss" or ".less" => "css",
            ".html" or ".htm" => "html",
            ".sql" => "sql",
            ".md" or ".markdown" or ".mdx" => "markdown",
            ".ini" or ".conf" or ".editorconfig" => "ini",
            ".diff" or ".patch" => "diff",
            _ => null,
        };
    }

    /// <summary>映射到 Arc <c>CodeEditor</c> / <c>DiffEditor</c> 使用的 Monaco 语言标识符。</summary>
    public static string EditorLanguageForPath(string? path) => LanguageForPath(path) switch
    {
        null or "" or "text" => "plaintext",
        "bash" => "shell",
        "tsx" => "typescript",
        "jsx" => "javascript",
        var lang => lang,
    };

    /// <summary>
    /// 解析可能带行号/列号的文件引用（例如 <c>src/Program.cs:42</c>、<c>src/Program.cs:42:10</c>、<c>src/Program.cs#L42</c>）。
    /// </summary>
    public static (string Path, int? Line, int? Column) ParseFileTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (string.Empty, null, null);
        var trimmed = raw.Trim();

        // #L42 或 #L42-L50
        var hashIdx = trimmed.LastIndexOf("#L", StringComparison.OrdinalIgnoreCase);
        if (hashIdx > 0)
        {
            var tail = trimmed[(hashIdx + 2)..];
            var dash = tail.IndexOf('-');
            if (dash > 0) tail = tail[..dash];
            if (int.TryParse(tail, out var hashLine) && hashLine > 0)
                return (trimmed[..hashIdx], hashLine, null);
        }

        // path:line 或 path:line:col（保护 Windows 盘符 C:\...）
        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon > 1 && int.TryParse(trimmed[(lastColon + 1)..], out var num1) && num1 > 0)
        {
            var beforeLast = trimmed[..lastColon];
            var prevColon = beforeLast.LastIndexOf(':');
            if (prevColon > 1 && int.TryParse(beforeLast[(prevColon + 1)..], out var num2) && num2 > 0)
                return (beforeLast[..prevColon], num2, num1);
            return (beforeLast, num1, null);
        }

        return (trimmed, null, null);
    }

    /// <summary>将字节数格式化为紧凑可读大小。</summary>
    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.##} MB";
    }
}
