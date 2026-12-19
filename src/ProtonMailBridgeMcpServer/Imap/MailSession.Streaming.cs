using MailKit;

namespace ProtonMailBridgeMcpServer;

internal sealed partial class MailSession
{
    public Task ReadPartAsync(MessageKey key, Part part, Func<Stream, CancellationToken, Task> consume,
        CancellationToken token)
    {
        if (part.Section.Length is 0 or > 1024 ||
            part.Section.Split('.').Any(s => s.Length == 0 || s[0] == '0' || !s.All(char.IsAsciiDigit)))
            throw new MailException("decode_failed");

        bool started = false;
        return ExecuteAsync(async (imap, ct) =>
        {
            var folder = await OpenAsync(imap, key.Mailbox, key.Validity, ct);
            await using var stream = new PartStream(folder, key, part, ct);
            await stream.FillAsync(ct);
            started = true;
            try { await consume(stream, ct); }
            catch (IOException) when (!stream.ReadFailed)
            {
                // A failed destination write is not a transport failure.
                throw new MailException("download_failed");
            }
            return true;
        }, token, canReplay: () => !started);
    }

    private sealed class PartStream(IMailFolder folder, MessageKey key, Part part, CancellationToken operation)
        : Stream
    {
        private const int ChunkSize = 64 * 1024;
        private readonly byte[] chunk = new byte[ChunkSize];
        private long offset;
        private int index;
        private int length;
        private bool eof;
        private bool disposed;
        public bool ReadFailed { get; private set; }

        public async Task FillAsync(CancellationToken token)
        {
            await using var data = await folder.GetStreamAsync(new UniqueId(key.Validity, key.Uid),
                part.Section, offset, ChunkSize, token);
            if (folder.UidValidity != key.Validity)
                throw new MailException("stale_message");

            length = await data.ReadAtLeastAsync(chunk, ChunkSize, throwOnEndOfStream: false, token);
            index = 0;
            offset = checked(offset + length);
            eof = length < ChunkSize;
            if (part.EncodedSizeBytes is { } expected && (offset > expected || (eof && offset != expected)))
                throw new MailException("decode_failed");
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            operation.ThrowIfCancellationRequested();
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return 0;
            if (index == length && !eof)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(operation, cancellationToken);
                try { await FillAsync(linked.Token); }
                catch (IOException)
                {
                    ReadFailed = true;
                    throw;
                }
            }
            int read = Math.Min(buffer.Length, length - index);
            chunk.AsMemory(index, read).CopyTo(buffer);
            index += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(start, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            disposed = true;
            base.Dispose(disposing);
        }

        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int start, int count) => throw new NotSupportedException();
        public override long Seek(long value, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    }
}
