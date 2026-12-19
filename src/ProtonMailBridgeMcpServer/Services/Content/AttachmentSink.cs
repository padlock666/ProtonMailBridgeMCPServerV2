using System.Globalization;
using System.Text;

namespace ProtonMailBridgeMcpServer;

internal interface IAttachmentSink
{
    Task<DownloadResult> SaveAsync(Attachment attachment, Func<Stream, CancellationToken, Task> write,
        CancellationToken token);
}

internal sealed class AttachmentSink(string directory) : IAttachmentSink
{
    public async Task<DownloadResult> SaveAsync(Attachment attachment, Func<Stream, CancellationToken, Task> write,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string filename = SafeName(attachment.Filename);
        string basename = Path.GetFileNameWithoutExtension(filename);
        string extension = Path.GetExtension(filename);
        using var target = PrivateDirectory.Open(directory, create: true);
        string temporary = $".protonmail-{Guid.NewGuid():N}.part";
        bool pending = false;
        try
        {
            long length;
            await using (var stream = target.Create(temporary))
            {
                pending = true;
                await write(stream, token);
                await stream.FlushAsync(token);
                length = stream.Length;
                token.ThrowIfCancellationRequested();
                target.Verify(directory, temporary, stream.SafeFileHandle);
            }
            for (int i = 0; i < 10_000; i++)
            {
                string candidate = i == 0 ? filename : $"{basename} ({i}){extension}";
                token.ThrowIfCancellationRequested();
                if (target.TryPublish(temporary, candidate))
                {
                    pending = false;
                    return new DownloadResult(candidate, Path.Join(directory, candidate), length, attachment.ContentType);
                }
            }
            throw new MailException("download_failed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MailException("download_failed");
        }
        finally
        {
            if (pending)
                target.RemoveTemporary(temporary);
        }
    }

    private static string SafeName(string name)
    {
        var builder = new StringBuilder();
        int remaining = 225; // Linux NAME_MAX minus room for collision suffixes.
        string basename = Path.GetFileName(name.Replace('\\', '/'));
        foreach (Rune rune in basename.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                continue;
            remaining -= rune.Utf8SequenceLength;
            if (remaining < 0)
                break;
            builder.Append(rune);
        }

        string result = builder.ToString().Trim().TrimStart('.', '-', ' ').Trim();
        return result.Length == 0 ? "attachment" : result;
    }
}
