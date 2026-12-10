using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>
/// DSH 兼容的 SemVer 2.0.0 解析与范围求值器（用于 <c>engines.dsh</c> 兼容性判定与版本降序排序）。
/// 不依赖任何外部包，零 SDK 引用。
/// </summary>
public readonly record struct DshSemVer(
    int Major,
    int Minor,
    int Patch,
    string? Prerelease,
    string? Build,
    string Raw) : IComparable<DshSemVer>
{
    private static readonly Regex SemVerRegex = new(
        @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public static bool TryParse(string? text, out DshSemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        var m = SemVerRegex.Match(s);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;

        var pre = m.Groups[4].Success ? m.Groups[4].Value : null;
        if (pre is not null)
        {
            foreach (var part in pre.Split('.'))
            {
                if (part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit))
                    return false;
            }
        }

        var build = m.Groups[5].Success ? m.Groups[5].Value : null;
        version = new DshSemVer(major, minor, patch, pre, build, s);
        return true;
    }

    public int CompareTo(DshSemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease) return 1;
        if (!other.IsPrerelease) return -1;

        var a = Prerelease!.Split('.');
        var b = other.Prerelease!.Split('.');
        var len = Math.Min(a.Length, b.Length);
        for (var i = 0; i < len; i++)
        {
            var aNum = ulong.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var av);
            var bNum = ulong.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var bv);
            if (aNum && bNum)
            {
                c = av.CompareTo(bv);
                if (c != 0) return c;
            }
            else if (aNum != bNum)
            {
                return aNum ? -1 : 1;
            }
            else
            {
                c = StringComparer.Ordinal.Compare(a[i], b[i]);
                if (c != 0) return c;
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    /// <summary>评估 <paramref name="runtime"/> 是否满足 npm/SemVer 范围表达式 <paramref name="range"/>。</summary>
    public static bool SatisfiesRange(DshSemVer runtime, string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return true;
        var trimmed = range.Trim();
        if (trimmed is "*" or "x" or "X") return true;

        var branches = trimmed.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (branches.Length == 0) return false;

        foreach (var branch in branches)
        {
            if (SatisfiesAndClause(runtime, branch))
                return true;
        }
        return false;
    }

    private static bool SatisfiesAndClause(DshSemVer runtime, string clause)
    {
        // 支持连字符区间：a - b
        var hyphenParts = clause.Split(" - ", StringSplitOptions.TrimEntries);
        if (hyphenParts.Length == 2)
        {
            return TryParsePartial(hyphenParts[0], out var low)
                   && TryParsePartial(hyphenParts[1], out var high)
                   && runtime.CompareTo(low) >= 0
                   && runtime.CompareTo(high) <= 0;
        }

        var tokens = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.Trim();
            if (token is "*" or "x" or "X") continue;

            if (token.StartsWith(">=", StringComparison.Ordinal))
            {
                if (!TryParsePartial(token[2..], out var v) || runtime.CompareTo(v) < 0) return false;
            }
            else if (token.StartsWith("<=", StringComparison.Ordinal))
            {
                if (!TryParsePartial(token[2..], out var v) || runtime.CompareTo(v) > 0) return false;
            }
            else if (token.StartsWith('>'))
            {
                if (!TryParsePartial(token[1..], out var v) || runtime.CompareTo(v) <= 0) return false;
            }
            else if (token.StartsWith('<'))
            {
                if (!TryParsePartial(token[1..], out var v) || runtime.CompareTo(v) >= 0) return false;
            }
            else if (token.StartsWith('='))
            {
                if (!TryParsePartial(token[1..], out var v) || runtime.CompareTo(v) != 0) return false;
            }
            else if (token.StartsWith('^'))
            {
                if (!TryParsePartial(token[1..], out var v)) return false;
                if (runtime.CompareTo(v) < 0) return false;
                var upper = v.Major > 0
                    ? new DshSemVer(v.Major + 1, 0, 0, null, null, "")
                    : v.Minor > 0
                        ? new DshSemVer(0, v.Minor + 1, 0, null, null, "")
                        : new DshSemVer(0, 0, v.Patch + 1, null, null, "");
                if (runtime.CompareTo(upper) >= 0) return false;
            }
            else if (token.StartsWith('~'))
            {
                if (!TryParsePartial(token[1..], out var v)) return false;
                if (runtime.CompareTo(v) < 0) return false;
                var upper = new DshSemVer(v.Major, v.Minor + 1, 0, null, null, "");
                if (runtime.CompareTo(upper) >= 0) return false;
            }
            else
            {
                if (!TryParsePartial(token, out var v) || runtime.CompareTo(v) != 0) return false;
            }
        }

        return true;
    }

    private static bool TryParsePartial(string text, out DshSemVer version)
    {
        var s = text.Trim().TrimStart('v', 'V');
        if (TryParse(s, out version)) return true;

        var parts = s.Split('.');
        if (parts.Length == 1 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var maj))
        {
            version = new DshSemVer(maj, 0, 0, null, null, s);
            return true;
        }
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out maj)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var min))
        {
            version = new DshSemVer(maj, min, 0, null, null, s);
            return true;
        }
        return false;
    }
}

/// <summary>DSH LocalizedText（纯字符串或以小写语言代码为键的字典，对象形式必须包含 <c>en</c>）。</summary>
public sealed class DshLocalizedText
{
    public string? Literal { get; }
    public IReadOnlyDictionary<string, string>? Translations { get; }

    public DshLocalizedText(string literal) => Literal = literal;
    public DshLocalizedText(IReadOnlyDictionary<string, string> translations) => Translations = translations;

    public string Resolve(string language)
    {
        if (Literal is not null) return Literal;
        if (Translations is null || Translations.Count == 0) return string.Empty;

        var normalized = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim().ToLowerInvariant();
        if (Translations.TryGetValue(normalized, out var exact)) return exact;
        var dash = normalized.IndexOf('-');
        if (dash > 0 && Translations.TryGetValue(normalized[..dash], out var baseLang)) return baseLang;
        if (Translations.TryGetValue("en", out var en)) return en;
        return Translations.Values.First();
    }

    public IEnumerable<string> AllTexts()
    {
        if (Literal is not null)
        {
            yield return Literal;
            yield break;
        }
        if (Translations is not null)
        {
            foreach (var v in Translations.Values)
                yield return v;
        }
    }
}

public sealed record ParsedDshMarketDeclaration(string Id, DshLocalizedText Title);
public sealed record ParsedDshMarketSortKey(string Id, DshLocalizedText Title, string Order);

public sealed record ParsedDshMarketVersion(
    DshSemVer SemVer,
    long PublishTimestamp,
    DshMarketSourceInfo Source,
    string? EnginesDsh);

public sealed record ParsedDshMarketPlugin(
    string Name,
    DshLocalizedText? Title,
    DshLocalizedText? Description,
    string? Icon,
    string? Author,
    string? Homepage,
    DshMarketRepositoryInfo? Repository,
    string? Category,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Labels,
    IReadOnlyDictionary<string, double> SortKeys,
    IReadOnlyList<ParsedDshMarketVersion> Versions);

public sealed record ParsedDshMarketIndex(
    DshLocalizedText Title,
    DshLocalizedText? Description,
    IReadOnlyDictionary<string, ParsedDshMarketDeclaration> Categories,
    IReadOnlyDictionary<string, ParsedDshMarketDeclaration> Labels,
    IReadOnlyDictionary<string, ParsedDshMarketSortKey> SortKeys,
    IReadOnlyList<ParsedDshMarketPlugin> Plugins);

