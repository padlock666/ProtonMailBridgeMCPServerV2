using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ProtonMailBridgeMcpServer;

internal sealed class MessageIds(string identity)
{
    private readonly string fingerprint = Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    private sealed record Reference(int Version, string Identity, MessageKey Key);

    internal string Encode(MessageKey key)
    {
        Validate(key);
        return Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Reference(1, fingerprint, key)));
    }

    internal MessageKey Decode(string id)
    {
        if (id is not { Length: > 0 and <= 16384 })
            throw new MailException("invalid_arguments");

        Reference? reference;
        try
        {
            reference = JsonSerializer.Deserialize<Reference>(Base64Url.DecodeFromChars(id));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new MailException("invalid_arguments");
        }
        if (reference is not { Version: 1, Key: not null } || reference.Identity != fingerprint)
            throw new MailException("stale_message");
        if (Encode(reference.Key) != id)
            throw new MailException("invalid_arguments");
        return reference.Key;
    }

    private static void Validate(MessageKey key)
    {
        if (key.Uid == 0 || key.Validity == 0 || string.IsNullOrWhiteSpace(key.Mailbox)
            || key.Mailbox.Length > 1024 || key.Mailbox.Any(char.IsControl))
            throw new MailException("invalid_arguments");
    }

    internal Summary Summary(MailItem item) => new(Encode(item.Key), item.Key.Mailbox,
        (item.Sent ?? item.InternalDate).UtcDateTime, item.From, item.To, item.Subject,
        item.Unread, item.Starred, item.SizeBytes, item.Parts.Any(IsAttachment));

    internal static bool IsAttachment(Part part) => !part.BodyCandidate && !part.Inline;
}

internal static class SessionExtensions
{
    internal static async Task<MailItem> RequireAsync(this IReadOnlyMailSession session, MessageKey key,
        CancellationToken token)
    {
        var items = await session.FetchAsync(key.Mailbox, key.Validity, [key.Uid], token);
        return items.FirstOrDefault(x => x.Key == key) ?? throw new MailException("message_not_found");
    }
}
