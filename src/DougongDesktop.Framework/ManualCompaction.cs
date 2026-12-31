using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;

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

    internal static string Fingerprint(IReadOnlyList<AgentMessage> history, int last) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(history.Take(last + 1))));

    internal IReadOnlyList<AgentMessage> Apply(IReadOnlyList<AgentMessage> history)
    {
        if (LastIndex < 2 || LastIndex >= history.Count || string.IsNullOrWhiteSpace(Summary) ||
            PrefixHash != Fingerprint(history, LastIndex)) return history;
        var checkpoint = new CompactionCheckpoint(CompactionPhase.Completed, 1, 1, LastIndex, 1, LastIndex, Summary, null);
        return CompactionApply.TryApply(history, checkpoint) ?? history;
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