/// <summary>
/// DSH <c>format: 1</c> 插件索引严格校验与解析器，对齐 <c>@deepseek-ai/dsh-plugin-market-index</c>。
/// 任意规则违例拒绝整份索引并返回精确 JSON 路径。
/// </summary>
public static class DshMarketIndexValidator
{
    private const int MaxInlineIconBytes = 32 * 1024;

    private static readonly Regex NpmPackageNameRegex = new(
        @"^(?:@[a-z0-9-~][a-z0-9-._~]*/)?[a-z0-9-~][a-z0-9-._~]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CommitShaRegex = new(
        @"^[0-9a-f]{40}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LocaleKeyRegex = new(
        @"^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static (ParsedDshMarketIndex? Index, string? Error) Parse(string json, string indexUrl)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, "$: 索引内容为空。");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException ex)
        {
            return (null, $"$: JSON 解析失败（{ex.Message}）。");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, "$: 索引根节点必须是 JSON 对象。");

            if (!root.TryGetProperty("format", out var formatEl)
                || formatEl.ValueKind != JsonValueKind.Number
                || !formatEl.TryGetInt32(out var format)
                || format != 1)
            {
                return (null, "$.format: 必须是数字 1。");
            }

            if (!root.TryGetProperty("title", out var titleEl))
                return (null, "$.title: 缺少必填字段。");
            var (title, titleErr) = ParseLocalizedText(titleEl, "$.title");
            if (titleErr is not null || title is null) return (null, titleErr);

            DshLocalizedText? description = null;
            if (root.TryGetProperty("description", out var descEl) && descEl.ValueKind != JsonValueKind.Null)
            {
                var (desc, descErr) = ParseLocalizedText(descEl, "$.description");
                if (descErr is not null) return (null, descErr);
                description = desc;
            }

            var categories = new Dictionary<string, ParsedDshMarketDeclaration>(StringComparer.Ordinal);
            var labels = new Dictionary<string, ParsedDshMarketDeclaration>(StringComparer.Ordinal);
            var sortKeys = new Dictionary<string, ParsedDshMarketSortKey>(StringComparer.Ordinal);

            if (root.TryGetProperty("metadata", out var metaEl) && metaEl.ValueKind != JsonValueKind.Null)
            {
                if (metaEl.ValueKind != JsonValueKind.Object)
                    return (null, "$.metadata: 必须是对象。");

                if (metaEl.TryGetProperty("categories", out var catEl) && catEl.ValueKind != JsonValueKind.Null)
                {
                    var err = ParseDeclarations(catEl, "$.metadata.categories", categories);
                    if (err is not null) return (null, err);
                }
                if (metaEl.TryGetProperty("labels", out var lblEl) && lblEl.ValueKind != JsonValueKind.Null)
                {
                    var err = ParseDeclarations(lblEl, "$.metadata.labels", labels);
                    if (err is not null) return (null, err);
                }
                if (metaEl.TryGetProperty("sortKeys", out var skEl) && skEl.ValueKind != JsonValueKind.Null)
                {
                    var err = ParseSortKeyDeclarations(skEl, "$.metadata.sortKeys", sortKeys);
                    if (err is not null) return (null, err);
                }
            }

            if (!root.TryGetProperty("plugins", out var pluginsEl) || pluginsEl.ValueKind != JsonValueKind.Array)
                return (null, "$.plugins: 必须是数组。");

            var plugins = new List<ParsedDshMarketPlugin>();
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            var idx = 0;

            foreach (var pEl in pluginsEl.EnumerateArray())
            {
                var path = $"$.plugins[{idx++}]";
                var (plugin, pErr) = ParsePlugin(pEl, path, indexUrl, categories, labels, sortKeys);
                if (pErr is not null || plugin is null) return (null, pErr);

                if (!seenNames.Add(plugin.Name))
                    return (null, $"{path}.name: 插件名 '{plugin.Name}' 在索引内重复。");

                plugins.Add(plugin);
            }

            return (new ParsedDshMarketIndex(title, description, categories, labels, sortKeys, plugins), null);
        }
    }

    private static (DshLocalizedText? Value, string? Error) ParseLocalizedText(JsonElement el, string path)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (string.IsNullOrWhiteSpace(s))
                return (null, $"{path}: 文本不能为空。");
            return (new DshLocalizedText(s), null);
        }

        if (el.ValueKind != JsonValueKind.Object)
            return (null, $"{path}: 必须是字符串或语言映射对象。");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in el.EnumerateObject())
        {
            if (!LocaleKeyRegex.IsMatch(prop.Name))
                return (null, $"{path}.{prop.Name}: 语言代码必须为小写 BCP-47（如 en、zh）。");
            if (prop.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.Value.GetString()))
                return (null, $"{path}.{prop.Name}: 翻译文案必须是非空字符串。");
            map[prop.Name] = prop.Value.GetString()!;
        }

        if (!map.ContainsKey("en"))
            return (null, $"{path}: 语言映射对象必须包含 'en' 键。");

        return (new DshLocalizedText(map), null);
    }

    private static string? ParseDeclarations(
        JsonElement el, string path, Dictionary<string, ParsedDshMarketDeclaration> sink)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return $"{path}: 必须是对象。";

        foreach (var prop in el.EnumerateObject())
        {
            var itemPath = $"{path}.{prop.Name}";
            if (string.IsNullOrWhiteSpace(prop.Name))
                return $"{itemPath}: 标识不能为空。";
            if (prop.Value.ValueKind != JsonValueKind.Object || !prop.Value.TryGetProperty("title", out var tEl))
                return $"{itemPath}: 必须包含 title 字段。";
            var (t, err) = ParseLocalizedText(tEl, $"{itemPath}.title");
            if (err is not null || t is null) return err;
            sink[prop.Name] = new ParsedDshMarketDeclaration(prop.Name, t);
        }

        return null;
    }

    private static string? ParseSortKeyDeclarations(
        JsonElement el, string path, Dictionary<string, ParsedDshMarketSortKey> sink)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return $"{path}: 必须是对象。";

        foreach (var prop in el.EnumerateObject())
        {
            var itemPath = $"{path}.{prop.Name}";
            if (prop.Value.ValueKind != JsonValueKind.Object || !prop.Value.TryGetProperty("title", out var tEl))
                return $"{itemPath}: 必须包含 title 字段。";
            var (t, err) = ParseLocalizedText(tEl, $"{itemPath}.title");
            if (err is not null || t is null) return err;

            if (!prop.Value.TryGetProperty("order", out var oEl) || oEl.ValueKind != JsonValueKind.String)
                return $"{itemPath}.order: 必须是 'asc' 或 'desc'。";
            var order = oEl.GetString();
            if (order is not ("asc" or "desc"))
                return $"{itemPath}.order: 必须是 'asc' 或 'desc'，实际为 '{order}'。";

            sink[prop.Name] = new ParsedDshMarketSortKey(prop.Name, t, order);
        }

        return null;
    }

    private static (ParsedDshMarketPlugin? Plugin, string? Error) ParsePlugin(
        JsonElement el,
        string path,
        string indexUrl,
        IReadOnlyDictionary<string, ParsedDshMarketDeclaration> declaredCategories,
        IReadOnlyDictionary<string, ParsedDshMarketDeclaration> declaredLabels,
        IReadOnlyDictionary<string, ParsedDshMarketSortKey> declaredSortKeys)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return (null, $"{path}: 必须是对象。");

        if (!el.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
            return (null, $"{path}.name: 缺少必填的 npm 包名。");
        var name = nameEl.GetString()?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 214 || !NpmPackageNameRegex.IsMatch(name))
            return (null, $"{path}.name: 无效的 npm 包名 '{name}'。");

        DshLocalizedText? title = null;
        if (el.TryGetProperty("title", out var titleEl) && titleEl.ValueKind != JsonValueKind.Null)
        {
            var (t, err) = ParseLocalizedText(titleEl, $"{path}.title");
            if (err is not null) return (null, err);
            title = t;
        }

        DshLocalizedText? description = null;
        if (el.TryGetProperty("description", out var descEl) && descEl.ValueKind != JsonValueKind.Null)
        {
            var (d, err) = ParseLocalizedText(descEl, $"{path}.description");
            if (err is not null) return (null, err);
            description = d;
        }

        string? icon = null;
        if (el.TryGetProperty("icon", out var iconEl) && iconEl.ValueKind != JsonValueKind.Null)
        {
            if (iconEl.ValueKind != JsonValueKind.String)
                return (null, $"{path}.icon: 必须是字符串。");
            var (resolvedIcon, iconErr) = ValidateAndResolveIcon(iconEl.GetString()!, indexUrl, $"{path}.icon");
            if (iconErr is not null) return (null, iconErr);
            icon = resolvedIcon;
        }

        string? author = null;
        if (el.TryGetProperty("author", out var authorEl) && authorEl.ValueKind != JsonValueKind.Null)
        {
            if (authorEl.ValueKind != JsonValueKind.String)
                return (null, $"{path}.author: 必须是字符串。");
            author = authorEl.GetString();
        }

        string? homepage = null;
        if (el.TryGetProperty("homepage", out var hpEl) && hpEl.ValueKind != JsonValueKind.Null)
        {
            if (hpEl.ValueKind != JsonValueKind.String || !IsValidWebUrl(hpEl.GetString()!, allowHttp: true, allowFragment: true))
                return (null, $"{path}.homepage: 必须是有效的 http(s) URL 且不含凭据。");
            homepage = hpEl.GetString();
        }

        DshMarketRepositoryInfo? repository = null;
        if (el.TryGetProperty("repository", out var repoEl) && repoEl.ValueKind != JsonValueKind.Null)
        {
            if (repoEl.ValueKind != JsonValueKind.Object
                || !repoEl.TryGetProperty("url", out var rUrlEl)
                || rUrlEl.ValueKind != JsonValueKind.String
                || !IsValidWebUrl(rUrlEl.GetString()!, allowHttp: true, allowFragment: false))
                return (null, $"{path}.repository.url: 必须是无凭据和片段的 http(s) URL。");

            string? dir = null;
            if (repoEl.TryGetProperty("directory", out var dirEl) && dirEl.ValueKind != JsonValueKind.Null)
            {
                if (dirEl.ValueKind != JsonValueKind.String || !IsSafeRelativePosixPath(dirEl.GetString()!))
                    return (null, $"{path}.repository.directory: 必须是安全的相对 POSIX 路径。");
                dir = dirEl.GetString();
            }

            repository = new DshMarketRepositoryInfo(rUrlEl.GetString()!, dir);
        }

        string? category = null;
        var keywords = new List<string>();
        var pluginLabels = new List<string>();
        var pluginSortKeys = new Dictionary<string, double>(StringComparer.Ordinal);

        if (el.TryGetProperty("metadata", out var pMetaEl) && pMetaEl.ValueKind != JsonValueKind.Null)
        {
            if (pMetaEl.ValueKind != JsonValueKind.Object)
                return (null, $"{path}.metadata: 必须是对象。");

            if (pMetaEl.TryGetProperty("category", out var cEl) && cEl.ValueKind != JsonValueKind.Null)
            {
                if (cEl.ValueKind != JsonValueKind.String || !declaredCategories.ContainsKey(cEl.GetString()!))
                    return (null, $"{path}.metadata.category: 分类 '{cEl}' 未在根级 metadata.categories 中声明。");
                category = cEl.GetString();
            }

            if (pMetaEl.TryGetProperty("keywords", out var kwEl) && kwEl.ValueKind != JsonValueKind.Null)
            {
                if (kwEl.ValueKind != JsonValueKind.Array)
                    return (null, $"{path}.metadata.keywords: 必须是字符串数组。");
                foreach (var k in kwEl.EnumerateArray())
                {
                    if (k.ValueKind != JsonValueKind.String)
                        return (null, $"{path}.metadata.keywords: 元素必须是字符串。");
                    var s = k.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) keywords.Add(s);
                }
            }

            if (pMetaEl.TryGetProperty("labels", out var lEl) && lEl.ValueKind != JsonValueKind.Null)
            {
                if (lEl.ValueKind != JsonValueKind.Array)
                    return (null, $"{path}.metadata.labels: 必须是字符串数组。");
                foreach (var l in lEl.EnumerateArray())
                {
                    if (l.ValueKind != JsonValueKind.String || !declaredLabels.ContainsKey(l.GetString()!))
                        return (null, $"{path}.metadata.labels: 标签 '{l}' 未在根级 metadata.labels 中声明。");
                    pluginLabels.Add(l.GetString()!);
                }
            }

            if (pMetaEl.TryGetProperty("sortKeys", out var skEl) && skEl.ValueKind != JsonValueKind.Null)
            {
                if (skEl.ValueKind != JsonValueKind.Object)
                    return (null, $"{path}.metadata.sortKeys: 必须是对象。");
                foreach (var prop in skEl.EnumerateObject())
                {
                    if (!declaredSortKeys.ContainsKey(prop.Name))
                        return (null, $"{path}.metadata.sortKeys.{prop.Name}: 排序键未在根级 metadata.sortKeys 中声明。");
                    if (prop.Value.ValueKind == JsonValueKind.Null) continue;
                    if (prop.Value.ValueKind != JsonValueKind.Number
                        || !prop.Value.TryGetDouble(out var num)
                        || !double.IsFinite(num))
                        return (null, $"{path}.metadata.sortKeys.{prop.Name}: 必须是有限数值或 null。");
                    pluginSortKeys[prop.Name] = num;
                }
            }
        }

        if (!el.TryGetProperty("versions", out var versEl) || versEl.ValueKind != JsonValueKind.Array)
            return (null, $"{path}.versions: 必须是数组。");

        var versions = new List<ParsedDshMarketVersion>();
        var seenVers = new HashSet<string>(StringComparer.Ordinal);
        var vIdx = 0;

        foreach (var vEl in versEl.EnumerateArray())
        {
            var vPath = $"{path}.versions[{vIdx++}]";
            var (v, vErr) = ParseVersion(vEl, vPath);
            if (vErr is not null || v is null) return (null, vErr);
            if (!seenVers.Add(v.SemVer.Raw))
                return (null, $"{vPath}.version: 版本 '{v.SemVer.Raw}' 在插件 '{name}' 内重复。");
            versions.Add(v);
        }

        if (versions.Count == 0)
            return (null, $"{path}.versions: 至少需要列出一个版本。");

        versions.Sort((a, b) => b.SemVer.CompareTo(a.SemVer));

        return (new ParsedDshMarketPlugin(
            Name: name,
            Title: title,
            Description: description,
            Icon: icon,
            Author: author,
            Homepage: homepage,
            Repository: repository,
            Category: category,
            Keywords: keywords,
            Labels: pluginLabels,
            SortKeys: pluginSortKeys,
            Versions: versions), null);
    }

    private static (ParsedDshMarketVersion? Version, string? Error) ParseVersion(JsonElement el, string path)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return (null, $"{path}: 必须是对象。");

        if (!el.TryGetProperty("version", out var vEl)
            || vEl.ValueKind != JsonValueKind.String
            || !DshSemVer.TryParse(vEl.GetString(), out var semVer))
            return (null, $"{path}.version: 必须是精确的 SemVer 版本号。");

        if (!el.TryGetProperty("publishTimestamp", out var tsEl)
            || tsEl.ValueKind != JsonValueKind.Number
            || !tsEl.TryGetInt64(out var ts)
            || ts < 0)
            return (null, $"{path}.publishTimestamp: 必须是非负 Unix 秒时间戳。");

        if (!el.TryGetProperty("source", out var srcEl) || srcEl.ValueKind != JsonValueKind.Object)
            return (null, $"{path}.source: 必须是对象。");
        if (!srcEl.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
            return (null, $"{path}.source.type: 必须是 'npm' 或 'git'。");

        var srcType = typeEl.GetString();
        DshMarketSourceInfo source;
        if (srcType == "npm")
        {
            string? registry = null;
            if (srcEl.TryGetProperty("registry", out var regEl) && regEl.ValueKind != JsonValueKind.Null)
            {
                if (regEl.ValueKind != JsonValueKind.String
                    || !IsValidWebUrl(regEl.GetString()!, allowHttp: true, allowFragment: false))
                    return (null, $"{path}.source.registry: 必须是无凭据和片段的 http(s) URL。");
                registry = regEl.GetString();
            }
            source = new DshMarketSourceInfo("npm", Registry: registry);
        }
        else if (srcType == "git")
        {
            if (!srcEl.TryGetProperty("url", out var gUrlEl)
                || gUrlEl.ValueKind != JsonValueKind.String
                || !IsValidWebUrl(gUrlEl.GetString()!, allowHttp: false, allowFragment: false))
                return (null, $"{path}.source.url: Git 来源必须是规范的 https URL 且不含凭据或片段。");

            if (!srcEl.TryGetProperty("commit", out var cEl)
                || cEl.ValueKind != JsonValueKind.String
                || !CommitShaRegex.IsMatch(cEl.GetString()!))
                return (null, $"{path}.source.commit: 必须是 40 位小写十六进制 SHA。");

            string? subPath = null;
            if (srcEl.TryGetProperty("path", out var spEl) && spEl.ValueKind != JsonValueKind.Null)
            {
                if (spEl.ValueKind != JsonValueKind.String || !IsSafeRelativePosixPath(spEl.GetString()!))
                    return (null, $"{path}.source.path: 必须是安全的相对 POSIX 目录路径。");
                subPath = spEl.GetString();
            }

            source = new DshMarketSourceInfo("git", Url: gUrlEl.GetString(), Commit: cEl.GetString(), Path: subPath);
        }
        else
        {
            return (null, $"{path}.source.type: 不支持的来源类型 '{srcType}'（仅支持 npm 或 git）。");
        }

        string? enginesDsh = null;
        if (el.TryGetProperty("engines", out var engEl) && engEl.ValueKind != JsonValueKind.Null)
        {
            if (engEl.ValueKind != JsonValueKind.Object)
                return (null, $"{path}.engines: 必须是对象。");
            if (engEl.TryGetProperty("dsh", out var dshEl) && dshEl.ValueKind != JsonValueKind.Null)
            {
                if (dshEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(dshEl.GetString()))
                    return (null, $"{path}.engines.dsh: 必须是非空 SemVer 范围字符串。");
                enginesDsh = dshEl.GetString()!.Trim();
            }
        }

        return (new ParsedDshMarketVersion(semVer, ts, source, enginesDsh), null);
    }

    private static (string? Icon, string? Error) ValidateAndResolveIcon(string raw, string indexUrl, string path)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (null, $"{path}: 图标地址不能为空。");

        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = raw.IndexOf(',');
            if (comma < 0) return (null, $"{path}: 无效的 data URL。");
            var header = raw[..comma].ToLowerInvariant();
            if (!(header.Contains("image/svg+xml") || header.Contains("image/png")
                  || header.Contains("image/jpeg") || header.Contains("image/webp"))
                || !header.Contains(";base64"))
                return (null, $"{path}: 内联图标仅支持 SVG/PNG/JPEG/WebP 的 base64 data URL。");

            var payload = raw[(comma + 1)..];
            try
            {
                var bytes = Convert.FromBase64String(payload);
                if (bytes.Length > MaxInlineIconBytes)
                    return (null, $"{path}: 内联图标超出 32 KiB 限制。");
            }
            catch (FormatException)
            {
                return (null, $"{path}: 内联图标 base64 编码无效。");
            }
            return (raw, null);
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var abs))
        {
            if (!string.IsNullOrEmpty(abs.UserInfo) || !string.IsNullOrEmpty(abs.Fragment))
                return (null, $"{path}: 图标 URL 不能包含凭据或片段。");
            if (abs.Scheme is not ("http" or "https"))
                return (null, $"{path}: 图标 URL 仅允许 http(s)。");

            if (Uri.TryCreate(indexUrl, UriKind.Absolute, out var idxUri)
                && idxUri.Scheme is "http" or "https"
                && !string.Equals(abs.GetLeftPart(UriPartial.Authority), idxUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
                && abs.Scheme != "https")
            {
                return (null, $"{path}: 跨源绝对图标 URL 必须使用 https。");
            }

            return (abs.AbsoluteUri, null);
        }

        if (Uri.TryCreate(indexUrl, UriKind.Absolute, out var baseUri) && baseUri.Scheme is "http" or "https")
        {
            if (Uri.TryCreate(baseUri, raw, out var resolved))
                return (resolved.AbsoluteUri, null);
        }

        return (null, $"{path}: 无法相对于索引 URL 解析相对图标 '{raw}'。");
    }

    internal static bool IsValidWebUrl(string url, bool allowHttp, bool allowFragment)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "http" && !allowHttp) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!allowFragment && !string.IsNullOrEmpty(uri.Fragment)) return false;
        return true;
    }

    internal static bool IsSafeRelativePosixPath(string rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return false;
        if (rel.StartsWith('/') || rel.Contains('\\') || rel.Contains('\0')) return false;
        foreach (var seg in rel.Split('/'))
        {
            if (seg is "" or "." or "..") return false;
        }
        return true;
    }
}

