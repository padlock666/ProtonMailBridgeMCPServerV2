namespace ProtonMailBridgeMcpServer;

internal sealed class SearchService(IReadOnlyMailSession session, Mailboxes folders, MessageIds ids,
    SearchSettings settings, ContentService content, Snapshots snapshots, TimeSpan deadline)
{
    internal const int MaximumCandidates = 2_000;
    private const int BatchSize = 100;
    private const string Limited = "Scan incomplete. Narrow the mailbox or dates.";
    private const string Missing = "Some messages are no longer available.";

    internal static int PageSize(int? limit, SearchSettings settings)
    {
        var count = limit ?? settings.DefaultPageSize;
        if (count < 1 || count > settings.MaximumPageSize)
            throw new MailException("invalid_arguments");
        return count;
    }

    internal static void Validate(SearchRequest request)
    {
        if (request.Since >= request.Before || request.MinSize < 0 || request.MaxSize < 0 ||
            request.MinSize > request.MaxSize ||
            request.AttachmentExtension is { } extension && (extension.Length == 0 || extension == "." || extension.AsSpan(1).Contains('.')) ||
            request.HasAttachment == false &&
                (request.AttachmentExtension != null || request.AttachmentName != null))
            throw new MailException("invalid_arguments");
    }

    internal Task<Page> ListAsync(ListRequest request, CancellationToken token) =>
        FindAsync(new(Mailbox: request.Mailbox, Unread: request.UnreadOnly ? true : null,
            Limit: request.Limit, Cursor: request.Cursor), true, token);

    internal Task<Page> SearchAsync(SearchRequest request, CancellationToken token) =>
        FindAsync(request, false, token);

    private async Task<Page> FindAsync(SearchRequest request, bool listing, CancellationToken caller)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(caller);
        timeout.CancelAfter(deadline);
        var token = timeout.Token;
        Validate(request);
        int limit = PageSize(request.Limit, settings);
        string binding = Snapshots.Bind(listing, request);
        if (request.Cursor != null)
            return await ContinueAsync(binding, request.Cursor, limit, token);

        var names = await folders.ResolveAsync(request.Mailbox, token);
        var criteria = new Criteria(request.Since, request.Before, request.Unread, request.Starred,
            request.MinSize, request.MaxSize);
        var hits = new List<(DateTimeOffset Date, MessageKey Key, Summary Summary)>();
        var generations = new Dictionary<string, uint>();
        var seen = new DuplicateViews();
        var warnings = new HashSet<string>();
        var budget = new TextBudget();
        int remaining = MaximumCandidates;
        MailException? failure = null;
        bool completedFolder = false;
        foreach (var name in names)
        {
            if (remaining == 0 || budget.Exhausted)
            {
                warnings.Add(Limited);
                break;
            }
            try
            {
                token.ThrowIfCancellationRequested();
                var set = await session.SearchAsync(name, criteria, remaining, token);
                generations[name] = set.Validity;
                remaining -= set.Uids.Length;
                if (set.More)
                    warnings.Add(Limited);

                foreach (var batch in set.Uids.Chunk(BatchSize))
                {
                    var items = await session.FetchAsync(name, set.Validity, batch, token);
                    if (items.Length < batch.Length)
                        warnings.Add(Missing);
                    foreach (var item in items.OrderByDescending(x => x.Key.Uid))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!MatchesMetadata(item, request))
                            continue;
                        try
                        {
                            if (await MatchesTextAsync(item, request, budget, token) && seen.Add(item))
                                hits.Add((item.InternalDate, item.Key, ids.Summary(item)));
                        }
                        catch (MailException ex) when (ex.Code is "message_not_found" or "decode_failed")
                        {
                            if (ex.Code == "decode_failed")
                                budget.Bytes -= 5 * 1024 * 1024;
                            warnings.Add("Some messages could not be read.");
                        }
                        if (budget.Exhausted)
                            break;
                    }
                    if (budget.Exhausted)
                        break;
                }
                completedFolder = true;
            }
            catch (Exception ex) when (!caller.IsCancellationRequested &&
                ex is OperationCanceledException or MailException { Code: "timeout" })
            {
                if (hits.Count == 0 && !completedFolder)
                    throw new MailException("timeout");
                warnings.Add(Limited);
                break;
            }
            catch (MailException ex) when (names.Length > 1 && Mailboxes.LocalFailure(ex))
            {
                failure = ex;
                warnings.Add("Some mailboxes could not be searched.");
            }
        }
        caller.ThrowIfCancellationRequested();
        if (failure != null && !completedFolder && hits.Count == 0)
            throw failure;
        if (budget.Truncated || budget.Exhausted || names.Length == 0)
            warnings.Add(Limited);
        var ordered = hits.OrderByDescending(x => x.Date).ThenBy(x => x.Key.Mailbox, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Uid).ToArray();
        var snapshot = snapshots.Create(binding, ordered.Select(x => x.Key).ToArray(), generations, [.. warnings]);
        return new(ordered.Take(limit).Select(x => x.Summary).ToArray(), snapshots.Next(snapshot, limit),
            warnings.Count > 0, snapshot.Warnings);
    }

    private async Task<Page> ContinueAsync(string binding, string cursor, int limit, CancellationToken token)
    {
        var (snapshot, offset) = snapshots.Resume(binding, cursor);
        var warnings = snapshot.Warnings.ToHashSet();
        var results = new List<Summary>();
        try
        {
            foreach (var (name, generation) in snapshot.Generations)
                if ((await session.StatusAsync(name, token)).UidValidity != generation)
                    throw new MailException("invalid_cursor");

            while (offset < snapshot.Keys.Length && results.Count < limit)
            {
                int count = Math.Min(BatchSize, Math.Min(snapshot.Keys.Length - offset, limit - results.Count));
                var slice = snapshot.Keys[offset..(offset + count)];
                var page = new Dictionary<MessageKey, Summary>();
                foreach (var group in slice.GroupBy(x => (x.Mailbox, x.Validity)))
                {
                    var items = await session.FetchAsync(group.Key.Mailbox, group.Key.Validity,
                        group.Select(x => x.Uid).ToArray(), token);
                    foreach (var item in items)
                        page[item.Key] = ids.Summary(item);
                }
                foreach (var key in slice)
                    if (page.TryGetValue(key, out var item))
                        results.Add(item);
                    else
                        warnings.Add(Missing);
                offset += count;
            }
        }
        catch (MailException ex) when (ex.Code is "stale_message" or "mailbox_not_found" or "mailbox_not_selectable")
        {
            throw new MailException("invalid_cursor");
        }
        return new([.. results], snapshots.Next(snapshot, offset), warnings.Count > 0, [.. warnings]);
    }

    private static bool Contains(string value, string? term) =>
        term == null || value.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesMetadata(MailItem item, SearchRequest request)
    {
        if (!Contains(item.From, request.From) || !Contains(item.Subject, request.Subject) ||
            request.To != null && !item.To.Any(x => Contains(x, request.To)) ||
            request.Cc != null && !item.Cc.Any(x => Contains(x, request.Cc)))
            return false;
        var files = item.Parts.Where(MessageIds.IsAttachment);
        if (request.HasAttachment is bool expected && files.Any() != expected)
            return false;
        if (request.AttachmentName == null && request.AttachmentExtension == null)
            return true;
        var extension = request.AttachmentExtension?.TrimStart('.');
        return files.Any(x => x.Filename != null && Contains(x.Filename, request.AttachmentName) &&
            (extension == null || Path.GetExtension(x.Filename).Equals("." + extension, StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class TextBudget
    {
        internal int Messages = 100;
        internal int Bytes = 10 * 1024 * 1024;
        internal bool Truncated;
        internal bool Exhausted;
    }

    private async Task<bool> MatchesTextAsync(MailItem item, SearchRequest request, TextBudget budget,
        CancellationToken token)
    {
        bool subjectMatches = Contains(item.Subject, request.Query);
        if (request.Body == null && subjectMatches)
            return true;
        if (budget.Messages == 0 || budget.Bytes <= 0)
        {
            budget.Exhausted = true;
            return false;
        }
        budget.Messages--;
        var body = await content.ReadTextAsync(item, budget.Bytes, token);
        budget.Bytes -= body.ByteCount;
        budget.Truncated |= body.Truncated;
        return Contains(body.Text, request.Body) && (subjectMatches || Contains(body.Text, request.Query));
    }
}

// Never infer identity from a subject or incomplete headers. Keep distinct UIDs in the same folder.
internal sealed class DuplicateViews
{
    private readonly Dictionary<(string Id, string From, DateTimeOffset Sent, long Size), string> first = [];
    internal bool Add(MailItem item)
    {
        if (string.IsNullOrWhiteSpace(item.InternetId) || string.IsNullOrWhiteSpace(item.From)
            || item.Sent == null)
            return true;
        var key = (item.InternetId, item.From, item.Sent.Value, item.SizeBytes);
        return first.TryAdd(key, item.Key.Mailbox) || first[key] == item.Key.Mailbox;
    }
}
