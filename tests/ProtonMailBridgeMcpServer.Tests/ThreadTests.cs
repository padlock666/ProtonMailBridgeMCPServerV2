using static ProtonMailBridgeMcpServer.Tests.SyntheticMailbox;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class ThreadTests
{
    private readonly SyntheticMailbox session = new();
    public TestContext TestContext { get; set; } = null!;
    private CancellationToken Token => TestContext.CancellationToken;

    [TestMethod]
    public async Task TraversesParentsRepliesBranchesAndCyclesButRejectsSubstringAndSubjectMatches()
    {
        session.Folders = [new("INBOX", '/', true), new("Sent", '/', true), new("Labels/x", '/', true)];
        var seed = Item(2, "Labels/x", "child") with { InReplyTo = ["root"] };
        session.Items.AddRange([
            Item(1, internetId: "root") with { References = ["last"] },
            seed, seed with { Key = Item(2).Key },
            Item(3, "Sent", "reply") with { References = ["child"] },
            Item(4, internetId: "last") with { InReplyTo = ["root"] },
            Item(5, internetId: "unrelated") with { References = ["another-root"] },
            Item(6, internetId: "child-extended"), Item(7)
        ]);
        await using var tools = new MailTools(new(), session, TimeProvider.System);
        var id = tools.Ids.Encode(seed.Key);
        var result = await tools.Threads.GetAsync(new(id), Token);
        Assert.IsFalse(result.Partial);
        CollectionAssert.AreEqual(new uint[] { 1, 2, 3, 4 },
            result.Items.Select(x => tools.Ids.Decode(x.MessageId).Uid).ToArray());
        Assert.AreEqual(id, result.Items[1].MessageId);
        Assert.AreEqual("Sent", result.Items[2].Mailbox);
        Assert.IsTrue(result.Items.All(x => x.Body == null && x.Truncated == null));
        Assert.IsEmpty(session.Reads);
        Assert.HasCount(8, session.Searches);
        var limited = await tools.Threads.GetAsync(new(id, Limit: 1), Token);
        Assert.IsTrue(limited.Partial);
        Assert.AreEqual(id, limited.Items.Single().MessageId);
    }

    [TestMethod]
    public async Task MissingParentsIdentifiersOrFoldersProduceWarningsAndVanishedSeedsFail()
    {
        var seed = Item(1);
        session.Items.Add(seed);
        await using var tools = new MailTools(new(), session, TimeProvider.System);
        var id = tools.Ids.Encode(seed.Key);
        var lone = await tools.Threads.GetAsync(new(id), Token);
        Assert.IsTrue(lone.Partial);
        Assert.IsNotEmpty(lone.Warnings);
        Assert.AreEqual(id, lone.Items.Single().MessageId);
        session.Items[0] = seed with { InternetId = "id", References = ["missing"] };
        var missingParent = await tools.Threads.GetAsync(new(id), Token);
        Assert.IsTrue(missingParent.Partial);
        Assert.AreEqual("Referenced parent unavailable.", missingParent.Warnings.Single());
        var retained = missingParent.Items.Single();
        Assert.AreEqual(id, retained.MessageId);
        Assert.AreEqual(seed.Unread, retained.Unread);
        Assert.AreEqual(seed.Starred, retained.Starred);
        Assert.IsNull(retained.Body);
        Assert.IsEmpty(session.Reads);

        session.Folders = [.. session.Folders, new("Sent", '/', true)];
        session.Inaccessible.Add("Sent");
        var incomplete = await tools.Threads.GetAsync(new(id), Token);
        Assert.IsTrue(incomplete.Partial);
        Assert.HasCount(2, incomplete.Warnings);
        session.Items.Clear();
        var error = await Assert.ThrowsAsync<MailException>(() => tools.Threads.GetAsync(new(id), Token));
        Assert.AreEqual("message_not_found", error.Code);
    }

    [TestMethod]
    public async Task TruncatesBodyByScalarsAndKeepsTotalWithinBudget()
    {
        var seed = Item(1, internetId: "first");
        session.Items.Add(seed);
        for (uint uid = 2; uid <= 12; uid++)
            session.Items.Add(Item(uid, internetId: $"item-{uid}") with { InReplyTo = ["first"] });
        session.Data = (_, _) => "📫" + new string('b', 2000);
        await using var tools = new MailTools(new(), session, TimeProvider.System);
        var result = await tools.Threads.GetAsync(new(tools.Ids.Encode(seed.Key), true), Token);
        Assert.IsTrue(result.Partial);
        Assert.HasCount(12, result.Items);
        Assert.IsTrue(result.Items.All(x => x.Truncated == true));
        Assert.AreEqual(2001, result.Items[0].Body!.Length);
        Assert.AreEqual(20000, result.Items.Sum(x => x.Body!.EnumerateRunes().Count()));
        Assert.AreEqual("", result.Items[^1].Body);
        Assert.HasCount(10, session.Reads);
    }
}
