using System.Text.Json;
using System.Text.Json.Serialization;

namespace DougongDesktop.Ipc;

/// <summary>
/// AOT 安全的严格 camelCase 字符串枚举转换器：写出 camelCase 名字，反序列化拒绝数字值。
/// </summary>
public sealed class CamelCaseStrictEnumConverter<TEnum>()
    : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where TEnum : struct, Enum;

/// <summary>
/// <c>DougongDesktop.Ipc</c> 全部线上消息的编译期源生成序列化上下文（零反射，NativeAOT 兼容）。
/// </summary>
/// <remarks>
/// 保持与旧反射配置逐项一致的线上格式：camelCase 键名、省略 null 字段、允许从字符串读取数字、
/// 紧凑单行输出；全部 12 个协议枚举通过 <see cref="CamelCaseStrictEnumConverter{TEnum}"/>
/// 以严格 camelCase 字符串读写并拒绝整数值。
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    WriteIndented = false)]
[JsonSerializable(typeof(ClientCommand))]
[JsonSerializable(typeof(ServerEvent))]
[JsonSerializable(typeof(ConversationItem))]
[JsonSerializable(typeof(List<CuaAppAuthorizationInfo>))]
[JsonSerializable(typeof(CuaAppAuthorizationInfo[]))]
public sealed partial class DesktopJsonContext : JsonSerializerContext;