/// <summary>
/// DSH 插件市场索引服务（L1）：管理用户配置的 DSH <c>format: 1</c> 索引源、缓存解析、CJK 模糊搜索、版本兼容性投影与详情文档读取。
/// 零 Dougong SDK 依赖，可独立测试。
/// </summary>
public sealed class DshMarketService : IDisposable
{
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(10);
    public const string DefaultRuntimeCompatibilityVersion = "0.2.3";
    private const long MaxIndexBytes = 128L * 1024 * 1024;
    private const int MaxDetailBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions StoreJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly string[] DefaultNpmFileCdns = ["jsdelivr", "unpkg", "npmmirror"];

    private readonly string _profileDirectory;
    private readonly string _indexesFilePath;
    private readonly DshSemVer _runtimeVersion;
    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<string>>? _customFetcher;
    private readonly Func<string, CancellationToken, Task<string?>>? _customTextFetcher;
    private readonly object _storeGate = new();
    private readonly ConcurrentDictionary<string, CachedIndexEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string?> _lastErrors = new(StringComparer.Ordinal);

    private sealed record CachedIndexEntry(ParsedDshMarketIndex Index, DateTimeOffset FetchedAt);
    private sealed record PersistedMarketIndexes(IReadOnlyList<string> Urls);

