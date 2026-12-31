using System.Text.Json;

namespace DougongDesktop.Framework;

// Indexes always refer to the uncompressed journal. A second summary replaces
// the first one, so recovery never has to replay a chain of earlier summaries.
internal sealed record ManualCompaction(int LastIndex, string Summary, string PrefixHash)
{
    internal static string PathFor(string directory, string id) => Path.Combine(directory, id + ".compact.json");

    internal static ManualCompaction? Load(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<ManualCompaction>(File.ReadAllBytes(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"[framework] 无法恢复手动压缩，使用原历史（{ex.GetType().Name}）。");
            return null;
        }
    }

    internal void Save(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
