using System.Text.Json;
using System.Xml.Linq;

namespace DougongDesktop.Architecture.Checks;

internal static class PackageVersionChecks
{
    public static int Run(string? breakMode)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "DougongDesktop.slnx")))
            root = root.Parent;
        if (root == null) return 1;

        var failures = 0;
        void Check(string slug, string? error)
        {
            if (breakMode == slug) error = "反证注入";
            Console.WriteLine(error == null ? $"PASS  {slug}" : $"FAIL  {slug}\n      {error}");
            if (error != null) failures++;
        }

        Check("desktop-dependencies-exclude-avalonia", CheckDependencies(root.FullName));
        var app = File.ReadAllText(Path.Combine(root.FullName, "src/DougongDesktop.AwA/AwAApplication.cs"));
        var registrations = new[]
        {
            "ArcControls.Register()", "ArcHighlighting.Enable()", "ArcDockControls.Register()",
            "ArcTerminalControls.Register()", "ArcEditorControls.Register()", "ArcTheme.Attach(host.Root)"
        };
        var missing = Array.Find(registrations, registration => !app.Contains(registration, StringComparison.Ordinal));
        Check("arc-packages-register-their-builder", missing);
        return failures;
    }

    private static string? CheckDependencies(string root)
    {
        foreach (var entry in XDocument.Load(Path.Combine(root, "DougongDesktop.slnx")).Descendants("Project"))
        {
            var project = entry.Attribute("Path")!.Value;
            var assets = Path.Combine(root, Path.GetDirectoryName(project)!, "obj", "project.assets.json");
            if (!File.Exists(assets)) return $"缺少还原依赖图 {project}";
            using var json = JsonDocument.Parse(File.ReadAllBytes(assets));
            foreach (var dependency in json.RootElement.GetProperty("libraries").EnumerateObject())
            {
                if (dependency.Name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase) ||
                    dependency.Name.StartsWith("TKCode.", StringComparison.OrdinalIgnoreCase))
                    return $"{project} 仍依赖 {dependency.Name}";
            }
        }
        return null;
    }
}
