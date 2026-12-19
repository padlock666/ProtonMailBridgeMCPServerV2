using System.Text.Json.Serialization;

namespace ProtonMailBridgeMcpServer;

internal sealed record MailboxesRequest(bool IncludeCounts = true);
internal sealed record StatusRequest(string Mailbox);
internal sealed record ListRequest(string Mailbox = "INBOX", bool UnreadOnly = false,
    int? Limit = null, string? Cursor = null);
internal sealed record SearchRequest(string? Mailbox = null, string? Query = null,
    string? From = null, string? To = null, string? Cc = null, string? Subject = null,
    string? Body = null, DateOnly? Since = null, DateOnly? Before = null, bool? Unread = null,
    bool? Starred = null, bool? HasAttachment = null, string? AttachmentName = null,
    string? AttachmentExtension = null, long? MinSize = null, long? MaxSize = null,
    int? Limit = null, string? Cursor = null);

internal sealed record EmailRequest(string MessageId, string Format = "text", bool IncludeHeaders = false,
    int Offset = 0, int MaxCharacters = 20_000);
internal sealed record HeadersRequest(string MessageId, string[]? Headers = null);
internal sealed record ThreadRequest(string MessageId, bool IncludeBodies = false, int? Limit = null);
internal sealed record AttachmentsRequest(string MessageId, bool IncludeInline = false);
internal sealed record DownloadRequest(string MessageId, string AttachmentId);

internal sealed record MailboxInfo(string Name, string Type, bool Selectable, int? Total, int? Unread);
internal sealed record MailboxesResult(MailboxInfo[] Mailboxes, bool Partial, string[] Warnings);
internal record Summary(string MessageId, string Mailbox, DateTime Date, string From,
    string[] To, string Subject, bool Unread, bool Starred, long SizeBytes, bool HasAttachment);
internal sealed record Page(Summary[] Items, string? NextCursor, bool Partial, string[] Warnings);
internal sealed record ThreadItem : Summary
{
    internal ThreadItem(Summary summary) : base(summary) { }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Body { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Truncated { get; init; }
}
internal sealed record ThreadResult(ThreadItem[] Items, bool Partial, string[] Warnings);
internal sealed record Attachment(string AttachmentId, string Filename, string ContentType,
    long? EncodedSizeBytes, bool Inline);
internal sealed record EmailResult(Summary Summary, string[] Cc, string[] ReplyTo,
    string Format, string Body, int? NextOffset, bool Truncated, Attachment[] Attachments,
    string[] Warnings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MailHeader[]? Headers = null);
internal sealed record HeadersResult(string MessageId, MailHeader[] Headers);
internal sealed record AttachmentsResult(string MessageId, Attachment[] Attachments);
internal sealed record DownloadResult(string Filename, string Path, long SizeBytes, string ContentType);
