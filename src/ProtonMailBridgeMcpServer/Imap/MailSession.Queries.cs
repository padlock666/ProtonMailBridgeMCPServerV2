using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace ProtonMailBridgeMcpServer;

internal sealed partial class MailSession
{
    private static bool Selectable(IMailFolder folder) =>
        (folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) == 0;

    public Task<Folder[]> ListAsync(CancellationToken token) => ExecuteAsync(async (imap, ct) =>
    {
        var entries = new List<Folder>();
        foreach (var space in imap.PersonalNamespaces)
        {
            foreach (var folder in await imap.GetFoldersAsync(space, false, ct))
            {
                entries.Add(new Folder(folder.FullName, folder.DirectorySeparator, Selectable(folder),
                    folder.Attributes.HasFlag(FolderAttributes.All),
                    folder.Attributes.HasFlag(FolderAttributes.Flagged)));
            }
        }
        return entries.DistinctBy(f => f.Name).ToArray();
    }, token, "mailbox_list_failed");

    private static async Task<IMailFolder> ResolveAsync(ImapClient imap, string name, CancellationToken token)
    {
        var inbox = name.Equals("INBOX", StringComparison.OrdinalIgnoreCase);
        var folder = inbox ? imap.Inbox : await imap.GetFolderAsync(name, token);
        if (!folder.Exists || (!inbox && folder.FullName != name))
            throw new MailException("mailbox_not_found");
        if (!Selectable(folder))
            throw new MailException("mailbox_not_selectable");
        return folder;
    }

    public Task<MailboxStatus> StatusAsync(string mailbox, CancellationToken token) =>
        ExecuteAsync(async (imap, ct) =>
        {
            var folder = await ResolveAsync(imap, mailbox, ct);
            if (folder.IsOpen)
                await folder.CloseAsync(expunge: false, ct);
            await folder.StatusAsync(StatusItems.Count | StatusItems.Unread | StatusItems.UidNext |
                StatusItems.UidValidity, ct);
            if (folder.UidValidity == 0)
                throw new MailException("bridge_unavailable");
            return new MailboxStatus(folder.FullName, folder.Count, folder.Unread, folder.UidNext?.Id, folder.UidValidity);
        }, token);

    private static async Task<IMailFolder> OpenAsync(ImapClient imap, string name,
        uint? expectedValidity, CancellationToken token)
    {
        var folder = await ResolveAsync(imap, name, token);
        if (!folder.IsOpen)
            await folder.OpenAsync(FolderAccess.ReadOnly, token);
        if (folder.Access != FolderAccess.ReadOnly || folder.UidValidity == 0)
            throw new MailException("bridge_unavailable");
        if (expectedValidity.HasValue && expectedValidity != folder.UidValidity)
            throw new MailException("stale_message");
        return folder;
    }

    private static SearchQuery BuildQuery(Criteria criteria)
    {
        SearchQuery? query = null;
        void Require(SearchQuery item) => query = query?.And(item) ?? item;

        if (criteria.Since is { } since)
            Require(SearchQuery.DeliveredAfter(since.ToDateTime(TimeOnly.MinValue)));
        if (criteria.Before is { } before)
            Require(SearchQuery.DeliveredBefore(before.ToDateTime(TimeOnly.MinValue)));
        if (criteria.Unread is { } unread)
            Require(unread ? SearchQuery.NotSeen : SearchQuery.Seen);
        if (criteria.Starred is { } starred)
            Require(starred ? SearchQuery.Flagged : SearchQuery.NotFlagged);
        if (criteria.MinSize is > 0 and { } min)
            Require(SearchQuery.LargerThan(min - 1));
        if (criteria.MaxSize is < long.MaxValue and { } max)
            Require(SearchQuery.SmallerThan(max + 1));
        if (criteria.LinkId is { } link)
            Require(SearchQuery.HeaderContains("Message-ID", link)
                .Or(SearchQuery.HeaderContains("In-Reply-To", link))
                .Or(SearchQuery.HeaderContains("References", link)));
        return query ?? SearchQuery.All;
    }

    public Task<UidSet> SearchAsync(string mailbox, Criteria criteria, int maximum, CancellationToken token) =>
        ExecuteAsync(async (imap, ct) =>
        {
            var folder = await OpenAsync(imap, mailbox, null, ct);
            var results = await folder.SearchAsync(BuildQuery(criteria), ct);
            // IMAP SEARCH does not guarantee order. Retain only the newest
            // candidate IDs even for very large, compressed UID sets.
            var newest = new PriorityQueue<uint, uint>();
            foreach (var uid in results)
            {
                ct.ThrowIfCancellationRequested();
                if (newest.Count < maximum)
                    newest.Enqueue(uid.Id, uid.Id);
                else
                    newest.EnqueueDequeue(uid.Id, uid.Id);
            }
            var ids = new uint[newest.Count];
            while (newest.Count > 0)
                ids[newest.Count - 1] = newest.Dequeue();
            return new UidSet(folder.UidValidity, ids, results.Count > maximum);
        }, token);

    public Task<MailItem[]> FetchAsync(string mailbox, uint validity, uint[] uids, CancellationToken token) =>
        ExecuteAsync(async (imap, ct) =>
        {
            var folder = await OpenAsync(imap, mailbox, validity, ct);
            var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope |
                MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size |
                MessageSummaryItems.BodyStructure, [HeaderId.MessageId, HeaderId.InReplyTo, HeaderId.References]);
            var ids = uids.Select(id => new UniqueId(validity, id)).ToHashSet();
            var summaries = await folder.FetchAsync(ids.ToArray(), request, ct);
            if (folder.UidValidity != validity)
                throw new MailException("stale_message");
            // MailKit may also return unrelated, unsolicited flag updates.
            return summaries.Where(s => ids.Contains(s.UniqueId))
                .Select(s => Project(new MessageKey(folder.FullName, validity, s.UniqueId.Id), s)).ToArray();
        }, token);

    public Task<MailHeader[]> HeadersAsync(MessageKey key, CancellationToken token) =>
        ExecuteAsync(async (imap, ct) =>
        {
            var folder = await OpenAsync(imap, key.Mailbox, key.Validity, ct);
            var headers = await folder.GetHeadersAsync(new UniqueId(key.Validity, key.Uid), ct);
            if (folder.UidValidity != key.Validity)
                throw new MailException("stale_message");
            return headers.Select(h => new MailHeader(h.Field, h.Value)).ToArray();
        }, token);
}