    public string ProfileDirectory => _profileDirectory;
    public DshSemVer RuntimeVersion => _runtimeVersion;

    public DshMarketService(
        string? profileDirectory = null,
        string? runtimeCompatibilityVersion = null,
        Func<string, CancellationToken, Task<string>>? customFetcher = null,
        Func<string, CancellationToken, Task<string?>>? customTextFetcher = null)
    {
        _profileDirectory = ResolveProfileDirectory(profileDirectory);
        _indexesFilePath = Path.Combine(_profileDirectory, "market-indexes.json");
        _runtimeVersion = DshSemVer.TryParse(runtimeCompatibilityVersion ?? DefaultRuntimeCompatibilityVersion, out var v)
            ? v
            : new DshSemVer(0, 2, 3, null, null, DefaultRuntimeCompatibilityVersion);
        _customFetcher = customFetcher;
        _customTextFetcher = customTextFetcher;

        // DSH 规范：直接 JSON 索引不接受重定向（防止中间人跳转到不可信源）
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DougongDesktop-DshMarket/1.0");
    }

    public static string ResolveProfileDirectory(string? explicitDir = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return Path.GetFullPath(explicitDir);

        var env = Environment.GetEnvironmentVariable("DOUGONG_DSH_PROFILE_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(env.Trim());

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".dougong-desktop", "dsh-profile");
    }

