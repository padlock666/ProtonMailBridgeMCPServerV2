using MailKit;
using MimeKit;
using MimeKit.Utils;

namespace ProtonMailBridgeMcpServer;

internal sealed partial class MailSession
{
    private static MailItem Project(MessageKey key, IMessageSummary summary)
    {
        if (summary.Envelope is not { } envelope || summary.Body is null || summary.Size is null ||
            summary.InternalDate is null || summary.Flags is null)
            throw new MailException("decode_failed");

        string[] Links(HeaderId id) => summary.Headers?.Where(h => h.Id == id)
            .SelectMany(h => MimeUtils.EnumerateReferences(h.Value))
            .Where(s => s.Length is > 0 and <= 998 && !s.Any(char.IsControl))
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];
        static string[] Addresses(InternetAddressList addresses) => addresses.Select(a => a.ToString()).ToArray();

        var parts = new List<Part>();
        Collect(summary.Body, parts, false, 0);
        var ids = Links(HeaderId.MessageId);
        return new MailItem(key, summary.InternalDate.Value, envelope.Date,
            envelope.From.ToString(), Addresses(envelope.To), Addresses(envelope.Cc), Addresses(envelope.ReplyTo),
            envelope.Subject ?? "", !summary.Flags.Value.HasFlag(MessageFlags.Seen),
            summary.Flags.Value.HasFlag(MessageFlags.Flagged), summary.Size.Value, parts.ToArray(),
            ids.Length == 1 ? ids[0] : null, Links(HeaderId.References), Links(HeaderId.InReplyTo));
    }

    private static void Collect(BodyPart node, List<Part> parts, bool resource, int depth)
    {
        if (depth > 64 || parts.Count >= 10000)
            throw new MailException("decode_failed");

        var type = node.ContentType;
        var section = node.PartSpecifier.Length > 0 ? node.PartSpecifier : "1";
        if (node is BodyPartMultipart multi)
        {
            if (depth > 0 && (multi.ContentDisposition?.IsAttachment == true ||
                multi.ContentDisposition?.FileName != null || type.Name != null))
            {
                parts.Add(new Part(section, type.MimeType, multi.ContentDisposition?.FileName ?? type.Name,
                    Inline: multi.ContentDisposition?.IsAttachment == false));
                return;
            }

            // In multipart/related the root may be selected by a Content-ID.
            var related = type.IsMimeType("multipart", "related");
            var root = 0;
            if (related && type.Parameters["start"] is { } start)
            {
                for (int i = 0; i < multi.BodyParts.Count; i++)
                {
                    if (multi.BodyParts[i] is BodyPartBasic child && child.ContentId?.Trim('<', '>') == start.Trim('<', '>'))
                        root = i;
                }
            }
            for (int i = 0; i < multi.BodyParts.Count; i++)
                Collect(multi.BodyParts[i], parts, resource || (related && i != root), depth + 1);
            return;
        }

        // message/rfc822 is one attached file. Never descend into its message.
        if (node is not BodyPartBasic leaf)
            throw new MailException("decode_failed");
        var body = !resource && !leaf.IsAttachment && string.IsNullOrEmpty(leaf.FileName) &&
            leaf is BodyPartText text && (text.IsPlain || text.IsHtml);
        var inline = !body && !leaf.IsAttachment && (resource || leaf.ContentId != null ||
            string.Equals(leaf.ContentDisposition?.Disposition, "inline", StringComparison.OrdinalIgnoreCase));
        parts.Add(new Part(section, type.MimeType, leaf.FileName, leaf.Octets,
            leaf.ContentTransferEncoding, type.Charset, inline, body));
    }
}
