using static ProtonMailBridgeMcpServer.Tests.SyntheticMailbox;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class SearchTests
{
    private readonly SyntheticMailbox session = new();
    private readonly FixtureClock clock = new();
    private CancellationToken Token => TestContext.CancellationToken;

    public TestContext TestContext { get; set; } = null!;

    private static async Task ErrorAsync(string expected, Func<Task> action) =>
        Assert.AreEqual(expected, (await Assert.ThrowsAsync<MailException>(action)).Code);

    [TestMethod]
    public async Task DiscoveryPreservesNamesAndReportsUnavailableCounts()
    {
        session.Folders = [new("INBOX", '/', true), new("Labels", '.', false),
            new("Labels.Été", '.', true), new("Folders.一", '.', true)];
        session.Inaccessible.Add("Labels.Été");
        session.Items.Add(Item(5));
        await using var tools = new MailTools(new(), session, clock);
        var all = await tools.Folders.ListAsync(new(), Token);
        Assert.IsTrue(all.Partial);
        CollectionAssert.AreEqual(new[] { "system", "container", "label", "folder" },
            all.Mailboxes.Select(x => x.Type).ToArray());
        Assert.IsNull(all.Mailboxes[1].Unread);
        Assert.IsNull(all.Mailboxes[2].Total);
        Assert.AreEqual(0, all.Mailboxes[3].Total);
        var simple = await tools.Folders.ListAsync(new(false), Token);
        Assert.IsFalse(simple.Partial);
        Assert.IsTrue(simple.Mailboxes.All(x => x.Total == null && x.Unread == null));
        Assert.AreEqual(1, (await tools.Folders.StatusAsync(new("inbox"), Token)).Unread);
        await ErrorAsync("mailbox_not_selectable", () => tools.Folders.StatusAsync(new("Labels"), Token));
        await ErrorAsync("mailbox_not_found", () => tools.Search.ListAsync(new("missing"), Token));
        Assert.IsEmpty((await tools.Search.ListAsync(new("Folders.一"), Token)).Items);
        Assert.IsEmpty(session.Reads);
    }

    [TestMethod]
    public async Task PageSnapshotSkipsVanishedUidsAndRejectsMismatchedOrExpiredCursors()
    {
        session.Items.AddRange([Item(1), Item(2), Item(3) with { Unread = false }, Item(4) with { Sent = null }]);
        await using var tools = new MailTools(new(), session, clock);
        ListRequest request = new(UnreadOnly: true, Limit: 1);
        var first = await tools.Search.ListAsync(request, Token);
        Assert.AreEqual(4u, tools.Ids.Decode(first.Items.Single().MessageId).Uid);
        Assert.AreEqual(Day.AddMinutes(4).UtcDateTime, first.Items[0].Date);
        Assert.IsFalse(first.Partial);
        Assert.IsNotNull(first.NextCursor);
        var next = request with { Cursor = first.NextCursor };
        session.Items.RemoveAt(1);
        session.Items.Add(Item(9));
        var last = await tools.Search.ListAsync(next, Token);
        Assert.AreEqual(1u, tools.Ids.Decode(last.Items.Single().MessageId).Uid);
        Assert.IsTrue(last.Partial);
        Assert.IsNull(last.NextCursor);
        Assert.HasCount(1, session.Searches);
        Assert.IsEmpty(session.Reads);
        await ErrorAsync("invalid_cursor", () => tools.Search.ListAsync(next with { Limit = 2 }, Token));
        await ErrorAsync("invalid_cursor", () => tools.Search.ListAsync(next with { UnreadOnly = false }, Token));
        await ErrorAsync("invalid_cursor", () => tools.Search.SearchAsync(
            new(Mailbox: "INBOX", Unread: true, Limit: 1, Cursor: first.NextCursor), Token));
        session.Generations["INBOX"] = 32;
        await ErrorAsync("invalid_cursor", () => tools.Search.ListAsync(next, Token));
        session.Generations.Clear();
        clock.Now = clock.Now.AddMinutes(5);
        await ErrorAsync("invalid_cursor", () => tools.Search.ListAsync(next, Token));
        await ErrorAsync("invalid_arguments", () => tools.Search.ListAsync(new(Limit: 101), Token));
    }

    [TestMethod]
    public async Task CursorsEvictOldestSnapshotAndCannotSurviveRestart()
    {
        session.Items.AddRange([Item(1), Item(2)]);
        await using var tools = new MailTools(new(), session, clock);
        await using var another = new MailTools(new(), session, clock);
        var page = await tools.Search.ListAsync(new(Limit: 1), Token);
        ListRequest next = new(Limit: 1, Cursor: page.NextCursor);
        await ErrorAsync("invalid_cursor", () => another.Search.ListAsync(next, Token));
        for (int i = 0; i < 16; i++)
            await tools.Search.ListAsync(new(Limit: 1), Token);
        await ErrorAsync("invalid_cursor", () => tools.Search.ListAsync(next, Token));
    }

    [TestMethod]
    public async Task FiltersIntersectWithInclusiveSizeAndExclusiveEndAndDecodeOnlyText()
    {
        var match = Item(1) with
        {
            Unread = false,
            Parts = [Plain with { Encoding = "quoted-printable" }, Pdf, Pdf with { Filename = "other.txt" }]
        };
        session.Items.AddRange([match, Item(2), match with { Key = Item(3).Key, Starred = true },
            match with { Key = Item(4).Key, InternalDate = Day.AddDays(1) },
            match with { Key = Item(5).Key, SizeBytes = 34001 },
            match with { Key = Item(6).Key, InternalDate = Day.AddDays(-1) },
            match with { Key = Item(7).Key, SizeBytes = 33999 }]);
        session.Data = (_, _) => "Caf=C3=A9 statement";
        await using var tools = new MailTools(new(), session, clock);
        SearchRequest request = new(Query: "STATEMENT", Subject: "inv", Body: "CAFÉ", From: "BILL",
            To: "USER", Cc: "team", Unread: false, Starred: false, Since: new(2026, 3, 10),
            Before: new(2026, 3, 11), MinSize: 34000, MaxSize: 34000, HasAttachment: true,
            AttachmentName: "INVOICE", AttachmentExtension: ".pdf");
        var page = await tools.Search.SearchAsync(request, Token);
        Assert.AreEqual(tools.Ids.Encode(match.Key), page.Items.Single().MessageId);
        Assert.IsFalse(page.Partial);
        Assert.IsTrue(session.Reads.Single().BodyCandidate);
        Assert.IsEmpty((await tools.Search.SearchAsync(request with { AttachmentName = "other" }, Token)).Items);
        Assert.IsEmpty((await tools.Search.SearchAsync(new(HasAttachment: false), Token)).Items);
        Assert.HasCount(1, session.Reads);
        await ErrorAsync("invalid_arguments", () => tools.Search.SearchAsync(request with { HasAttachment = false }, Token));
        await ErrorAsync("invalid_arguments", () => tools.Search.SearchAsync(request with { MinSize = 34001 }, Token));
        await ErrorAsync("invalid_arguments", () => tools.Search.SearchAsync(request with { Since = request.Before }, Token));
    }

    [TestMethod]
    public async Task FallbackDeduplicatesOnlyCertainViewsAndPrefersAllMail()
    {
        session.Folders = [new("INBOX", '/', true), new("Starred", '/', true), new("Sent", '/', true),
            new("Folders/t", '/', true), new("Labels/t", '/', true), new("Archive", '/', true)];
        session.Items.AddRange([Item(1, internetId: "a"), Item(1, "Archive", "a"),
            Item(1, "Sent", "a") with { From = "other" }, Item(2), Item(2, "Sent"),
            Item(3, "Labels/t"), Item(4, "Starred")]);
        await using var tools = new MailTools(new(), session, clock);
        var page = await tools.Search.SearchAsync(new(), Token);
        CollectionAssert.AreEqual(new[] { "INBOX", "Sent", "Archive", "Sent" }, page.Items.Select(x => x.Mailbox).ToArray());
        Assert.HasCount(4, session.Searches);
        Assert.IsFalse(page.Partial);
        session.Inaccessible.Add("Sent");
        Assert.IsTrue((await tools.Search.SearchAsync(new(), Token)).Partial);
        session.Inaccessible.UnionWith(["INBOX", "Archive", "Folders/t"]);
        await ErrorAsync("mailbox_not_found", () => tools.Search.SearchAsync(new(), Token));
        session.Folders = [.. session.Folders, new("Tous", '/', true, IsAll: true)];
        session.Items.Add(Item(1, "Tous"));
        Assert.AreEqual("Tous", (await tools.Search.SearchAsync(new(), Token)).Items.Single().Mailbox);
        Assert.AreEqual("Labels/t", (await tools.Search.SearchAsync(new(Mailbox: "Labels/t"), Token)).Items.Single().Mailbox);
        Assert.IsEmpty(session.Reads);
    }

    [TestMethod]
    public async Task CoverageIsSeparateFromPagingAndAllBudgetsAreBounded()
    {
        session.Items.AddRange(Enumerable.Range(1, 2001).Select(i => Item((uint)i)));
        await using var tools = new MailTools(new(), session, clock);
        var page = await tools.Search.SearchAsync(new(), Token);
        Assert.IsTrue(page.Partial);
        Assert.IsNotNull(page.NextCursor);
        Assert.AreEqual(2000, session.Fetched);
        Assert.AreEqual(2001u, tools.Ids.Decode(page.Items[0].MessageId).Uid);
        var none = await tools.Search.SearchAsync(new(Body: "unknown"), Token);
        Assert.IsTrue(none.Partial);
        Assert.IsNull(none.NextCursor);
        Assert.IsEmpty(none.Items);
        Assert.HasCount(100, session.Reads);
        session.Reads.Clear();
        session.Data = (_, _) => new string('a', 5 * 1024 * 1024);
        var large = await tools.Search.SearchAsync(new(Query: "unknown"), Token);
        Assert.IsTrue(large.Partial);
        Assert.HasCount(2, session.Reads);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => tools.Search.SearchAsync(new(), cts.Token));
    }
    [TestMethod]
    public async Task SearchReturnsKnownHitsAtDeadlineButNeverSwallowsCancellation()
    {
        session.Folders = [new("INBOX", '/', true), new("Sent", '/', true)];
        session.Items.Add(Item(5));
        session.BeforeSearch = (name, token) => name == "Sent"
            ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
        await using var tools = new MailTools(new() { Imap = new() { TimeoutSeconds = 1 } }, session, clock);
        var page = await tools.Search.SearchAsync(new(), Token);
        Assert.IsTrue(page.Partial);
        Assert.IsNotEmpty(page.Warnings);
        Assert.AreEqual("INBOX", page.Items.Single().Mailbox);
        using var cts = new CancellationTokenSource();
        var search = tools.Search.SearchAsync(new(), cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => search);
    }
}