    /// <summary>校验并规范化索引源 URL（支持 http(s) JSON 与 git+https / git+ssh 仓库）。</summary>
    public static (string? Normalized, string? Error) ValidateIndexUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return (null, "索引源 URL 不能为空。");

        var s = rawUrl.Trim();
        if (s.StartsWith("git+https://", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("git+ssh://", StringComparison.OrdinalIgnoreCase))
        {
            if (s.Contains('#'))
                return (null, "Git 索引源不能包含 '#' 片段，请使用 ?ref=<branch-or-sha>&path=<file>。");
            return (s, null);
        }

        if (!DshMarketIndexValidator.IsValidWebUrl(s, allowHttp: true, allowFragment: false))
            return (null, "索引源必须是无凭据、无 '#' 片段的 http(s):// 或 git+https:// / git+ssh:// URL。");

        return (s, null);
    }

    public IReadOnlyList<string> LoadConfiguredUrls()
    {
        lock (_storeGate)
        {
            if (!File.Exists(_indexesFilePath)) return [];
            try
            {
                var persisted = JsonSerializer.Deserialize<PersistedMarketIndexes>(
                    File.ReadAllText(_indexesFilePath), StoreJson);
                return persisted?.Urls?
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray() ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public (IReadOnlyList<DshMarketIndexSummary> Indexes, string? Error) SetConfiguredUrls(
        IReadOnlyList<string> rawUrls, string language = "zh")
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in rawUrls)
        {
            var (url, err) = ValidateIndexUrl(raw);
            if (err is not null || url is null)
                return (ListIndexes(language), $"无效的索引源 '{raw}'：{err}");
            if (!seen.Add(url))
                return (ListIndexes(language), $"索引源重复：'{url}'。");
            normalized.Add(url);
        }

        lock (_storeGate)
        {
            Directory.CreateDirectory(_profileDirectory);
            var tmp = _indexesFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new PersistedMarketIndexes(normalized), StoreJson), Encoding.UTF8);
            File.Move(tmp, _indexesFilePath, overwrite: true);
        }

        // 清理已移除源的缓存与错误记录
        foreach (var cachedKey in _cache.Keys.ToArray())
        {
            if (!seen.Contains(cachedKey))
                _cache.TryRemove(cachedKey, out _);
        }
        foreach (var errKey in _lastErrors.Keys.ToArray())
        {
            if (!seen.Contains(errKey))
                _lastErrors.TryRemove(errKey, out _);
        }

