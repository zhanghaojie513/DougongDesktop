using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DougongDesktop.Presentation;

public enum ProbeAppearance { System, Light, Dark }

public sealed record ProbePlugin(string Name, string Version, string State);

/// <summary>State and sample data shared by the Avalonia and AwAUI component probes.</summary>
public sealed class ArcProbeViewModel : INotifyPropertyChanged
{
    private static readonly string[] Chunks =
    [
        "# 流式验证\n\n",
        "这段文字是**逐段追加**的，不是一次性渲染。\n\n",
        "第 3 段：如果前一段没有消失，说明追加正确。\n\n",
        "- 列表一\n",
        "- 列表二\n\n",
        "```csharp\nConsole.WriteLine(\"done\");\n```\n",
    ];

    private string _input = "Hello Dougong";
    private bool _enabled = true;
    private ProbeAppearance _appearance;
    private string _markdown = """
        ## 静态渲染验证

        - 列表项一
        - 列表项二

        ```csharp
        var kernel = new DougongKernel();
        ```
        """;
    private int _nextChunk = Chunks.Length;

    public event PropertyChangedEventHandler? PropertyChanged;

    public static IReadOnlyList<ProbePlugin> Plugins { get; } = Array.AsReadOnly(new ProbePlugin[]
    {
        new("dougong.store", "1.0.0", "Active"),
        new("dougong.tools", "1.0.0", "Active"),
        new("vendor.pet", "0.2.1", "Stopped"),
    });

    public string Input { get => _input; set => Set(ref _input, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public ProbeAppearance Appearance { get => _appearance; set => Set(ref _appearance, value); }
    public string Markdown { get => _markdown; private set => Set(ref _markdown, value); }
    public bool IsStreaming => _nextChunk < Chunks.Length;

    public void StartStream()
    {
        _nextChunk = 0;
        Markdown = string.Empty;
    }

    public void AppendNextChunk()
    {
        if (IsStreaming) Markdown += Chunks[_nextChunk++];
    }

    public void CompleteStream()
    {
        while (IsStreaming) AppendNextChunk();
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
