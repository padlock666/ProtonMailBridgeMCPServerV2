using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using MimeKit;
using MimeKit.Text;

namespace ProtonMailBridgeMcpServer;

internal sealed record DecodedBody(string Text, bool Truncated, int ByteCount);

internal sealed class ContentService(IReadOnlyMailSession session, MessageIds ids,
    DownloadSettings settings, IAttachmentSink? sink = null)
{
    private const int BodyLimit = 5 * 1024 * 1024;
    private readonly IAttachmentSink files = sink ?? new AttachmentSink(settings.Directory);

    internal static void Validate(EmailRequest request)
    {
        if (request.Format is not ("text" or "html") || request.Offset < 0 || request.MaxCharacters is < 1 or > 100_000)
            throw new MailException("invalid_arguments");
    }

    internal static void Validate(HeadersRequest request)
    {
        if (request.Headers is { } names && (names.Length == 0 || names.Any(name =>
                string.IsNullOrEmpty(name) || name.Any(c => c is < '!' or > '~' or ':'))))
            throw new MailException("invalid_arguments");
    }

    public async Task<EmailResult> GetEmailAsync(EmailRequest request, CancellationToken token)
    {
        Validate(request);
        var item = await session.RequireAsync(ids.Decode(request.MessageId), token);
        var (decoded, format) = await ReadBodyAsync(item, request.Format == "html", BodyLimit, token);
        var (text, next) = Slice(decoded.Text, request.Offset, request.MaxCharacters);
        var headers = request.IncludeHeaders ? await session.HeadersAsync(item.Key, token) : null;
        return new EmailResult(ids.Summary(item), item.Cc, item.ReplyTo, format, text, next,
            next.HasValue || decoded.Truncated, Describe(item, false),
            decoded.Truncated ? ["Body exceeded the decoding limit. Only the initial text is available."] : [],
            headers);
    }

    public async Task<HeadersResult> GetHeadersAsync(HeadersRequest request, CancellationToken token)
    {
        Validate(request);
        var key = ids.Decode(request.MessageId);
        var headers = await session.HeadersAsync(key, token);
        if (request.Headers is not null)
        {
            var selected = request.Headers.ToHashSet(StringComparer.OrdinalIgnoreCase);
            headers = headers.Where(header => selected.Contains(header.Name)).ToArray();
        }
        return new HeadersResult(request.MessageId, headers);
    }

    public async Task<AttachmentsResult> ListAttachmentsAsync(AttachmentsRequest request, CancellationToken token)
    {
        var item = await session.RequireAsync(ids.Decode(request.MessageId), token);
        return new AttachmentsResult(request.MessageId, Describe(item, request.IncludeInline));
    }

    public async Task<DownloadResult> DownloadAsync(DownloadRequest request, CancellationToken token)
    {
        var item = await session.RequireAsync(ids.Decode(request.MessageId), token);
        var part = item.Parts.FirstOrDefault(p => !p.BodyCandidate &&
            AttachmentId(request.MessageId, p) == request.AttachmentId) ?? throw new MailException("attachment_not_found");

        // Match a freshly discovered part. Never parse caller input into a section.
        long maximum = checked(settings.MaximumSizeMB * 1_048_576L);
        return await files.SaveAsync(Descriptor(request.MessageId, part), (output, ct) =>
            session.ReadPartAsync(item.Key, part, (input, readToken) =>
                Transfer.DecodeAsync(input, part.Encoding, output, maximum, false, readToken), ct), token);
    }

    private Attachment[] Describe(MailItem item, bool includeInline)
    {
        string id = ids.Encode(item.Key);
        return item.Parts.Where(p => !p.BodyCandidate && (includeInline || !p.Inline))
            .Select(part => Descriptor(id, part)).ToArray();
    }

    private static Attachment Descriptor(string messageId, Part part) =>
        new(AttachmentId(messageId, part),
            string.IsNullOrWhiteSpace(part.Filename) ? $"attachment-{part.Section}" : part.Filename,
            part.ContentType, part.EncodedSizeBytes, part.Inline);

    private static string AttachmentId(string messageId, Part part) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes($"1:{messageId}:{part.Section}")));

    public async Task<DecodedBody> ReadTextAsync(MailItem item, int maximumBytes, CancellationToken token) =>
        (await ReadBodyAsync(item, false, Math.Min(BodyLimit, maximumBytes), token)).Body;

    private async Task<(DecodedBody Body, string Format)> ReadBodyAsync(MailItem item,
        bool htmlRequested, int maximumBytes, CancellationToken token)
    {
        Part? Find(string type) => item.Parts.FirstOrDefault(part =>
            part.BodyCandidate && part.ContentType.Equals(type, StringComparison.OrdinalIgnoreCase));
        var plain = Find("text/plain");
        var html = Find("text/html");
        var selected = htmlRequested ? html ?? plain : plain ?? html;
        if (selected is null)
            return (new DecodedBody("", false, 0), "text");

        using var buffer = new MemoryStream();
        bool truncated = false;
        await session.ReadPartAsync(item.Key, selected, async (source, ct) =>
        {
            truncated = await Transfer.DecodeAsync(source, selected.Encoding, buffer, maximumBytes, true, ct);
        }, token);
        token.ThrowIfCancellationRequested();
        try
        {
            string text = DecodeText(buffer, selected.Charset, truncated);
            if (selected == html && !htmlRequested)
            {
                text = new HtmlToText { MaxOutputLength = BodyLimit }.Convert(text);
            }
            // Charset conversion or generated HTML text can expand the
            // content. Charge the larger representation against the scan.
            int cost = Math.Max((int)buffer.Length, Encoding.UTF8.GetByteCount(text));
            if (cost > maximumBytes)
            {
                int remaining = maximumBytes, end = 0;
                foreach (Rune rune in text.EnumerateRunes())
                {
                    if (remaining < rune.Utf8SequenceLength)
                        break;
                    remaining -= rune.Utf8SequenceLength;
                    end += rune.Utf16SequenceLength;
                }
                text = text[..end];
                cost = maximumBytes;
                truncated = true;
            }
            token.ThrowIfCancellationRequested();
            return (new DecodedBody(text, truncated, cost), htmlRequested && selected == html ? "html" : "text");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException)
        {
            throw new MailException("decode_failed");
        }
    }

    private static string DecodeText(MemoryStream buffer, string? charset, bool truncated)
    {
        var encoding = string.IsNullOrEmpty(charset) ? Encoding.UTF8 :
            new ContentType("text", "plain") { Charset = charset }.CharsetEncoding
                ?? throw new MailException("decode_failed");
        var decoder = encoding.GetDecoder();
        decoder.Fallback = DecoderFallback.ExceptionFallback;
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        // A hard byte cap can cut a valid multibyte scalar in half. Do not
        // flush that incomplete character into the last page.
        int count = decoder.GetCharCount(bytes, flush: !truncated);
        var chars = new char[count];
        decoder.GetChars(bytes, chars, flush: !truncated);
        return new string(chars);
    }

    internal static (string Text, int? NextOffset) Slice(string text, int offset, int maximum)
    {
        int position = 0, start = 0, count = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (count < offset)
                start += rune.Utf16SequenceLength;
            else if (count - offset == maximum)
                return (text[start..position], count);
            position += rune.Utf16SequenceLength;
            count++;
        }
        return (text[start..], null);
    }
}
