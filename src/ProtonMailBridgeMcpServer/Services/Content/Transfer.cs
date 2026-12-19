using MimeKit.Encodings;

namespace ProtonMailBridgeMcpServer;

internal static class Transfer
{
    // Never use the encoded BODYSTRUCTURE size to approve a download. The
    // stream can stop at an arbitrary byte inside a MIME escape or quartet.
    public static async Task<bool> DecodeAsync(Stream source, string? encoding, Stream destination,
        long limit, bool allowTruncation, CancellationToken token)
    {
        IMimeDecoder? decoder = encoding?.ToLowerInvariant() switch
        {
            null or "" or "7bit" or "8bit" or "binary" => null,
            "base64" => new Base64Decoder(),
            "quoted-printable" => new QuotedPrintableDecoder(),
            _ => throw new MailException("decode_failed")
        };
        var input = new byte[32 * 1024];
        var output = decoder is null ? input : new byte[decoder.EstimateOutputLength(input.Length) + 8];
        var validator = new TransferValidator();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int received = await source.ReadAsync(input.AsMemory(), token);
            int length = received;
            if (decoder is not null)
            {
                validator.Check(input.AsSpan(0, received), decoder is Base64Decoder);
                length = received == 0
                    ? decoder.Flush(input, 0, 0, output)
                    : decoder.Decode(input, 0, received, output);
            }
            if (length > limit && !allowTruncation)
                throw new MailException("attachment_too_large");
            if (length > 0)
            {
                try
                {
                    await destination.WriteAsync(output.AsMemory(0, (int)Math.Min(length, limit)), token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // This callback runs inside the session's connection error
                    // handler. A disk failure is not an IMAP disconnect.
                    throw new MailException("download_failed");
                }
            }
            if (length > limit)
                return true;
            limit -= length;
            if (received == 0)
                return false;
        }
    }

    // MimeKit deliberately tolerates malformed transfer data. Refuse to
    // publish a file if it would silently skip invalid bytes or trailing input.
    private sealed class TransferValidator
    {
        private int position;
        private bool padded;

        public void Check(ReadOnlySpan<byte> input, bool base64)
        {
            if (input.IsEmpty && position != 0)
                throw new MailException("decode_failed");
            foreach (byte value in input)
            {
                char c = (char)value;
                if (base64)
                {
                    if (c is '\r' or '\n' or ' ' or '\t')
                        continue;
                    if (c == '=' && position >= 2)
                        padded = true;
                    else if (padded || !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/'))
                        throw new MailException("decode_failed");
                    position = (position + 1) % 4;
                }
                else
                {
                    position = (position, c) switch
                    {
                        (0, '=') => 1,
                        (0, _) or (1 or 3, '\n') => 0,
                        (1, '\r') => 3,
                        (1, _) when char.IsAsciiHexDigit(c) => 2,
                        (2, _) when char.IsAsciiHexDigit(c) => 0,
                        _ => throw new MailException("decode_failed")
                    };
                }
            }
        }
    }
}
