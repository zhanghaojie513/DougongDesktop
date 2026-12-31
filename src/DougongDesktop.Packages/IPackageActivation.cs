namespace DougongDesktop.Ui.Core;

/// <summary>Optional host hook for hot reload and rollback during package changes.</summary>
public interface IPackageActivation
{
    IReadOnlyList<IPackageExtension> Loaded { get; }
    void Unload(IPackageExtension extension);
    ExtensionLoadResult LoadOne(string assemblyPath);
    IReadOnlyList<ExtensionLoadResult> LoadFromDirectory(string directory);
}

public interface IPackageExtension
{
    string? SourcePath { get; }
}

/// <summary>单个 dll 的加载结果。</summary>
public sealed record ExtensionLoadResult(
    string AssemblyFile,
    ExtensionLoadStatus Status,
    string? ExtensionId = null,
    string? DisplayName = null,
    string? Reason = null,
    IReadOnlyList<string>? AmbiguousTypeNames = null)
{
    /// <summary>
    /// 是否值得让用户看到。
    /// </summary>
    /// <remarks>
    /// <see cref="ExtensionLoadStatus.Skipped"/> 返回 false：依赖库被扫到是正常的，
    /// 显示出来只会让用户以为出了问题。
    /// </remarks>
    public bool IsUserVisible => Status != ExtensionLoadStatus.Skipped;

    public static ExtensionLoadResult Loaded(string file, string id, string name) =>
        new(file, ExtensionLoadStatus.Loaded, id, name);

    public static ExtensionLoadResult Skipped(string file, string reason) =>
        new(file, ExtensionLoadStatus.Skipped, Reason: reason);

    public static ExtensionLoadResult Failed(string file, string reason) =>
        new(file, ExtensionLoadStatus.Failed, Reason: reason);

    public static ExtensionLoadResult Rejected(string file, string reason) =>
        new(file, ExtensionLoadStatus.Rejected, Reason: reason);

    public static ExtensionLoadResult Ambiguous(string file, IReadOnlyList<string> types) =>
        new(file, ExtensionLoadStatus.Ambiguous,
            Reason: "程序集内有多个 IDesktopUiExtension 实现，需显式指定",
            AmbiguousTypeNames: types);
}

public enum ExtensionLoadStatus
{
    Loaded,
    /// <summary>不是插件（依赖库或非 .NET 程序集）。</summary>
    Skipped,
    Failed,
    /// <summary>违反约束被拒（如占用保留 key）。</summary>
    Rejected,
    /// <summary>一个 dll 多个实现，需显式指定。</summary>
    Ambiguous,
    /// <summary>UI 入口不适用于当前宿主。包及其后端由各自的加载器处理。</summary>
    Incompatible,
}
