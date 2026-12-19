using System.Text;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class MailSessionTests
{
    private static readonly MessageKey Inbox = new("INBOX", 31, 42);
    private static readonly Part Attachment = new("2", "application/pdf", EncodedSizeBytes: 65540);
    private static readonly CancellationToken Token = CancellationToken.None;

    [TestMethod]
    [DataRow("StartTls")]
    [DataRow("SslOnConnect")]
    public async Task RequiredTlsThenReadOnlyUidOperations(string security)
    {
        await using var bridge = new ScriptedBridge(security) { Plain = security == "StartTls", Unselect = security == "StartTls" };
        await using var mail = new MailSession(bridge.Settings, bridge);
        Assert.AreEqual(0, bridge.Lookups);
        var folders = await mail.ListAsync(Token);
        Assert.IsTrue(folders.Any(f => f.Name == "Labels" && !f.Selectable));
        var found = await mail.SearchAsync("INBOX", new Criteria(new(2026, 1, 1), new(2026, 4, 1),
            false, false, 70512, 70512), 1, Token);
        Assert.AreEqual(31U, found.Validity);
        CollectionAssert.AreEqual(new uint[] { 42 }, found.Uids);
        Assert.IsTrue(found.More);

        var item = (await mail.FetchAsync("INBOX", 31, [42], Token)).Single();
        Assert.AreEqual(Inbox, item.Key);
        Assert.AreEqual("📦", item.Subject);
        Assert.AreEqual("a@example.test", item.InternetId);
        Assert.AreEqual("a@example.test", item.From);
        Assert.AreEqual("x@example.test", item.InReplyTo!.Single());
        CollectionAssert.AreEqual(new[] { "p@example.test", "x@example.test" }, item.References);
        Assert.IsTrue(item.Starred && item.Unread);
        Assert.AreEqual(70512L, item.SizeBytes);
        Assert.IsTrue(item.Parts[0].BodyCandidate);
        Assert.AreEqual("bill.pdf", item.Parts[1].Filename);
        Assert.IsFalse(item.Parts[1].BodyCandidate);
        Assert.AreEqual(65540L, item.Parts[1].EncodedSizeBytes);
        var headers = await mail.HeadersAsync(item.Key, Token);
        Assert.AreEqual("📦", headers.Single(h => h.Name == "Subject").Value);
        CollectionAssert.AreEqual(new[] { "one", "two" }, headers.Where(h => h.Name == "Received")
            .Select(h => h.Value).ToArray());

        using var buffer = new MemoryStream();
        await mail.ReadPartAsync(item.Key, item.Parts[0], (s, ct) => s.CopyToAsync(buffer, ct), Token);
        Assert.AreEqual("body", Encoding.ASCII.GetString(buffer.ToArray()));
        Assert.IsFalse(bridge.Commands.Any(c => c.Contains("[2]", StringComparison.Ordinal)));
        buffer.SetLength(0);
        await mail.ReadPartAsync(item.Key, item.Parts[1], (s, ct) => s.CopyToAsync(buffer, ct), Token);
        Assert.AreEqual(65540L, buffer.Length);
        Assert.AreEqual("AQID", Encoding.ASCII.GetString(buffer.ToArray()[^4..]));
        var status = await mail.StatusAsync("inbox", Token);
        Assert.AreEqual(new MailboxStatus("INBOX", 2, 1, 59, 31), status);
        Assert.AreEqual(1, bridge.Lookups);
        Assert.AreEqual(1, bridge.Connections);
        var commands = bridge.Commands;
        Assert.AreEqual(security == "StartTls", commands.Contains("STARTTLS"));
        Assert.IsTrue(commands.Contains(bridge.Plain ? "AUTHENTICATE PLAIN" : "LOGIN"));
        Assert.IsTrue(commands.Contains("EXAMINE INBOX"));
        Assert.AreEqual(bridge.Unselect, commands.Contains("UNSELECT"));
        var search = commands.Single(c => c.StartsWith("UID SEARCH ", StringComparison.Ordinal));
        foreach (var filter in new[] { "SINCE 1-Jan-2026", "BEFORE 1-Apr-2026", "SEEN", "UNFLAGGED",
            "LARGER 70511", "SMALLER 70513" })
            Assert.Contains(filter, search);
        Assert.IsTrue(commands.Where(c => c.StartsWith("UID FETCH ", StringComparison.Ordinal))
            .All(c => c.Contains("BODY.PEEK[", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("StartTls", false, false, true)]
    [DataRow("StartTls", true, false, false)]
    [DataRow("SslOnConnect", true, false, false)]
    [DataRow("SslOnConnect", false, true, false)]
    public async Task InvalidTlsNeverLooksUpOrSendsCredentials(string security, bool expired, bool wrongPin, bool missing)
    {
        await using var bridge = new ScriptedBridge(security, expired, wrongPin) { MissingStartTls = missing };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var error = await Assert.ThrowsAsync<MailException>(() => mail.ListAsync(Token));
        Assert.AreEqual("tls_error", error.Code);
        Assert.AreEqual(0, bridge.Lookups);
        Assert.AreEqual(1, bridge.Connections);
        Assert.IsFalse(bridge.Commands.Any(c => c is "LOGIN" or "INSECURE"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BadLoginDoesNotRetry(bool plain)
    {
        await using var bridge = new ScriptedBridge { BadLogin = true, Plain = plain };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var error = await Assert.ThrowsAsync<MailException>(() => mail.ListAsync(Token));
        Assert.AreEqual("authentication_failed", error.Code);
        Assert.AreEqual(1, bridge.Commands.Count(c => c is "LOGIN" or "AUTHENTICATE PLAIN"));
        Assert.AreEqual(1, bridge.Connections);
        Assert.AreEqual(1, bridge.Lookups);
    }

    [TestMethod]
    public async Task ReconnectReopensReadOnlyAndRechecksGeneration()
    {
        await using var bridge = new ScriptedBridge { DropFetches = 1, ChangeGeneration = true };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var error = await Assert.ThrowsAsync<MailException>(() => mail.HeadersAsync(Inbox, Token));
        Assert.AreEqual("stale_message", error.Code);
        Assert.AreEqual(2, bridge.Connections);
        Assert.AreEqual(2, bridge.Commands.Count(c => c == "EXAMINE INBOX"));
        Assert.AreEqual(1, bridge.Commands.Count(c => c.StartsWith("UID FETCH ", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task InterruptedSearchRetriesOnlyOnce(int dropped)
    {
        await using var bridge = new ScriptedBridge { DropSearches = dropped };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var call = mail.SearchAsync("INBOX", new Criteria(LinkId: "a@example.test"), 20, Token);
        if (dropped == 1)
        {
            var result = await call;
            CollectionAssert.AreEqual(new uint[] { 42, 11 }, result.Uids);
            string command = bridge.Commands.Last();
            foreach (var filter in new[] { "Message-ID", "In-Reply-To", "References", "a@example.test" })
                Assert.Contains(filter, command);
        }
        else
        {
            var error = await Assert.ThrowsAsync<MailException>(() => call);
            Assert.AreEqual("bridge_unavailable", error.Code);
        }
        Assert.AreEqual(2, bridge.Connections);
    }

    [TestMethod]
    public async Task GateCoversStreamingAndSwitchesToIntendedMailbox()
    {
        await using var bridge = new ScriptedBridge();
        await using var mail = new MailSession(bridge.Settings, bridge);
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task stream = mail.ReadPartAsync(Inbox, Attachment, async (part, token) =>
        {
            inside.SetResult();
            await release.Task.WaitAsync(token);
            await part.CopyToAsync(Stream.Null, token);
        }, Token);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancel = new CancellationTokenSource();
        var waiting = mail.HeadersAsync(Inbox, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        var sent = mail.HeadersAsync(Inbox with { Mailbox = "Sent" }, Token);
        var inbox = mail.HeadersAsync(Inbox, Token);
        Assert.IsFalse(sent.IsCompleted);
        Assert.IsFalse(inbox.IsCompleted);
        release.SetResult();
        await stream;
        Assert.AreEqual("Sent", (await sent)[0].Value);
        Assert.AreEqual("INBOX", (await inbox)[0].Value);
        Assert.AreEqual(1, bridge.Connections);
        Assert.IsGreaterThan(Array.FindIndex(bridge.Commands, x => x.Contains("[2]<65536.", StringComparison.Ordinal)),
            Array.IndexOf(bridge.Commands, "EXAMINE Sent"));
    }

    [TestMethod]
    public async Task InterruptedPartIsNeverReplayedAfterConsumerStarts()
    {
        await using var bridge = new ScriptedBridge { DropSecondChunk = true };
        await using var mail = new MailSession(bridge.Settings, bridge);
        int consumers = 0;
        var error = await Assert.ThrowsAsync<MailException>(() =>
            mail.ReadPartAsync(Inbox, Attachment, async (part, ct) =>
            {
                consumers++;
                await part.CopyToAsync(Stream.Null, ct);
            }, Token));
        Assert.AreEqual("bridge_unavailable", error.Code);
        Assert.AreEqual(1, consumers);
        Assert.AreEqual(1, bridge.Connections);
    }

    [TestMethod]
    public async Task RejectsTruncatedAndInvalidSections()
    {
        await using var bridge = new ScriptedBridge();
        await using var mail = new MailSession(bridge.Settings, bridge);
        foreach (var section in new[] { "", "0", "1.01", "1] FLAGS", "TEXT", "2..1", "1" })
        {
            var error = await Assert.ThrowsAsync<MailException>(() => mail.ReadPartAsync(Inbox,
                new Part(section, "text/plain", EncodedSizeBytes: 5), (part, ct) => part.CopyToAsync(Stream.Null, ct), Token));
            Assert.AreEqual("decode_failed", error.Code);
        }
        Assert.AreEqual(1, bridge.Commands.Count(c => c.StartsWith("UID FETCH ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task DeadlineDiscardsStalledConnection()
    {
        await using var bridge = new ScriptedBridge { StallSearch = true };
        await using var mail = new MailSession(bridge.Settings with { TimeoutSeconds = 1 }, bridge);
        var error = await Assert.ThrowsAsync<MailException>(() => mail.SearchAsync("INBOX", new(), 1, Token));
        Assert.AreEqual("timeout", error.Code);
        Assert.AreEqual(1, bridge.Connections);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ShutdownAndCallerCancellationBothInterruptStalledReads(bool shutdown)
    {
        await using var bridge = new ScriptedBridge { StallSearch = true };
        var mail = new MailSession(bridge.Settings, bridge);
        using var source = new CancellationTokenSource();
        var request = mail.SearchAsync("INBOX", new(), 1, source.Token);
        await bridge.SearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (shutdown)
            await mail.DisposeAsync();
        else
            await source.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        if (!shutdown)
            await mail.DisposeAsync();
        Assert.AreEqual(1, bridge.Connections);
    }

    [TestMethod]
    public async Task MimeSelectionUsesNestedStructureOnlyAndSkipsAttachedMessageChildren()
    {
        const string related = """
            (("image" "png" NIL "<logo>" NIL "base64" 8)
            ("text" "html" ("charset" "utf-8") "<root>" NIL "7bit" 125 4)
            "related" ("start" "<root>"))
            """;
        const string alternative = """
            (("text" "plain" ("charset" "utf-8") NIL NIL "quoted-printable" 4 1)
            """ + related + " \"alternative\")";
        const string enclosed = """
            ("message" "rfc822" NIL NIL NIL "7bit" 255
            """ + " " + ScriptedBridge.Envelope + """
             ("text" "plain" NIL NIL NIL "7bit" 9 2) 12 NIL ("attachment" ("filename" "forward.eml")))
            """;
        const string named = """
            ("text" "plain" ("name" "notes.txt") NIL NIL "7bit" 6 1)
            """;
        await using var bridge = new ScriptedBridge
        {
            Structure = $"({alternative}{enclosed}{named} \"mixed\")".ReplaceLineEndings(" ")
        };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var item = (await mail.FetchAsync("INBOX", 31, [42], Token)).Single();
        Assert.HasCount(5, item.Parts);
        CollectionAssert.AreEqual(new[] { "1.1", "1.2.2" },
            item.Parts.Where(p => p.BodyCandidate).Select(p => p.Section).ToArray());
        var inline = item.Parts.Single(p => p.Inline);
        Assert.AreEqual("image/png", inline.ContentType);
        CollectionAssert.AreEqual(new[] { "forward.eml", "notes.txt" },
            item.Parts.Where(MessageIds.IsAttachment).Select(p => p.Filename).ToArray());
        Assert.IsFalse(bridge.Commands.Any(c => c.Contains("BODY.PEEK[1", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task SingleTextBodyUsesSectionOneAndReadableBytes()
    {
        await using var bridge = new ScriptedBridge
        {
            Structure = "(\"text\" \"plain\" NIL NIL NIL \"7bit\" 4 1)"
        };
        await using var mail = new MailSession(bridge.Settings, bridge);
        var item = (await mail.FetchAsync("INBOX", 31, [42], Token)).Single();
        var body = item.Parts.Single();
        Assert.AreEqual("1", body.Section);
        Assert.IsTrue(body.BodyCandidate);
        using var buffer = new MemoryStream();
        await mail.ReadPartAsync(item.Key, body, (s, ct) => s.CopyToAsync(buffer, ct), Token);
        Assert.AreEqual("body", Encoding.ASCII.GetString(buffer.ToArray()));
    }

    [TestMethod]
    public async Task DestinationFailureDoesNotRetryOrBreakTheSession()
    {
        await using var bridge = new ScriptedBridge();
        await using var mail = new MailSession(bridge.Settings with { TimeoutSeconds = int.MaxValue }, bridge);
        var failure = await Assert.ThrowsAsync<MailException>(() =>
            mail.ReadPartAsync(Inbox, Attachment, (_, _) => throw new IOException(), Token));
        Assert.AreEqual("download_failed", failure.Code);
        await mail.HeadersAsync(Inbox, Token);
        Assert.AreEqual(1, bridge.Connections);
        Assert.AreEqual(1, bridge.Commands.Count(c => c.Contains("[2]", StringComparison.Ordinal)));
    }
}
