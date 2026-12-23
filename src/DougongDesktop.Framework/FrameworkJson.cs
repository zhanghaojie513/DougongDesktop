using System.Text.Json;
using System.Text.Json.Serialization;

namespace DougongDesktop.Framework;

/// <summary>
/// Framework 内部配置与工具载荷专用的 JSON 选项（含反射解析，用于匿名工具返回值与本地配置文件）。
/// 线上 IPC 协议仍统一走 <see cref="DesktopJsonContext"/>（零反射、NativeAOT 兼容）。
/// </summary>
internal static class FrameworkJson
{
    public static JsonSerializerOptions Options { get; } = Create(writeIndented: false);
    public static JsonSerializerOptions IndentedOptions { get; } = Create(writeIndented: true);

    private static JsonSerializerOptions Create(bool writeIndented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            WriteIndented = writeIndented,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }
}
