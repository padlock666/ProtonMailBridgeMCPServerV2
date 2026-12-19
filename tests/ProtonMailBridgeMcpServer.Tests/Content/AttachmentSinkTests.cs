using System.Text;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class AttachmentSinkTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string Target => Path.Join(root.FullName, "private", "files");
    private static Attachment Attachment(string name) => new("part", name, "text/plain", null, false);
    private static Task Write(Stream stream, CancellationToken token) =>
        stream.WriteAsync("safe"u8.ToArray(), token).AsTask();

    [TestCleanup]
    public void Cleanup() => root.Delete(true);

    [TestMethod]
    public async Task SanitizesNamesAndPreservesOrdinaryUnicode()
    {
        var sink = new AttachmentSink(Target);
        foreach (var (name, expected) in new[]
        {
            ("../../secret.txt", "secret.txt"),
            ("/tmp/private/absolute.pdf", "absolute.pdf"),
            ("C:\\parent\\sub\\file.ext", "file.ext"),
            ("\n\twe\0ird\u202Efile\r", "weirdfile"),
            ("", "attachment"),
            ("..", "attachment (1)"),
            ("--danger", "danger"),
            (".hidden", "hidden"),
            ("📄 bücher.tsv", "📄 bücher.tsv"),
            (string.Concat(Enumerable.Repeat("📄", 500)), string.Concat(Enumerable.Repeat("📄", 56)))
        })
        {
            var saved = await sink.SaveAsync(Attachment(name), Write, default);
            Assert.AreEqual(expected, saved.Filename);
            Assert.AreEqual(Path.Join(Target, expected), saved.Path);
            Assert.AreEqual(4L, saved.SizeBytes);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(saved.Path));
        }
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Target));
    }

    [TestMethod]
    public async Task SimultaneousSavesDoNotReplaceEachOtherOrFollowExistingSymlinks()
    {
        var sink = new AttachmentSink(Target);
        var file = Attachment("invoice.txt");
        var first = await sink.SaveAsync(file, Write, default);
        await File.WriteAllTextAsync(first.Path, "original");
        string linkPath = Path.Join(Target, "invoice (1).txt");
        File.CreateSymbolicLink(linkPath, first.Path);
        var saves = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
            sink.SaveAsync(file, async (stream, token) =>
            {
                await Task.Yield();
                await stream.WriteAsync(Encoding.UTF8.GetBytes($"value-{index}"), token);
            }, default)));
        Assert.AreEqual("original", await File.ReadAllTextAsync(first.Path));
        Assert.AreEqual(first.Path, new FileInfo(linkPath).LinkTarget);
        for (int i = 0; i < saves.Length; i++)
            Assert.AreEqual($"value-{i}", await File.ReadAllTextAsync(saves[i].Path));
        Assert.HasCount(12, Directory.GetFiles(Target));
    }

    [TestMethod]
    public async Task RejectsUnsafePermissionsSymlinkTraversalAndRelativePaths()
    {
        string symlink = Path.Join(root.FullName, "link");
        var publicDir = Directory.CreateDirectory(Target);
        File.SetUnixFileMode(publicDir.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
        Directory.CreateSymbolicLink(symlink, root.FullName);
        foreach (var path in new[] { Target, symlink, Path.Join(symlink, "child"), "relative", "/", Target + "/../escape" })
        {
            var ex = await Assert.ThrowsAsync<MailException>(() =>
                new AttachmentSink(path).SaveAsync(Attachment("name"), Write, default));
            Assert.AreEqual("unsafe_path", ex.Code);
        }
        Assert.IsEmpty(Directory.GetFiles(Target));
        Assert.IsFalse(Directory.Exists(Path.Join(root.FullName, "child")));
    }

    [TestMethod]
    public async Task DirectorySwapAbortsPublicationAndCleansOriginalHandle()
    {
        string original = Path.Join(root.FullName, "moved");
        foreach (bool symlink in new[] { true, false })
        {
            var ex = await Assert.ThrowsAsync<MailException>(() => new AttachmentSink(Target)
                .SaveAsync(Attachment("mail.txt"), async (stream, token) =>
                {
                    await Write(stream, token);
                    Directory.Move(Target, original);
                    if (symlink)
                        Directory.CreateSymbolicLink(Target, root.FullName);
                    else
                        Directory.CreateDirectory(Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }, default));

            Assert.AreEqual("unsafe_path", ex.Code);
            Assert.IsEmpty(Directory.GetFiles(Target));
            Assert.IsEmpty(Directory.GetFiles(original));
            Assert.IsEmpty(Directory.GetFiles(root.FullName));
            Directory.Delete(Target);
            Directory.Delete(original);
        }
    }

    [TestMethod]
    public async Task ReplacedTemporaryNameIsNeverPublished()
    {
        string unrelated = Path.Join(root.FullName, "original");
        await File.WriteAllTextAsync(unrelated, "untouched");
        var ex = await Assert.ThrowsAsync<MailException>(() =>
            new AttachmentSink(Target).SaveAsync(Attachment("name"), async (stream, token) =>
            {
                await Write(stream, token);
                var name = Directory.GetFiles(Target).Single();
                File.Delete(name);
                File.CreateSymbolicLink(name, unrelated);
            }, default));
        Assert.AreEqual("unsafe_path", ex.Code);
        Assert.AreEqual("untouched", await File.ReadAllTextAsync(unrelated));
        Assert.IsEmpty(Directory.GetFiles(Target));
    }

    [TestMethod]
    public async Task CancellationTimeoutAndIoFailuresRemovePartials()
    {
        using var cts = new CancellationTokenSource();
        var sink = new AttachmentSink(Target);
        var file = Attachment("message");
        foreach (var code in new[] { "download_failed", "timeout" })
        {
            var ex = await Assert.ThrowsAsync<MailException>(() => sink.SaveAsync(file, async (stream, token) =>
            {
                await Write(stream, token);
                Assert.IsFalse(File.Exists(Path.Join(Target, "message")));
                if (code == "timeout")
                    throw new MailException("timeout");
                throw new IOException("synthetic filesystem problem");
            }, cts.Token));
            Assert.AreEqual(code, ex.Code);
            Assert.IsEmpty(Directory.GetFiles(Target));
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => sink.SaveAsync(file, async (stream, token) =>
        {
            await Write(stream, token);
            await cts.CancelAsync();
        }, cts.Token));
        Assert.IsEmpty(Directory.GetFiles(Target));
    }
}
