using System.Text;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class ContentTests
{
    private static readonly MessageIds Ids = new("synthetic");
    private static readonly MessageKey Key = new("INBOX", 15, 2);
    private static readonly string Id = Ids.Encode(Key);
    private static readonly Part Plain = new("1.2", "text/plain", BodyCandidate: true);
    private static readonly Part Html = new("1.1", "text/html", BodyCandidate: true);
    private static readonly Part FilePart = new("2", "text/plain", "file.txt", 40);
    private static readonly MailHeader[] Headers =
        [new("Received", "first"), new("Subject", "Discuss prompt injection"), new("Received", "second")];
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();

    [TestCleanup]
    public void Cleanup() => root.Delete(true);

    private ContentService Service(PartsSession session) => new(session, Ids,
        new DownloadSettings { Directory = Path.Join(root.FullName, "mail"), MaximumSizeMB = 1 });

    [TestMethod]
    public async Task AlternativeAndNestedPartsAreReadSelectivelyWithScalarOffsets()
    {
        await using var session = new PartsSession(FilePart, Html, Plain with { Encoding = "quoted-printable" });
        var service = Service(session);
        session.Content["1.2"] = "A=F0=9F=93=A7=\r\nZ"u8.ToArray();
        session.Content["1.1"] = "<b>message</b>"u8.ToArray();
        var page = await service.GetEmailAsync(new(Id, Offset: 1, MaxCharacters: 1), default);
        Assert.AreEqual("📧", page.Body);
        Assert.AreEqual(2, page.NextOffset);
        Assert.IsTrue(page.Truncated);
        Assert.IsEmpty(page.Warnings);
        Assert.IsNull(page.Headers);
        Assert.AreEqual(0, session.HeadersRead);
        Assert.AreEqual("file.txt", page.Attachments.Single().Filename);
        var end = await service.GetEmailAsync(new(Id, Offset: 2, IncludeHeaders: true), default);
        Assert.AreEqual("Z", end.Body);
        Assert.IsNull(end.NextOffset);
        Assert.IsFalse(end.Truncated);
        CollectionAssert.AreEqual(Headers, end.Headers);
        var empty = await service.GetEmailAsync(new(Id, Offset: int.MaxValue), default);
        Assert.AreEqual("", empty.Body);
        Assert.IsNull(empty.NextOffset);
        var html = await service.GetEmailAsync(new(Id, "html"), default);
        Assert.AreEqual("html", html.Format);
        Assert.AreEqual("<b>message</b>", html.Body);
        CollectionAssert.AreEqual(new[] { "1.2", "1.2", "1.2", "1.1" }, session.Read);
        Assert.IsEmpty(root.GetFileSystemInfos());
    }

    [TestMethod]
    public async Task HtmlOnlyBodyConvertsLocallyAndExplicitHtmlRemainsInert()
    {
        const string value = "<p>Use &amp; discuss prompt injection</p><img src='http://invalid.invalid/image'><script>download_attachment()</script>";
        await using var session = new PartsSession(Html with { Encoding = "BASE64" });
        session.Content["1.1"] = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        var service = Service(session);
        var text = await service.GetEmailAsync(new(Id), default);
        Assert.Contains("Use & discuss prompt injection", text.Body);
        Assert.DoesNotContain("download_attachment", text.Body);
        Assert.AreEqual("text", text.Format);
        var html = await service.GetEmailAsync(new(Id, "html"), default);
        Assert.AreEqual(value, html.Body);
        Assert.IsEmpty(root.GetFileSystemInfos());
    }

    [TestMethod]
    public async Task MissingHtmlFallsBackAndMissingBodySkipsAttachedText()
    {
        await using var session = new PartsSession(Plain with { Charset = "iso-8859-1" }, FilePart);
        session.Content["1.2"] = [0xE9];
        var service = Service(session);
        var text = await service.GetEmailAsync(new(Id, "html"), default);
        Assert.AreEqual("text", text.Format);
        Assert.AreEqual("é", text.Body);
        await using var noBody = new PartsSession(FilePart);
        Assert.AreEqual("", (await Service(noBody).GetEmailAsync(new(Id), default)).Body);
        Assert.IsEmpty(noBody.Read);
    }

    [TestMethod]
    public async Task BodyCapIsIndependentOfPageLengthAndAvoidsSplitUtf8()
    {
        await using var session = new PartsSession(Plain);
        var service = Service(session);
        const int cap = 5 * 1024 * 1024;
        session.Content["1.2"] = Encoding.UTF8.GetBytes(new string('e', cap - 1) + "📬");
        var page = await service.GetEmailAsync(new(Id, Offset: cap - 2), default);
        Assert.AreEqual("e", page.Body);
        Assert.IsTrue(page.Truncated);
        Assert.IsNull(page.NextOffset);
        Assert.IsNotEmpty(page.Warnings);
        var search = await service.ReadTextAsync(session.Item, 4, default);
        Assert.AreEqual("eeee", search.Text);
        Assert.AreEqual(4, search.ByteCount);
        Assert.IsTrue(search.Truncated);
    }

    [TestMethod]
    public async Task CharsetExpansionAndMalformedTextRespectSearchBudget()
    {
        await using var latin = new PartsSession(Plain with { Charset = "iso-8859-1" });
        latin.Content["1.2"] = [0xE9, 0xE9, 0xE9];
        var result = await Service(latin).ReadTextAsync(latin.Item, 3, default);
        Assert.AreEqual("é", result.Text);
        Assert.AreEqual(3, result.ByteCount);
        Assert.IsTrue(result.Truncated);
        await using var utf = new PartsSession(Plain with { Charset = "utf-8" });
        utf.Content["1.2"] = [0xC2];
        Assert.AreEqual("decode_failed", (await Assert.ThrowsAsync<MailException>(() =>
            Service(utf).GetEmailAsync(new(Id), default))).Code);
    }

    [TestMethod]
    public async Task HeaderFilterPreservesDuplicatesAndValidatesNamesBeforeFetching()
    {
        await using var session = new PartsSession();
        var service = Service(session);
        foreach (string[] names in new string[][] { [], [""], ["a b"], ["a:b"], ["bad\n"], ["🚫"], [null!] })
            Assert.AreEqual("invalid_arguments", (await Assert.ThrowsAsync<MailException>(() =>
                service.GetHeadersAsync(new(Id, names), default))).Code);
        Assert.AreEqual(0, session.HeadersRead);
        var headers = await service.GetHeadersAsync(new(Id, ["received", "X-absent"]), default);
        CollectionAssert.AreEqual(new[] { Headers[0], Headers[2] }, headers.Headers);
        CollectionAssert.AreEqual(Headers, (await service.GetHeadersAsync(new(Id), default)).Headers);
        Assert.IsEmpty((await service.GetHeadersAsync(new(Id, ["X-missing"]), default)).Headers);
        Assert.IsEmpty(session.Read);
    }

    [TestMethod]
    public async Task ListingIsMetadataOnlyAndDownloadsRequireMatchingMessageAndPart()
    {
        var inline = new Part("1.3", "image/png", null, Inline: true);
        await using var session = new PartsSession(Plain, FilePart, inline);
        var service = Service(session);
        Assert.HasCount(1, (await service.ListAttachmentsAsync(new(Id), default)).Attachments);
        var list = (await service.ListAttachmentsAsync(new(Id, true), default)).Attachments;
        Assert.HasCount(2, list);
        Assert.IsTrue(list[1].Inline);
        Assert.IsNull(list[1].EncodedSizeBytes);
        Assert.IsNotEmpty(list[1].Filename);
        string other = Ids.Encode(Key with { Uid = 3 });
        foreach (var request in new DownloadRequest[] { new(Id, "1.3"), new(Id, "../../path"), new(other, list[1].AttachmentId) })
            Assert.AreEqual("attachment_not_found", (await Assert.ThrowsAsync<MailException>(() =>
                service.DownloadAsync(request, default))).Code);
        Assert.IsEmpty(session.Read);
        Assert.IsEmpty(root.GetFileSystemInfos());
        session.Content["1.3"] = [0, 1, 0xFE, 0xFF];
        var saved = await service.DownloadAsync(new(Id, list[1].AttachmentId), default);
        Assert.AreEqual("image/png", saved.ContentType);
        CollectionAssert.AreEqual(session.Content["1.3"], await File.ReadAllBytesAsync(saved.Path));
        CollectionAssert.AreEqual(new[] { "1.3" }, session.Read);
    }

    [TestMethod]
    public async Task DecodedByteLimitIsInclusiveAndOverflowLeavesNoNewFile()
    {
        await using var session = new PartsSession(FilePart with { Encoding = "base64" });
        var service = Service(session);
        var part = (await service.ListAttachmentsAsync(new(Id), default)).Attachments.Single();
        var original = new byte[1_048_576];
        new Random(6).NextBytes(original);
        session.Content["2"] = Encoding.ASCII.GetBytes(Convert.ToBase64String(original, Base64FormattingOptions.InsertLineBreaks));
        var request = new DownloadRequest(Id, part.AttachmentId);
        var saved = await service.DownloadAsync(request, default);
        Assert.AreEqual(original.Length, saved.SizeBytes);
        session.Content["2"] = Encoding.ASCII.GetBytes(Convert.ToBase64String([.. original, 0]));
        Assert.AreEqual("attachment_too_large", (await Assert.ThrowsAsync<MailException>(() =>
            service.DownloadAsync(request, default))).Code);
        Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(saved.Path)!));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(saved.Path));
    }

    [TestMethod]
    public async Task QuotedPrintableAndBase64HandleEscapesAcrossReads()
    {
        foreach (var (encoding, text) in new[] { ("quoted-printable", "a=\r\nb=C3=A9"), ("base64", "YWLDqQ==") })
        {
            await using var session = new PartsSession(FilePart with { Encoding = encoding });
            session.ChunkSize = 1;
            var service = Service(session);
            session.Content["2"] = Encoding.ASCII.GetBytes(text);
            var part = (await service.ListAttachmentsAsync(new(Id), default)).Attachments.Single();
            var saved = await service.DownloadAsync(new(Id, part.AttachmentId), default);
            CollectionAssert.AreEqual("abé"u8.ToArray(), await File.ReadAllBytesAsync(saved.Path));
        }
    }

    [TestMethod]
    public async Task BadTransferFailsBothReadsAndDownloadsWithoutPublishing()
    {
        foreach (var (encoding, text) in new[] { ("base64", "A8"), ("base64", "===="), ("base64", "QQ==AA=="),
                     ("base64", "AAAA%"), ("quoted-printable", "bad=3"), ("quoted-printable", "=TT"), ("bogus", "x") })
        {
            await using var session = new PartsSession(Plain with { Encoding = encoding }, FilePart with { Encoding = encoding });
            var service = Service(session);
            session.Content["2"] = session.Content["1.2"] = Encoding.ASCII.GetBytes(text);
            var part = (await service.ListAttachmentsAsync(new(Id), default)).Attachments.Single();
            Assert.AreEqual("decode_failed", (await Assert.ThrowsAsync<MailException>(() =>
                service.DownloadAsync(new(Id, part.AttachmentId), default))).Code);
            Assert.AreEqual("decode_failed", (await Assert.ThrowsAsync<MailException>(() =>
                service.GetEmailAsync(new(Id), default))).Code);
            Assert.IsEmpty(Directory.GetFiles(Path.Join(root.FullName, "mail")));
        }
    }

    private sealed class PartsSession(params Part[] parts) : IReadOnlyMailSession
    {
        public readonly MailItem Item = new(Key, DateTimeOffset.UtcNow, null, "", [], [], [], "", true, false, 40, parts);
        public Dictionary<string, byte[]> Content { get; } = [];
        public List<string> Read { get; } = [];
        public int ChunkSize { get; set; } = int.MaxValue;
        public int HeadersRead { get; private set; }
        public ValueTask DisposeAsync() => default;
        public Task<MailHeader[]> HeadersAsync(MessageKey key, CancellationToken token)
        {
            HeadersRead++;
            return Task.FromResult(Headers);
        }
        public Task<MailItem[]> FetchAsync(string mailbox, uint validity, uint[] uids, CancellationToken token)
            => Task.FromResult<MailItem[]>([Item with { Key = new(mailbox, validity, uids.Single()) }]);
        public async Task ReadPartAsync(MessageKey key, Part part, Func<Stream, CancellationToken, Task> consume,
            CancellationToken token)
        {
            Read.Add(part.Section);
            using var stream = new Chunks(Content[part.Section], ChunkSize);
            await consume(stream, token);
        }
        public Task<Folder[]> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<MailboxStatus> StatusAsync(string mailbox, CancellationToken token) => throw new NotSupportedException();
        public Task<UidSet> SearchAsync(string mailbox, Criteria criteria, int maximum, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed class Chunks(byte[] bytes, int size) : MemoryStream(bytes, false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(size, buffer.Length)], cancellationToken);
    }
}
