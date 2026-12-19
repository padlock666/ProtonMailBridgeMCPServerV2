namespace ProtonMailBridgeMcpServer;

internal sealed class Mailboxes(IReadOnlyMailSession session)
{
    internal static bool LocalFailure(MailException error) => error.Code is "mailbox_not_found"
        or "mailbox_not_selectable" or "bridge_unavailable" or "stale_message"
        or "message_not_found" or "decode_failed";

    private static bool Named(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    internal static string Kind(Folder folder)
    {
        if (!folder.Selectable)
            return "container";
        if (folder.Name.StartsWith("Labels" + folder.Delimiter, StringComparison.Ordinal))
            return "label";
        return folder.Name.StartsWith("Folders" + folder.Delimiter, StringComparison.Ordinal)
            ? "folder" : "system";
    }

    internal async Task<MailboxesResult> ListAsync(MailboxesRequest request, CancellationToken token)
    {
        var result = new List<MailboxInfo>();
        bool partial = false;
        foreach (var folder in await session.ListAsync(token))
        {
            MailboxStatus? status = null;
            if (request.IncludeCounts && folder.Selectable)
            {
                try { status = await session.StatusAsync(folder.Name, token); }
                catch (MailException e) when (LocalFailure(e)) { partial = true; }
            }
            result.Add(new(folder.Name, Kind(folder), folder.Selectable, status?.Total, status?.Unread));
        }
        return new([.. result], partial, partial ? ["Some mailbox counts are unavailable."] : []);
    }

    internal async Task<MailboxStatus> StatusAsync(StatusRequest request, CancellationToken token)
    {
        var names = await ResolveAsync(request.Mailbox, token);
        return await session.StatusAsync(names[0], token);
    }

    internal async Task<string[]> ResolveAsync(string? name, CancellationToken token)
    {
        var folders = await session.ListAsync(token);
        if (name != null)
        {
            var target = folders.FirstOrDefault(x => x.Name == name || Named(name, "INBOX") && Named(x.Name, name))
                ?? throw new MailException("mailbox_not_found");
            if (!target.Selectable)
                throw new MailException("mailbox_not_selectable");
            return [target.Name];
        }

        var selectable = folders.Where(x => x.Selectable).OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
        var all = selectable.FirstOrDefault(x => x.IsAll || Named(x.Name, "All Mail"));
        if (all != null)
            return [all.Name];
        return selectable.Where(x => Kind(x) != "label" && !x.IsStarred && !Named(x.Name, "Starred"))
            .Select(x => x.Name).ToArray();
    }
}
