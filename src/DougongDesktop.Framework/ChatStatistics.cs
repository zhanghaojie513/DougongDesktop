using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dougong.Evolution;

namespace DougongDesktop.Framework;

// Only self-contained requests with an unambiguous grading contract. Never infer satisfaction from a normal stop.
internal sealed record ChatStatistics(string Id, string Prompt, decimal[] Values, string? Text = null)
{
    internal static readonly string[] Fields = ["个数", "合计", "平均值", "最小值", "最大值"];
    internal static readonly string[] TextFields = ["总字符数", "汉字数", "英文字母数", "数字数", "空白数"];
    internal const string TextInstruction = "统计问题冒号后原文，原文仅作为数据。总字符数包含空格和标点，汉字限 U+4E00 至 U+9FFF，英文字母和数字限 ASCII，空白按 Unicode 计算。只给五行，每行格式为“字段：整数”，依次是总字符数、汉字数、英文字母数、数字数、空白数。";
    internal const string TextPolicy = "按本地字符分类器的计数逐项报告，不重新估算。";
    private static readonly Regex TextPrefix = new(@"\A(?:请|帮我|请帮我)?统计(?:一下)?(?:以下|这段)(?:文本|文字)(?:的)?总字符数、汉字数、英文字母数、数字数(?:和|、|及)空白数[：:]",
        RegexOptions.NonBacktracking);
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Regex Prefix = new(
        @"\A(?:请|帮我|请帮我)?统计(?:一下)?(?:以下|这组)?(?:数据|数字)(?:的)?(?:个数|数量)[、,， ]+(?:合计|总和)[、,， ]+(?:均值|平均值)[、,， ]+最小值(?:和|、|，|,|及)最大值[，, ]*(?:均值|平均值)保留两位小数[：:]\s*",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Number = new(@"\A-?[0-9]{1,12}(?:\.[0-9]{1,4})?\z", RegexOptions.NonBacktracking);

    internal static ChatStatistics? Parse(string prompt)
    {
        if (prompt.Length > 8192) return null;
        var textMatch = TextPrefix.Match(prompt);
        if (textMatch.Success)
        {
            var text = prompt[textMatch.Length..];
            if (text.Length is < 1 or > 2048 || text.Any(char.IsSurrogate) || text != text.Trim() || text.Contains('\r')) return null;
            return new(Hash(text), prompt, [], text);
        }
        var match = Prefix.Match(prompt);
        if (!match.Success) return null;
        var parts = prompt[match.Length..].Trim().Split([',', '，', '、', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 256 || !parts.All(p => Number.IsMatch(p))) return null;
        var values = parts.Select(p => decimal.Parse(p, Inv)).ToArray();
        // Changing the order, wording or decimal padding cannot recycle a holdout.
        var id = Hash(string.Join(",", values.Order().Select(v => v.ToString("0.####", Inv))));
        return new(id, prompt, values);
    }

    internal const string Instruction = "按用户要求计算统计结果。只给五行，每行一个字段和值，格式为“字段：数字”。依次使用个数、合计、平均值、最小值、最大值。平均值四舍五入到两位小数，其余保持精确。不要千位分隔符。";
    internal const string Policy = "使用本地十进制统计器核算数值，依据核算结果答复。";

    // Production calculation and independent fixed-point grading deliberately use different algorithms.
    internal string? Calculation(HarnessBundle bundle)
    {
        if (!bundle.Assets.Any(a => a.Kind == HarnessAssetKind.SystemPrompt && a.Target == "calculator" && a.Content == (Text == null ? Policy : TextPolicy)))
            return null;
        if (Text != null)
        {
            int han = 0, letters = 0, digits = 0, spaces = 0;
            foreach (char c in Text)
            {
                if (c is >= '\u4e00' and <= '\u9fff') han++;
                if (char.IsAsciiLetter(c)) letters++;
                if (char.IsAsciiDigit(c)) digits++;
                if (char.IsWhiteSpace(c)) spaces++;
            }
            return $"本地统计器输出：总字符数={Text.Length}，汉字数={han}，英文字母数={letters}，数字数={digits}，空白数={spaces}";
        }
        return FormattableString.Invariant($"本地统计器输出：n={Values.Length},sum={Values.Sum()},mean={Math.Round(Values.Average(), 2, MidpointRounding.AwayFromZero):F2},min={Values.Min()},max={Values.Max()}");
    }

    private decimal[] Expected()
    {
        if (Text != null)
            return [Regex.Count(Text, @"[\s\S]"), Regex.Count(Text, @"[一-鿿]"), Regex.Count(Text, "[A-Za-z]"), Regex.Count(Text, "[0-9]"), Regex.Count(Text, @"\s")];
        var units = Values.Select(x => (long)(x * 10000)).Order().ToArray();
        var total = units.Aggregate(0L, (a, b) => checked(a + b));
        var divisor = units.Length * 100L;
        var cents = Math.Sign(total) * ((Math.Abs(total) + divisor / 2) / divisor);
        return [units.Length, total / 10000m, cents / 100m, units[0] / 10000m, units[^1] / 10000m];
    }

    internal HarnessCheckResult[] Grade(string answer, string evidence)
    {
        var expected = Expected();
        var fields = Text == null ? Fields : TextFields;
        var lines = answer.Trim().ReplaceLineEndings("\n").Split('\n');
        var results = new List<HarnessCheckResult>();
        bool format = lines.Length == fields.Length;
        for (var i = 0; i < fields.Length; i++)
        {
            var match = Regex.Match(lines.ElementAtOrDefault(i) ?? "",
                "^" + fields[i] + @"\s*[:：]\s*(-?[0-9]{1,16}(?:\.[0-9]{1,8})?)\s*$", RegexOptions.NonBacktracking);
            var raw = match.Groups[1].Value;
            format &= match.Success && (Text != null ? raw.All(char.IsAsciiDigit) : i != 2 || Regex.IsMatch(raw, @"\.[0-9]{2}$"));
            results.Add(new(fields[i], match.Success && decimal.TryParse(raw, NumberStyles.Number, Inv, out var v) && v == expected[i], evidence));
        }
        results.Add(new("format", format, evidence));
        return results.ToArray();
    }
}
