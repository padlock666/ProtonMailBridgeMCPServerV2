using System.Text;

namespace ProtonMailBridgeMcpServer;

internal sealed class ThreadService(IReadOnlyMailSession session, Mailboxes folders, MessageIds ids,
    SearchSettings settings, ContentService content)
{
    private const string Limited = "Thread scan or message limit reached.";
    private const string Unavailable = "Some mailboxes or messages were unavailable.";

    private static IEnumerable<string> Parents(MailItem item) =>
        (item.InReplyTo ?? []).Concat(item.References ?? []);

    public async Task<ThreadResult> GetAsync(ThreadRequest request, CancellationToken token)
    {
        int limit = SearchService.PageSize(request.Limit, settings);
        var seed = await session.RequireAsync(ids.Decode(request.MessageId), token);
        var warnings = new HashSet<string>();
        bool limited = false;
        var pending = new Queue<string>();
        var visited = new HashSet<string>();
        var keys = new HashSet<MessageKey>();
        var views = new DuplicateViews();
        var found = new List<MailItem>();
        int remaining = SearchService.MaximumCandidates;

        void Enqueue(string id)
        {
            if (visited.Count >= SearchService.MaximumCandidates)
                limited = true;
            else if (visited.Add(id))
                pending.Enqueue(id);
        }

        void Include(MailItem item)
        {
            if (!keys.Add(item.Key) || !views.Add(item))
                return;
            if (found.Count >= limit)
            {
                limited = true;
                return;
            }
            found.Add(item);
            if (item.InternetId != null)
                Enqueue(item.InternetId);
            foreach (var id in Parents(item))
                Enqueue(id);
        }

        Include(seed);
        if (seed.InternetId == null)
            warnings.Add("The seed has no usable Message-ID.");
        string[] names = [];
        if (pending.Count > 0)
        {
            try { names = await folders.ResolveAsync(null, token); }
            catch (MailException ex) when (Mailboxes.LocalFailure(ex) || ex.Code == "mailbox_list_failed")
            {
                warnings.Add(Unavailable);
            }
            if (names.Length == 0)
                warnings.Add(Unavailable);
        }

        while (pending.TryDequeue(out var link) && !limited)
        {
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                if (remaining <= 0)
                {
                    limited = true;
                    break;
                }
                try
                {
                    var set = await session.SearchAsync(name, new(LinkId: link), remaining, token);
                    if (set.More)
                        limited = true;
                    remaining -= set.Uids.Length;
                    var unseen = set.Uids.Where(uid => !keys.Contains(new(name, set.Validity, uid)));
                    foreach (var batch in unseen.Chunk(100))
                    {
                        var items = await session.FetchAsync(name, set.Validity, batch, token);
                        if (items.Length < batch.Length)
                            warnings.Add(Unavailable);
                        foreach (var item in items)
                        {
                            // IMAP HEADER is substring-based. Only parsed, exact tokens form edges.
                            if (item.InternetId == link || Parents(item).Contains(link))
                                Include(item);
                        }
                        if (found.Count >= limit && limited)
                            break;
                    }
                }
                catch (MailException ex) when (Mailboxes.LocalFailure(ex)) { warnings.Add(Unavailable); }
                if (limited)
                    break;
            }
        }

        if (limited)
            warnings.Add(Limited);
        var known = found.Select(x => x.InternetId).ToHashSet();
        if (found.SelectMany(Parents).Any(parent => !known.Contains(parent)))
            warnings.Add("Referenced parent unavailable.");

        int characters = 20_000;
        int bytes = 10 * 1024 * 1024;
        int messages = 100;
        var results = new List<ThreadItem>();
        foreach (var item in found.OrderBy(x => x.Sent ?? x.InternalDate)
            .ThenBy(x => x.Key.Mailbox, StringComparer.Ordinal).ThenBy(x => x.Key.Uid))
        {
            token.ThrowIfCancellationRequested();
            var summary = new ThreadItem(ids.Summary(item));
            if (request.IncludeBodies)
            {
                string text = "";
                bool truncated = true;
                if (characters > 0 && bytes > 0 && messages-- > 0)
                {
                    try
                    {
                        var body = await content.ReadTextAsync(item, bytes, token);
                        bytes -= body.ByteCount;
                        var slice = ContentService.Slice(body.Text, 0, Math.Min(characters, 2000));
                        text = slice.Text;
                        characters -= text.EnumerateRunes().Count();
                        truncated = body.Truncated || slice.NextOffset != null;
                    }
                    catch (MailException ex) when (Mailboxes.LocalFailure(ex))
                    {
                        bytes -= 5 * 1024 * 1024;
                        warnings.Add(Unavailable);
                    }
                }
                if (truncated)
                    warnings.Add("Some message bodies are incomplete.");
                summary = summary with { Body = text, Truncated = truncated };
            }
            results.Add(summary);
        }
        return new([.. results], warnings.Count > 0, [.. warnings]);
    }
}
