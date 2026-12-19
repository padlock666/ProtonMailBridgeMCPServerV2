using System.Text;

namespace ProtonMailBridgeMcpServer.Tests;

internal sealed class SyntheticMailbox : IReadOnlyMailSession
{
    internal static readonly DateTimeOffset Day = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);
    internal static readonly Part Plain = new("1", "text/plain", Charset: "utf-8", BodyCandidate: true);
    internal static readonly Part Pdf = new("2", "application/pdf", "invoice.PDF", 4, "base64");
    internal static MailItem Item(uint uid, string name = "INBOX", string? internetId = null) =>
        new(new(name, 31, uid), Day.AddMinutes(uid), Day.AddMinutes(uid), "billing@example.com",
            ["user@example.com"], ["team@example.com"], [], "Invoice", true, false, 34000,
            [Plain, Pdf], internetId);

    public Folder[] Folders { get; set; } = [new("INBOX", '/', true)];
    public List<MailItem> Items { get; } = [];
    public Dictionary<string, uint> Generations { get; } = [];
    public HashSet<string> Inaccessible { get; } = [];
    public List<(string Name, Criteria Criteria)> Searches { get; } = [];
    public List<Part> Reads { get; } = [];
    public MailHeader[] Headers { get; set; } = [];
    public Func<MailItem, Part, string> Data { get; set; } = (_, p) => p.BodyCandidate ? "Ordinary mail" : "YWJj";
    public Func<CancellationToken, Task>? BeforeList { get; set; }
    public Func<string, CancellationToken, Task>? BeforeSearch { get; set; }
    public int Fetched { get; private set; }

    public async Task<Folder[]> ListAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BeforeList != null)
            await BeforeList(token);
        return Folders;
    }

    private uint Generation(string name) => Inaccessible.Contains(name)
        ? throw new MailException("mailbox_not_found") : Generations.GetValueOrDefault(name, 31u);

    public Task<MailboxStatus> StatusAsync(string mailbox, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var items = Items.Where(m => m.Key.Mailbox == mailbox).ToList();
        return Task.FromResult(new MailboxStatus(mailbox, items.Count, items.Count(m => m.Unread), 59,
            Generation(mailbox)));
    }

    public async Task<UidSet> SearchAsync(string mailbox, Criteria criteria, int maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BeforeSearch != null)
            await BeforeSearch(mailbox, token);
        Searches.Add((mailbox, criteria));
        var all = Items.Where(m =>
        {
            var date = DateOnly.FromDateTime(m.InternalDate.DateTime);
            var ids = (m.References ?? []).Concat(m.InReplyTo ?? []).Append(m.InternetId);
            return m.Key.Mailbox == mailbox && !(date < criteria.Since || date >= criteria.Before) &&
                !(m.SizeBytes < criteria.MinSize || m.SizeBytes > criteria.MaxSize) &&
                (criteria.Unread == null || m.Unread == criteria.Unread) &&
                (criteria.Starred == null || m.Starred == criteria.Starred) &&
                (criteria.LinkId == null || ids.Any(id => id?.Contains(criteria.LinkId) == true));
        }).Select(m => m.Key.Uid).OrderDescending().ToArray();
        return new UidSet(Generation(mailbox), all.Take(maximum).ToArray(), all.Length > maximum);
    }

    public Task<MailItem[]> FetchAsync(string mailbox, uint validity, uint[] uids, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Generation(mailbox) != validity)
            throw new MailException("stale_message");
        var items = Items.Where(m => m.Key.Mailbox == mailbox && uids.Contains(m.Key.Uid)).ToArray();
        Fetched += items.Length;
        return Task.FromResult(items);
    }

    public Task<MailHeader[]> HeadersAsync(MessageKey key, CancellationToken token) => Task.FromResult(Headers);

    public async Task ReadPartAsync(MessageKey key, Part part, Func<Stream, CancellationToken, Task> consume,
        CancellationToken token)
    {
        Reads.Add(part);
        var item = Items.Single(x => x.Key == key);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Data(item, part)));
        await consume(stream, token);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FixtureClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = SyntheticMailbox.Day;
    public override DateTimeOffset GetUtcNow() => Now;
}
