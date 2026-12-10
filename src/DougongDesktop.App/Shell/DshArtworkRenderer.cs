using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 渲染 DSH 插件自带的图标（1:1 支持 <c>data:image/png|jpeg|webp|gif</c> 位图与 <c>data:image/svg+xml</c> 矢量图标），
/// 无需任何外部依赖，供插件列表、插件详情页等复用。
/// </summary>
internal static class DshArtworkRenderer
{
    public static Control? TryCreateIconControl(string? dataUrl, double size)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        if (!dataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            return null;

        if (dataUrl.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase))
            return TryCreateSvgControl(dataUrl, size);

        return TryCreateRasterControl(dataUrl, size);
    }

    private static Control? TryCreateRasterControl(string dataUrl, double size)
    {
        try
        {
            var comma = dataUrl.IndexOf(',');
            if (comma < 0) return null;
            var meta = dataUrl[..comma];
            if (!meta.Contains(";base64", StringComparison.OrdinalIgnoreCase))
                return null;
            var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            var img = new Image
            {
                Source = bmp,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            return img;
        }
        catch
        {
            return null;
        }
    }

    private static Control? TryCreateSvgControl(string dataUrl, double size)
    {
        try
        {
            var comma = dataUrl.IndexOf(',');
            if (comma < 0) return null;
            var meta = dataUrl[..comma];
            var payload = dataUrl[(comma + 1)..];
            string svgMarkup;
            if (meta.Contains(";base64", StringComparison.OrdinalIgnoreCase))
                svgMarkup = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            else
                svgMarkup = Uri.UnescapeDataString(payload);

            var doc = XDocument.Parse(svgMarkup);
            var root = doc.Root;
            if (root is null || !string.Equals(root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
                return null;

            double vbX = 0, vbY = 0, vbW = 0, vbH = 0;
            var vbAttr = Attr(root, "viewBox");
            if (!string.IsNullOrWhiteSpace(vbAttr))
            {
                var nums = ParseNumbers(vbAttr);
                if (nums.Count >= 4 && nums[2] > 0 && nums[3] > 0)
                {
                    vbX = nums[0];
                    vbY = nums[1];
                    vbW = nums[2];
                    vbH = nums[3];
                }
            }
            if (vbW <= 0 || vbH <= 0)
            {
                vbW = ParseLength(Attr(root, "width"), 36);
                vbH = ParseLength(Attr(root, "height"), 36);
            }
            if (vbW <= 0 || vbH <= 0) return null;

            var gradients = ParseLinearGradients(root, vbW, vbH);
            var canvas = new Canvas
            {
                Width = vbW,
                Height = vbH,
                ClipToBounds = true,
            };

            var rootStyle = InheritStyle(
                new SvgPaintStyle(Fill: "#000000", FillOpacity: 1.0, Stroke: "none", StrokeWidth: 1.0, StrokeOpacity: 1.0, Opacity: 1.0, FillRule: FillRule.NonZero),
                root);

            var shapeCount = 0;
            RenderChildren(root, rootStyle, gradients, canvas, -vbX, -vbY, ref shapeCount);
            if (shapeCount == 0) return null;

            return new Viewbox
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = canvas,
            };
        }
        catch
        {
            return null;
        }
    }

    private sealed record SvgPaintStyle(
        string? Fill,
        double FillOpacity,
        string? Stroke,
        double StrokeWidth,
        double StrokeOpacity,
        double Opacity,
        FillRule FillRule);

    private static SvgPaintStyle InheritStyle(SvgPaintStyle parent, XElement el)
    {
        var fill = AttrOrStyle(el, "fill") ?? parent.Fill;
        var stroke = AttrOrStyle(el, "stroke") ?? parent.Stroke;
        var fillOp = ParseDouble(AttrOrStyle(el, "fill-opacity"), parent.FillOpacity);
        var strokeOp = ParseDouble(AttrOrStyle(el, "stroke-opacity"), parent.StrokeOpacity);
        var strokeW = ParseLength(AttrOrStyle(el, "stroke-width"), parent.StrokeWidth);
        var op = parent.Opacity * Clamp01(ParseDouble(AttrOrStyle(el, "opacity"), 1.0));
        var fillRuleStr = AttrOrStyle(el, "fill-rule");
        var fillRule = string.Equals(fillRuleStr, "evenodd", StringComparison.OrdinalIgnoreCase)
            ? FillRule.EvenOdd
            : string.Equals(fillRuleStr, "nonzero", StringComparison.OrdinalIgnoreCase)
                ? FillRule.NonZero
                : parent.FillRule;

        return new SvgPaintStyle(fill, fillOp, stroke, strokeW, strokeOp, op, fillRule);
    }

    private static void RenderChildren(
        XElement container,
        SvgPaintStyle inherited,
        Dictionary<string, IBrush> gradients,
        Canvas canvas,
        double offsetX,
        double offsetY,
        ref int shapeCount)
    {
        foreach (var el in container.Elements())
        {
            var tag = el.Name.LocalName.ToLowerInvariant();
            if (tag is "defs" or "title" or "desc" or "metadata" or "style")
                continue;

            var style = InheritStyle(inherited, el);
            var (tx, ty) = ParseTranslate(Attr(el, "transform"));
            var ox = offsetX + tx;
            var oy = offsetY + ty;

            if (tag == "g")
            {
                RenderChildren(el, style, gradients, canvas, ox, oy, ref shapeCount);
                continue;
            }

            Shape? shape = tag switch
            {
                "path" => BuildPath(el, style),
                "rect" => BuildRect(el, ox, oy),
                "circle" => BuildCircle(el, ox, oy),
                "ellipse" => BuildEllipse(el, ox, oy),
                "line" => BuildLine(el, ox, oy),
                "polygon" => BuildPolygon(el, style),
                "polyline" => BuildPolyline(el),
                _ => null,
            };

            if (shape is null) continue;

            if (tag is "path" or "polygon" or "polyline" && (Math.Abs(ox) > 0.0001 || Math.Abs(oy) > 0.0001))
            {
                Canvas.SetLeft(shape, ox);
                Canvas.SetTop(shape, oy);
            }

            ApplyPaint(shape, el, style, gradients);
            canvas.Children.Add(shape);
            shapeCount++;
        }
    }

    private static Avalonia.Controls.Shapes.Path? BuildPath(XElement el, SvgPaintStyle style)
    {
        var d = Attr(el, "d");
        if (string.IsNullOrWhiteSpace(d)) return null;
        try
        {
            var geo = Geometry.Parse(d);
            if (geo is PathGeometry pg)
                pg.FillRule = style.FillRule;
            else if (geo is StreamGeometry && style.FillRule == FillRule.EvenOdd)
                geo = Geometry.Parse("F0 " + d);
            return new Avalonia.Controls.Shapes.Path { Data = geo };
        }
        catch
        {
            return null;
        }
    }

    private static Rectangle? BuildRect(XElement el, double ox, double oy)
    {
        var x = ParseLength(Attr(el, "x"), 0);
        var y = ParseLength(Attr(el, "y"), 0);
        var w = ParseLength(Attr(el, "width"), 0);
        var h = ParseLength(Attr(el, "height"), 0);
        if (w <= 0 || h <= 0) return null;
        var rx = ParseLength(Attr(el, "rx"), 0);
        var ry = ParseLength(Attr(el, "ry"), rx);
        if (rx <= 0 && ry > 0) rx = ry;

        var rect = new Rectangle { Width = w, Height = h, RadiusX = rx, RadiusY = ry };
        Canvas.SetLeft(rect, x + ox);
        Canvas.SetTop(rect, y + oy);
        return rect;
    }

    private static Ellipse? BuildCircle(XElement el, double ox, double oy)
    {
        var cx = ParseLength(Attr(el, "cx"), 0);
        var cy = ParseLength(Attr(el, "cy"), 0);
        var r = ParseLength(Attr(el, "r"), 0);
        if (r <= 0) return null;
        var ell = new Ellipse { Width = r * 2, Height = r * 2 };
        Canvas.SetLeft(ell, cx - r + ox);
        Canvas.SetTop(ell, cy - r + oy);
        return ell;
    }

    private static Ellipse? BuildEllipse(XElement el, double ox, double oy)
    {
        var cx = ParseLength(Attr(el, "cx"), 0);
        var cy = ParseLength(Attr(el, "cy"), 0);
        var rx = ParseLength(Attr(el, "rx"), 0);
        var ry = ParseLength(Attr(el, "ry"), 0);
        if (rx <= 0 || ry <= 0) return null;
        var ell = new Ellipse { Width = rx * 2, Height = ry * 2 };
        Canvas.SetLeft(ell, cx - rx + ox);
        Canvas.SetTop(ell, cy - ry + oy);
        return ell;
    }

    private static Line BuildLine(XElement el, double ox, double oy)
    {
        var x1 = ParseLength(Attr(el, "x1"), 0) + ox;
        var y1 = ParseLength(Attr(el, "y1"), 0) + oy;
        var x2 = ParseLength(Attr(el, "x2"), 0) + ox;
        var y2 = ParseLength(Attr(el, "y2"), 0) + oy;
        return new Line { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
    }

    private static Polygon? BuildPolygon(XElement el, SvgPaintStyle style)
    {
        var pts = ParsePointList(Attr(el, "points"));
        if (pts.Count < 2) return null;
        return new Polygon { Points = pts };
    }

    private static Polyline? BuildPolyline(XElement el)
    {
        var pts = ParsePointList(Attr(el, "points"));
        if (pts.Count < 2) return null;
        return new Polyline { Points = pts };
    }

    private static void ApplyPaint(Shape shape, XElement el, SvgPaintStyle style, Dictionary<string, IBrush> gradients)
    {
        shape.Fill = ResolveBrush(style.Fill, style.FillOpacity, gradients);
        var strokeBrush = ResolveBrush(style.Stroke, style.StrokeOpacity, gradients);
        if (strokeBrush is not null && style.StrokeWidth > 0)
        {
            shape.Stroke = strokeBrush;
            shape.StrokeThickness = style.StrokeWidth;
            var cap = AttrOrStyle(el, "stroke-linecap");
            shape.StrokeLineCap = cap?.ToLowerInvariant() switch
            {
                "round" => PenLineCap.Round,
                "square" => PenLineCap.Square,
                _ => PenLineCap.Flat,
            };
            var join = AttrOrStyle(el, "stroke-linejoin");
            shape.StrokeJoin = join?.ToLowerInvariant() switch
            {
                "round" => PenLineJoin.Round,
                "bevel" => PenLineJoin.Bevel,
                _ => PenLineJoin.Miter,
            };
        }
        if (style.Opacity < 0.999)
            shape.Opacity = Clamp01(style.Opacity);
    }

    private static IBrush? ResolveBrush(string? spec, double opacity, Dictionary<string, IBrush> gradients)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var s = spec.Trim();
        if (string.Equals(s, "none", StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, "transparent", StringComparison.OrdinalIgnoreCase))
            return null;

        if (s.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')'))
        {
            var id = s[5..^1].Trim().Trim('"', '\'');
            if (gradients.TryGetValue(id, out var grad))
            {
                if (grad is LinearGradientBrush lg && opacity < 0.999)
                {
                    return new LinearGradientBrush
                    {
                        StartPoint = lg.StartPoint,
                        EndPoint = lg.EndPoint,
                        Opacity = Clamp01(opacity),
                        GradientStops = lg.GradientStops,
                    };
                }
                return grad;
            }
            return null;
        }

        if (string.Equals(s, "currentColor", StringComparison.OrdinalIgnoreCase))
            return new SolidColorBrush(DshTheme.LabelSecondary, Clamp01(opacity));

        if (TryParseCssColor(s, out var color))
            return new SolidColorBrush(color, Clamp01(opacity));

        return null;
    }

    private static Dictionary<string, IBrush> ParseLinearGradients(XElement root, double vbW, double vbH)
    {
        var map = new Dictionary<string, IBrush>(StringComparer.Ordinal);
        foreach (var lg in root.Descendants().Where(e => string.Equals(e.Name.LocalName, "linearGradient", StringComparison.OrdinalIgnoreCase)))
        {
            var id = Attr(lg, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            var units = Attr(lg, "gradientUnits");
            var userSpace = string.Equals(units, "userSpaceOnUse", StringComparison.OrdinalIgnoreCase);

            var x1 = ParseCoord(Attr(lg, "x1"), 0, userSpace ? vbW : 1.0, userSpace);
            var y1 = ParseCoord(Attr(lg, "y1"), 0, userSpace ? vbH : 1.0, userSpace);
            var x2 = ParseCoord(Attr(lg, "x2"), userSpace ? vbW : 1.0, userSpace ? vbW : 1.0, userSpace);
            var y2 = ParseCoord(Attr(lg, "y2"), 0, userSpace ? vbH : 1.0, userSpace);

            var stops = new GradientStops();
            foreach (var stop in lg.Elements().Where(e => string.Equals(e.Name.LocalName, "stop", StringComparison.OrdinalIgnoreCase)))
            {
                var offRaw = Attr(stop, "offset") ?? "0";
                var offset = offRaw.EndsWith('%')
                    ? ParseDouble(offRaw[..^1], 0) / 100.0
                    : ParseDouble(offRaw, 0);
                var colorStr = AttrOrStyle(stop, "stop-color") ?? "#000000";
                var stopOp = Clamp01(ParseDouble(AttrOrStyle(stop, "stop-opacity"), 1.0));
                if (TryParseCssColor(colorStr, out var c))
                {
                    var a = (byte)Math.Clamp(Math.Round(c.A * stopOp), 0, 255);
                    stops.Add(new GradientStop(Color.FromArgb(a, c.R, c.G, c.B), Clamp01(offset)));
                }
            }
            if (stops.Count == 0) continue;

            map[id!] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(x1, y1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(x2, y2, RelativeUnit.Relative),
                GradientStops = stops,
            };
        }
        return map;
    }

    private static double ParseCoord(string? raw, double fallback, double scale, bool userSpace)
    {
        if (string.IsNullOrWhiteSpace(raw)) return userSpace && scale > 0 ? fallback / scale : fallback;
        var s = raw.Trim();
        if (s.EndsWith('%'))
            return ParseDouble(s[..^1], 0) / 100.0;
        var v = ParseDouble(s, fallback);
        return userSpace && scale > 0 ? v / scale : v;
    }

    private static bool TryParseCssColor(string spec, out Color color)
    {
        var s = spec.Trim();
        if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
        {
            var nums = ParseNumbers(s);
            if (nums.Count >= 3)
            {
                var r = (byte)Math.Clamp(Math.Round(nums[0]), 0, 255);
                var g = (byte)Math.Clamp(Math.Round(nums[1]), 0, 255);
                var b = (byte)Math.Clamp(Math.Round(nums[2]), 0, 255);
                var a = nums.Count >= 4 ? (byte)Math.Clamp(Math.Round(nums[3] <= 1 ? nums[3] * 255 : nums[3]), 0, 255) : (byte)255;
                color = Color.FromArgb(a, r, g, b);
                return true;
            }
        }
        return Color.TryParse(s, out color);
    }

    private static string? Attr(XElement el, string name) =>
        el.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string? AttrOrStyle(XElement el, string name)
    {
        var direct = Attr(el, name);
        if (!string.IsNullOrWhiteSpace(direct)) return direct;
        var style = Attr(el, "style");
        if (string.IsNullOrWhiteSpace(style)) return null;
        foreach (var part in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = part.IndexOf(':');
            if (colon <= 0) continue;
            if (string.Equals(part[..colon].Trim(), name, StringComparison.OrdinalIgnoreCase))
                return part[(colon + 1)..].Trim();
        }
        return null;
    }

    private static (double Tx, double Ty) ParseTranslate(string? transform)
    {
        if (string.IsNullOrWhiteSpace(transform)) return (0, 0);
        var m = Regex.Match(transform, @"translate\(\s*([^)]+)\)", RegexOptions.IgnoreCase);
        if (!m.Success) return (0, 0);
        var nums = ParseNumbers(m.Groups[1].Value);
        if (nums.Count == 0) return (0, 0);
        return (nums[0], nums.Count > 1 ? nums[1] : 0);
    }

    private static List<Point> ParsePointList(string? raw)
    {
        var nums = ParseNumbers(raw ?? string.Empty);
        var pts = new List<Point>(nums.Count / 2);
        for (var i = 0; i + 1 < nums.Count; i += 2)
            pts.Add(new Point(nums[i], nums[i + 1]));
        return pts;
    }

    private static List<double> ParseNumbers(string text)
    {
        var list = new List<double>();
        foreach (Match m in Regex.Matches(text, @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?"))
        {
            if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                list.Add(v);
        }
        return list;
    }

    private static double ParseLength(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var s = raw.Trim();
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase)) s = s[..^2].Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static double ParseDouble(string? raw, double fallback) =>
        !string.IsNullOrWhiteSpace(raw) && double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : fallback;

    private static double Clamp01(double value) => Math.Clamp(value, 0.0, 1.0);
}
