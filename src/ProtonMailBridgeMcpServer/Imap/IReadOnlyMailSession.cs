namespace ProtonMailBridgeMcpServer;

internal interface IReadOnlyMailSession : IAsyncDisposable
{
    Task<Folder[]> ListAsync(CancellationToken token);
    Task<MailboxStatus> StatusAsync(string mailbox, CancellationToken token);

    // Newest UIDs first, up to maximum. No raw search syntax.
    Task<UidSet> SearchAsync(string mailbox, Criteria criteria, int maximum, CancellationToken token);
    Task<MailItem[]> FetchAsync(string mailbox, uint validity, uint[] uids, CancellationToken token);
    Task<MailHeader[]> HeadersAsync(MessageKey key, CancellationToken token);

    // Encoded bytes of a known section. Keep the gate until consume finishes.
    Task ReadPartAsync(MessageKey key, Part part, Func<Stream, CancellationToken, Task> consume,
        CancellationToken token);
}

internal sealed record Folder(string Name, char Delimiter, bool Selectable,
    bool IsAll = false, bool IsStarred = false);
internal sealed record MailboxStatus(string Mailbox, int Total, int Unread, uint? UidNext, uint UidValidity);
internal sealed record MessageKey(string Mailbox, uint Validity, uint Uid);
internal sealed record UidSet(uint Validity, uint[] Uids, bool More = false);

// LinkId matches Message-ID OR References OR In-Reply-To. Values exclude angle brackets.
internal sealed record Criteria(DateOnly? Since = null, DateOnly? Before = null,
    bool? Unread = null, bool? Starred = null, long? MinSize = null, long? MaxSize = null,
    string? LinkId = null);

internal sealed record MailHeader(string Name, string Value);

// Leaf parts in document order. Omit children of attached messages.
// BodyCandidate excludes attached/named files and inline resources.
internal sealed record Part(string Section, string ContentType, string? Filename = null,
    long? EncodedSizeBytes = null, string? Encoding = null, string? Charset = null,
    bool Inline = false, bool BodyCandidate = false);

internal sealed record MailItem(MessageKey Key, DateTimeOffset InternalDate, DateTimeOffset? Sent,
    string From, string[] To, string[] Cc, string[] ReplyTo, string Subject, bool Unread,
    bool Starred, long SizeBytes, Part[] Parts, string? InternetId = null,
    string[]? References = null, string[]? InReplyTo = null);
