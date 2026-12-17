using System.IO.Compression;
using System.Text.Json;

internal sealed class PackageSandbox : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("dougong-headless-");
    public string Settings => Path.Combine(_temp.FullName, "ui.json");
    public bool ProviderFileIsPrivate() => OperatingSystem.IsWindows() ||
        File.GetUnixFileMode(Path.Combine(_temp.FullName, "provider-config.json")) ==
        (UnixFileMode.UserRead | UnixFileMode.UserWrite);

    public string Plugins => Path.Combine(_temp.FullName, "plugins");

    public PackageSandbox()
    {
        File.WriteAllText(Settings, JsonSerializer.Serialize(new { pluginFeedUrl = _temp.FullName, unrelatedSetting = 42 }));
        using var zip = ZipFile.Open(Path.Combine(_temp.FullName, "Workspace.Sample.1.0.0.nupkg"), ZipArchiveMode.Create);
        using (var spec = new StreamWriter(zip.CreateEntry("Workspace.Sample.nuspec").Open()))
            spec.Write("<package><metadata><id>Workspace.Sample</id><version>1.0.0</version></metadata></package>");
        zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SampleAwAPlugin.dll"),
            "lib/net11.0/SampleAwAPlugin.dll");
        using var skill = new StreamWriter(zip.CreateEntry("skills/sample/SKILL.md").Open());
        skill.Write("# Headless sample");
    }

    public MemoryStream UpgradeWithoutUi()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var spec = new StreamWriter(zip.CreateEntry("Workspace.Sample.nuspec").Open()))
                spec.Write("<package><metadata><id>Workspace.Sample</id><version>2.0.0</version></metadata></package>");
            using var skill = new StreamWriter(zip.CreateEntry("skills/sample/SKILL.md").Open());
            skill.Write("# Missing extension");
        }
        stream.Position = 0;
        return stream;
    }

    public void Dispose() => _temp.Delete(true);
}
