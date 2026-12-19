using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace ProtonMailBridgeMcpServer;

// Each cache belongs to one configured identity. Keep no search terms or message content.
internal sealed class Snapshots(TimeProvider clock)
{
    internal sealed record Snapshot(string Binding, DateTimeOffset Expires, MessageKey[] Keys,
        Dictionary<string, uint> Generations, string[] Warnings)
    {
        internal Dictionary<int, string> Tokens { get; } = [];
    }

    private readonly List<Snapshot> entries = [];
    private readonly Lock sync = new();

    internal static string Bind(bool listing, SearchRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { listing, filters = request with { Cursor = null } })));

    internal Snapshot Create(string binding, MessageKey[] keys, Dictionary<string, uint> generations,
        string[] warnings) => new(binding, clock.GetUtcNow().AddMinutes(5), keys, generations, warnings);

    internal string? Next(Snapshot snapshot, int offset)
    {
        if (offset >= snapshot.Keys.Length)
            return null;
        lock (sync)
        {
            if (snapshot.Tokens.Count == 0)
            {
                if (entries.Count >= 16)
                    entries.RemoveAt(0);
                entries.Add(snapshot);
            }
            if (!snapshot.Tokens.TryGetValue(offset, out var value))
                snapshot.Tokens[offset] = value = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
            return value;
        }
    }

    internal (Snapshot Snapshot, int Offset) Resume(string binding, string token)
    {
        lock (sync)
        {
            entries.RemoveAll(s => s.Expires <= clock.GetUtcNow());
            foreach (var entry in entries.Where(x => x.Binding == binding))
                foreach (var pair in entry.Tokens)
                    if (pair.Value == token)
                        return (entry, pair.Key);
        }
        throw new MailException("invalid_cursor");
    }
}