        return (ListIndexes(language), null);
    }

    /// <summary>列出已配置索引源及其缓存标题与最近一次错误（绝不主动发起网络请求）。</summary>
    public IReadOnlyList<DshMarketIndexSummary> ListIndexes(string language = "zh")
    {
        var urls = LoadConfiguredUrls();
        var list = new List<DshMarketIndexSummary>(urls.Count);
        foreach (var url in urls)
        {
            _cache.TryGetValue(url, out var cached);
            _lastErrors.TryGetValue(url, out var err);
            list.Add(new DshMarketIndexSummary(
                Url: url,
                Title: cached?.Index.Title.Resolve(language),
                Description: cached?.Index.Description?.Resolve(language),
                FetchedAt: cached?.FetchedAt,
                Error: err,
                PluginCount: cached?.Index.Plugins.Count ?? 0));
        }
        return list;
    }

    /// <summary>
    /// 在指定已配置索引源中搜索、筛选、排序并分页返回插件列表。
    /// 只访问已配置的索引源，不获取任意外部地址。
    /// </summary>
    public async Task<DshMarketSearchResultEvent> SearchAsync(
        SearchDshMarketCommand query,
        Func<string, (string? InstalledVersion, bool Provided)>? installLookup = null,
        Func<string, string, bool>? isExempt = null,
        long sequence = 0,
        CancellationToken ct = default)
    {
        var configured = LoadConfiguredUrls();
        if (!configured.Contains(query.IndexUrl, StringComparer.Ordinal))
        {
            return new DshMarketSearchResultEvent
            {
                Sequence = sequence,
                RequestId = query.RequestId,
                IndexUrl = query.IndexUrl,
                Error = $"未配置的索引源：{query.IndexUrl}",
            };
        }

        var (entry, fetchErr) = await GetOrFetchIndexAsync(query.IndexUrl, query.Refresh, ct).ConfigureAwait(false);
        if (fetchErr is not null || entry is null)
        {
            return new DshMarketSearchResultEvent
            {
                Sequence = sequence,
                RequestId = query.RequestId,
                IndexUrl = query.IndexUrl,
                Error = fetchErr ?? "无法读取插件索引。",
            };
        }

        var index = entry.Index;
        var lang = string.IsNullOrWhiteSpace(query.Language) ? "zh" : query.Language;
        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit <= 0 ? 30 : query.Limit, 1, 100);

        // 1. 过滤（分类 + 标签 AND）
        var filtered = new List<(ParsedDshMarketPlugin Plugin, int OriginalIndex, double Score)>();
        var queryTokens = TokenizeQuery(query.Text);

        for (var i = 0; i < index.Plugins.Count; i++)
        {
            var p = index.Plugins[i];

            if (!string.IsNullOrWhiteSpace(query.Category)
                && !string.Equals(p.Category, query.Category, StringComparison.Ordinal))
                continue;

            if (query.Labels is { Count: > 0 })
            {
                var hasAll = true;
                foreach (var reqLabel in query.Labels)
                {
                    if (!p.Labels.Contains(reqLabel, StringComparer.Ordinal))
                    {
                        hasAll = false;
                        break;
                    }
                }
                if (!hasAll) continue;
            }

            double score = 0;
            if (queryTokens.Count > 0)
            {
                score = ScorePluginMatch(p, index, queryTokens);
                if (score <= 0) continue;
            }

            filtered.Add((p, i, score));
        }

        // 2. 排序
        var sortMode = string.IsNullOrWhiteSpace(query.Sort) ? "index" : query.Sort.Trim();
        if (sortMode == "index" && queryTokens.Count > 0)
            sortMode = "relevance";

        SortMatches(filtered, sortMode, query.SortOrder, index.SortKeys);

        // 3. 分页并投影兼容性与安装状态
        var total = filtered.Count;
        var page = filtered.Skip(offset).Take(limit)
            .Select(item => ProjectPlugin(item.Plugin, lang, installLookup, isExempt))
            .ToArray();

        int? nextOffset = offset + page.Length < total ? offset + page.Length : null;

        return new DshMarketSearchResultEvent
        {
            Sequence = sequence,
            RequestId = query.RequestId,
            IndexUrl = query.IndexUrl,
            IndexTitle = index.Title.Resolve(lang),
            IndexDescription = index.Description?.Resolve(lang),
            FetchedAt = entry.FetchedAt,
            Categories = [.. index.Categories.Values.Select(c => new DshMarketDeclaration(c.Id, c.Title.Resolve(lang)))],
            Labels = [.. index.Labels.Values.Select(l => new DshMarketDeclaration(l.Id, l.Title.Resolve(lang)))],
            SortKeys = [.. index.SortKeys.Values.Select(s => new DshMarketSortKey(s.Id, s.Title.Resolve(lang), s.Order))],
            Plugins = page,
            Total = total,
            NextOffset = nextOffset,
        };
    }

    /// <summary>按 DSH 文档顺序读取插件版本的详细介绍（npm 文件 CDN → 仓库 README）。</summary>
    public async Task<DshMarketDetailEvent> ReadDetailAsync(
        ReadDshMarketDetailCommand cmd,
        long sequence = 0,
        CancellationToken ct = default)
    {
        var configured = LoadConfiguredUrls();
        if (!configured.Contains(cmd.IndexUrl, StringComparer.Ordinal))
        {
            return new DshMarketDetailEvent
            {
                Sequence = sequence,
                RequestId = cmd.RequestId,
                Name = cmd.Name,
                Version = cmd.Version,
                Status = "error",
                Error = $"未配置的索引源：{cmd.IndexUrl}",
            };
        }

        var (entry, fetchErr) = await GetOrFetchIndexAsync(cmd.IndexUrl, cmd.Refresh, ct).ConfigureAwait(false);
        if (fetchErr is not null || entry is null)
        {
            return new DshMarketDetailEvent
            {
                Sequence = sequence,
                RequestId = cmd.RequestId,
                Name = cmd.Name,
                Version = cmd.Version,
                Status = "error",
                Error = fetchErr ?? "索引不可用。",
            };
        }

        var plugin = entry.Index.Plugins.FirstOrDefault(p => string.Equals(p.Name, cmd.Name, StringComparison.Ordinal));
        if (plugin is null)
        {
            return new DshMarketDetailEvent
            {
                Sequence = sequence,
                RequestId = cmd.RequestId,
                Name = cmd.Name,
                Version = cmd.Version,
                Status = "error",
                Error = $"索引中未找到插件 '{cmd.Name}'。",
            };
        }

        var ver = plugin.Versions.FirstOrDefault(v => string.Equals(v.SemVer.Raw, cmd.Version, StringComparison.Ordinal))
                  ?? plugin.Versions.FirstOrDefault();
        if (ver is null)
        {
            return new DshMarketDetailEvent
            {
                Sequence = sequence,
                RequestId = cmd.RequestId,
                Name = cmd.Name,
                Version = cmd.Version,
                Status = "none",
            };
        }

        // 1. npm 来源（公共 npm / npmmirror）：依次尝试 jsdelivr -> unpkg -> npmmirror 读取 README
        if (ver.Source.Type == "npm" && IsPublicNpmRegistry(ver.Source.Registry))
        {
            foreach (var cdn in DefaultNpmFileCdns)
            {
                foreach (var readmeName in new[] { "README.md", "readme.md", "README.zh.md" })
                {
                    var url = BuildNpmCdnUrl(cdn, plugin.Name, ver.SemVer.Raw, readmeName);
                    var md = await TryFetchSmallTextAsync(url, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(md))
                    {
                        return new DshMarketDetailEvent
                        {
                            Sequence = sequence,
                            RequestId = cmd.RequestId,
                            Name = cmd.Name,
                            Version = ver.SemVer.Raw,
                            Status = "ok",
                            Origin = "readme",
                            Markdown = StripFrontmatter(md),
                        };
                    }
                }
            }
        }

        // 2. Git 来源或 repository 仓库：GitHub raw 读取 README
        var repoUrl = ver.Source.Type == "git" ? ver.Source.Url : plugin.Repository?.Url;
        var subDir = ver.Source.Type == "git" ? ver.Source.Path : plugin.Repository?.Directory;
        var gitRef = ver.Source.Type == "git" ? ver.Source.Commit : "HEAD";

        if (!string.IsNullOrWhiteSpace(repoUrl) && TryBuildGitHubRawBase(repoUrl, gitRef, subDir, out var rawBase))
        {
            foreach (var readmeName in new[] { "README.md", "readme.md", "Readme.md", "README" })
            {
                var md = await TryFetchSmallTextAsync($"{rawBase}/{readmeName}", ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(md))
                {
                    return new DshMarketDetailEvent
                    {
                        Sequence = sequence,
                        RequestId = cmd.RequestId,
                        Name = cmd.Name,
                        Version = ver.SemVer.Raw,
                        Status = "ok",
                        Origin = ver.Source.Type == "git" ? "readme" : "repository",
                        Markdown = StripFrontmatter(md),
                    };
                }
            }
        }

        return new DshMarketDetailEvent
        {
            Sequence = sequence,
            RequestId = cmd.RequestId,
            Name = cmd.Name,
            Version = ver.SemVer.Raw,
            Status = "none",
        };
    }

    private async Task<(CachedIndexEntry? Entry, string? Error)> GetOrFetchIndexAsync(
        string url, bool refresh, CancellationToken ct)
    {
        if (!refresh
            && _cache.TryGetValue(url, out var cached)
            && DateTimeOffset.UtcNow - cached.FetchedAt < DefaultCacheTtl)
        {
            return (cached, null);
        }

        string json;
        try
        {
            if (_customFetcher is not null)
                json = await _customFetcher(url, ct).ConfigureAwait(false);
            else if (url.StartsWith("git+", StringComparison.OrdinalIgnoreCase))
                json = await FetchGitIndexAsync(url, ct).ConfigureAwait(false);
            else
                json = await FetchHttpIndexAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var err = $"获取索引失败：{ex.Message}";
            _lastErrors[url] = err;
            return (null, err);
        }

        var (parsed, parseErr) = DshMarketIndexValidator.Parse(json, url);
        if (parseErr is not null || parsed is null)
        {
            var err = $"索引格式校验失败：{parseErr}";
            _lastErrors[url] = err;
            return (null, err);
        }

        var next = new CachedIndexEntry(parsed, DateTimeOffset.UtcNow);
        _cache[url] = next;
        _lastErrors.TryRemove(url, out _);
        return (next, null);
    }

    private async Task<string> FetchHttpIndexAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode is >= 300 and < 400)
            throw new InvalidOperationException($"索引地址返回重定向（HTTP {(int)resp.StatusCode}），DSH 规范要求直接返回 2xx 最终地址。");
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");

        if (resp.Content.Headers.ContentLength is > MaxIndexBytes)
            throw new InvalidOperationException("索引文件超过 128 MiB 限制。");

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        long total = 0;
        while (true)
        {
            var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > MaxIndexBytes)
                throw new InvalidOperationException("索引文件超过 128 MiB 限制。");
            ms.Write(buffer, 0, n);
        }

        // 严格 UTF-8 解码
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(ms.ToArray());
    }

    private static async Task<string> FetchGitIndexAsync(string gitSourceUrl, CancellationToken ct)
    {
        var raw = gitSourceUrl[4..]; // strip "git+"
        var qIdx = raw.IndexOf('?');
        var repoUrl = qIdx >= 0 ? raw[..qIdx] : raw;
        var filePath = "index.json";
        string? gitRef = null;

        if (qIdx >= 0)
        {
            var query = raw[(qIdx + 1)..];
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var k = Uri.UnescapeDataString(part[..eq]);
                var v = Uri.UnescapeDataString(part[(eq + 1)..]);
                if (k == "path" && DshMarketIndexValidator.IsSafeRelativePosixPath(v))
                    filePath = v;
                else if (k == "ref" && !string.IsNullOrWhiteSpace(v))
                    gitRef = v;
            }
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), $"dougong-dsh-idx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var cloneArgs = new List<string> { "clone", "--bare", "--depth", "1", "--filter=blob:none" };
            if (!string.IsNullOrWhiteSpace(gitRef) && gitRef.Length != 40)
            {
                cloneArgs.Add("--branch");
                cloneArgs.Add(gitRef);
            }
            cloneArgs.Add(repoUrl);
            cloneArgs.Add(tmpDir);

            await RunGitAsync(cloneArgs, tmpDir, ct).ConfigureAwait(false);
            var targetRef = string.IsNullOrWhiteSpace(gitRef) ? "HEAD" : gitRef;
            return await RunGitAsync(["--git-dir", tmpDir, "show", $"{targetRef}:{filePath}"], tmpDir, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    private static async Task<string> RunGitAsync(IReadOnlyList<string> args, string workingDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_ASKPASS"] = "";
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 git 进程。");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"git 执行失败（退出码 {proc.ExitCode}）：{stderr.Trim()}");

        return stdout;
    }

    private async Task<string?> TryFetchSmallTextAsync(string url, CancellationToken ct)
    {
        if (_customTextFetcher is not null)
            return await _customTextFetcher(url, ct).ConfigureAwait(false);

        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength is > MaxDetailBytes) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length > MaxDetailBytes) return null;
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    private DshMarketPluginInfo ProjectPlugin(
        ParsedDshMarketPlugin plugin,
        string lang,
        Func<string, (string? InstalledVersion, bool Provided)>? installLookup,
        Func<string, string, bool>? isExempt)
    {
        var versions = new List<DshMarketVersionInfo>(plugin.Versions.Count);
        string? defaultStable = null;
        string? defaultPrerelease = null;

        foreach (var v in plugin.Versions)
        {
            var exempt = isExempt?.Invoke(plugin.Name, v.SemVer.Raw) == true;
            var compatible = exempt || DshSemVer.SatisfiesRange(_runtimeVersion, v.EnginesDsh);
            var compatReason = compatible
                ? null
                : $"需要 DSH {v.EnginesDsh}（当前兼容版本 {_runtimeVersion.Raw}）";

            if (compatible)
            {
                if (!v.SemVer.IsPrerelease && defaultStable is null) defaultStable = v.SemVer.Raw;
                if (v.SemVer.IsPrerelease && defaultPrerelease is null) defaultPrerelease = v.SemVer.Raw;
            }

            versions.Add(new DshMarketVersionInfo(
                Version: v.SemVer.Raw,
                PublishTimestamp: v.PublishTimestamp,
                Source: v.Source,
                EnginesDsh: v.EnginesDsh,
                Compatible: compatible,
                CompatibilityReason: compatReason,
                Install: BuildInstallTarget(plugin.Name, v)));
        }

        var defaultVersion = defaultStable ?? defaultPrerelease;
        var installInfo = installLookup?.Invoke(plugin.Name) ?? (null, false);
        var installStatus = ComputeInstallStatus(installInfo.InstalledVersion, installInfo.Provided, defaultVersion ?? plugin.Versions[0].SemVer.Raw);

        return new DshMarketPluginInfo(
            Name: plugin.Name,
            Title: plugin.Title?.Resolve(lang) ?? plugin.Name,
            Description: plugin.Description?.Resolve(lang),
            Icon: plugin.Icon,
            Author: plugin.Author,
            Homepage: plugin.Homepage,
            Repository: plugin.Repository,
            Category: plugin.Category,
            Keywords: plugin.Keywords,
            Labels: plugin.Labels,
            SortKeys: plugin.SortKeys.Count > 0 ? plugin.SortKeys : null,
            DefaultVersion: defaultVersion,
            InstallationStatus: installStatus,
            InstalledVersion: installInfo.InstalledVersion,
            Versions: versions);
    }

    /// <summary>对齐 DSH <c>marketInstallTarget</c>：npm 生成 <c>name@version</c>，Git 生成 <c>git+url.git#commit[&amp;path:/sub]</c>。</summary>
    public static DshMarketInstallTarget BuildInstallTarget(string name, ParsedDshMarketVersion version)
    {
        if (version.Source.Type == "npm")
            return new DshMarketInstallTarget($"{name}@{version.SemVer.Raw}", version.Source.Registry);

        var url = (version.Source.Url ?? string.Empty).TrimEnd('/');
        if (!url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            url += ".git";
        var spec = $"git+{url}#{version.Source.Commit}";
        if (!string.IsNullOrWhiteSpace(version.Source.Path))
            spec += $"&path:/{version.Source.Path.TrimStart('/')}";
        return new DshMarketInstallTarget(spec, Registry: null);
    }

    private static string ComputeInstallStatus(string? installedVersion, bool provided, string targetVersion)
    {
        if (provided) return "provided";
        if (string.IsNullOrWhiteSpace(installedVersion)) return "not-installed";
        if (string.Equals(installedVersion, targetVersion, StringComparison.Ordinal)) return "installed";
        if (DshSemVer.TryParse(installedVersion, out var inst) && DshSemVer.TryParse(targetVersion, out var target))
            return target.CompareTo(inst) > 0 ? "update-available" : "different-version";
        return "different-version";
    }

    // ── CJK 二元分词与模糊搜索（对齐 DSH packages/boot/plugin-market/src/search.ts）──

    private static List<string> TokenizeQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var tokens = new List<string>();
        var latin = new StringBuilder();
        var cjk = new StringBuilder();

        void FlushLatin()
        {
            if (latin.Length == 0) return;
            tokens.Add(latin.ToString());
            latin.Clear();
        }

        void FlushCjk()
        {
            if (cjk.Length == 0) return;
            var s = cjk.ToString();
            if (s.Length == 1)
            {
                tokens.Add(s);
            }
            else
            {
                for (var i = 0; i < s.Length - 1; i++)
                    tokens.Add(s.Substring(i, 2));
                tokens.Add(s[^1..]);
            }
            cjk.Clear();
        }

        foreach (var ch in normalized)
        {
            if (IsCjk(ch))
            {
                FlushLatin();
                cjk.Append(ch);
            }
            else if (char.IsLetterOrDigit(ch))
            {
                FlushCjk();
                latin.Append(ch);
            }
            else
            {
                FlushLatin();
                FlushCjk();
            }
        }
        FlushLatin();
        FlushCjk();
        return tokens;
    }

    private static bool IsCjk(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF')
        || (ch >= '\u3400' && ch <= '\u4DBF')
        || (ch >= '\u3040' && ch <= '\u30FF')
        || (ch >= '\uAC00' && ch <= '\uD7AF');

    private static double ScorePluginMatch(
        ParsedDshMarketPlugin plugin,
        ParsedDshMarketIndex index,
        IReadOnlyList<string> queryTokens)
    {
        var primaryTokens = new List<string>();
        primaryTokens.AddRange(TokenizeQuery(plugin.Name));
        if (plugin.Title is not null)
        {
            foreach (var t in plugin.Title.AllTexts())
                primaryTokens.AddRange(TokenizeQuery(t));
        }

        var keywordTokens = new List<string>();
        foreach (var kw in plugin.Keywords)
            keywordTokens.AddRange(TokenizeQuery(kw));

        var secondaryTokens = new List<string>();
        if (plugin.Description is not null)
        {
            foreach (var d in plugin.Description.AllTexts())
                secondaryTokens.AddRange(TokenizeQuery(d));
        }
        if (!string.IsNullOrWhiteSpace(plugin.Author))
            secondaryTokens.AddRange(TokenizeQuery(plugin.Author));
        if (plugin.Category is not null && index.Categories.TryGetValue(plugin.Category, out var cat))
        {
            foreach (var t in cat.Title.AllTexts())
                secondaryTokens.AddRange(TokenizeQuery(t));
        }
        foreach (var lblId in plugin.Labels)
        {
            if (index.Labels.TryGetValue(lblId, out var lbl))
            {
                foreach (var t in lbl.Title.AllTexts())
                    secondaryTokens.AddRange(TokenizeQuery(t));
            }
        }

        double total = 0;
        foreach (var q in queryTokens)
        {
            var pScore = BestTokenMatch(q, primaryTokens) * 3.0;
            var kScore = BestTokenMatch(q, keywordTokens) * 2.0;
            var sScore = BestTokenMatch(q, secondaryTokens) * 1.0;
            var best = Math.Max(pScore, Math.Max(kScore, sScore));
            if (best <= 0) return 0; // 查询中的每个词都必须命中
            total += best;
        }
        return total;
    }

    private static double BestTokenMatch(string q, IReadOnlyList<string> candidates)
    {
        double best = 0;
        var maxDist = q.Length >= 4 ? Math.Min(2, (int)Math.Round(q.Length / 5.0, MidpointRounding.AwayFromZero)) : 0;

        foreach (var c in candidates)
        {
            if (string.Equals(c, q, StringComparison.Ordinal)) return 1.0;
            if (c.StartsWith(q, StringComparison.Ordinal))
            {
                best = Math.Max(best, 0.85);
                continue;
            }
            if (maxDist > 0 && Math.Abs(c.Length - q.Length) <= maxDist)
            {
                var dist = DamerauLevenshtein(q, c, maxDist);
                if (dist <= maxDist)
                    best = Math.Max(best, 0.65 - dist * 0.1);
            }
        }
        return best;
    }

    /// <summary>支持相邻字母换位（如 reivew ↔ review 距离为 1）的受限 Damerau-Levenshtein 编辑距离。</summary>
    private static int DamerauLevenshtein(string a, string b, int limit)
    {
        var n = a.Length;
        var m = b.Length;
        if (Math.Abs(n - m) > limit) return limit + 1;
        var d = new int[n + 1, m + 1];
        for (var i = 0; i <= n; i++) d[i, 0] = i;
        for (var j = 0; j <= m; j++) d[0, j] = j;

        for (var i = 1; i <= n; i++)
        {
            var rowMin = d[i, 0];
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var val = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    val = Math.Min(val, d[i - 2, j - 2] + 1);
                d[i, j] = val;
                if (val < rowMin) rowMin = val;
            }
            if (rowMin > limit) return limit + 1;
        }
        return d[n, m];
    }

    private static void SortMatches(
        List<(ParsedDshMarketPlugin Plugin, int OriginalIndex, double Score)> list,
        string sortMode,
        string? sortOrder,
        IReadOnlyDictionary<string, ParsedDshMarketSortKey> declaredSortKeys)
    {
        if (sortMode == "index")
        {
            list.Sort((a, b) => a.OriginalIndex.CompareTo(b.OriginalIndex));
            return;
        }

        if (sortMode == "relevance")
        {
            list.Sort((a, b) =>
            {
                var c = b.Score.CompareTo(a.Score);
                return c != 0 ? c : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });
            return;
        }

        if (sortMode == "published")
        {
            var asc = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase);
            list.Sort((a, b) =>
            {
                var at = a.Plugin.Versions.Max(v => v.PublishTimestamp);
                var bt = b.Plugin.Versions.Max(v => v.PublishTimestamp);
                var c = asc ? at.CompareTo(bt) : bt.CompareTo(at);
                return c != 0 ? c : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });
            return;
        }

        if (declaredSortKeys.TryGetValue(sortMode, out var skDecl))
        {
            var dir = string.IsNullOrWhiteSpace(sortOrder) ? skDecl.Order : sortOrder;
            var asc = string.Equals(dir, "asc", StringComparison.OrdinalIgnoreCase);
            list.Sort((a, b) =>
            {
                var hasA = a.Plugin.SortKeys.TryGetValue(sortMode, out var av);
                var hasB = b.Plugin.SortKeys.TryGetValue(sortMode, out var bv);
                // DSH 规范：无论升降序，缺失值永远排在最后；0 是有效测量值，不是缺失
                if (hasA != hasB) return hasA ? -1 : 1;
                if (!hasA) return a.OriginalIndex.CompareTo(b.OriginalIndex);
                var c = asc ? av.CompareTo(bv) : bv.CompareTo(av);
                return c != 0 ? c : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });
        }
    }

    private static bool IsPublicNpmRegistry(string? registry)
    {
        if (string.IsNullOrWhiteSpace(registry)) return true;
        var norm = registry.Trim().TrimEnd('/').ToLowerInvariant();
        return norm is "https://registry.npmjs.org" or "https://registry.npmmirror.com";
    }

    private static string BuildNpmCdnUrl(string cdn, string packageName, string version, string filePath) => cdn switch
    {
        "jsdelivr" => $"https://cdn.jsdelivr.net/npm/{packageName}@{version}/{filePath}",
        "unpkg" => $"https://unpkg.com/{packageName}@{version}/{filePath}",
        _ => $"https://registry.npmmirror.com/{packageName}/{version}/files/{filePath}",
    };

    private static bool TryBuildGitHubRawBase(string repoUrl, string? gitRef, string? subDir, out string rawBase)
    {
        rawBase = string.Empty;
        if (!Uri.TryCreate(repoUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 2) return false;
        var owner = segs[0];
        var repo = segs[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segs[1][..^4] : segs[1];
        var r = string.IsNullOrWhiteSpace(gitRef) ? "HEAD" : gitRef;
        var pathPart = string.IsNullOrWhiteSpace(subDir) ? string.Empty : "/" + subDir.Trim('/');
        rawBase = $"https://raw.githubusercontent.com/{owner}/{repo}/{r}{pathPart}";
        return true;
    }

    private static string StripFrontmatter(string markdown)
    {
        if (!markdown.StartsWith("---\n", StringComparison.Ordinal)
            && !markdown.StartsWith("---\r\n", StringComparison.Ordinal))
            return markdown;

        var end = markdown.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return markdown;
        var after = markdown.IndexOf('\n', end + 4);
        return after < 0 ? string.Empty : markdown[(after + 1)..].TrimStart('\r', '\n');
    }

    public void Dispose() => _http.Dispose();
}
