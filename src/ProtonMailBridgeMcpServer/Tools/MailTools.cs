using System.Text.Json;

namespace ProtonMailBridgeMcpServer;

internal sealed class MailTools : IAsyncDisposable
{
    private readonly IReadOnlyMailSession session;
    public Mailboxes Folders { get; }
    public ContentService Content { get; }
    public SearchService Search { get; }
    public ThreadService Threads { get; }
    public TimeSpan Deadline { get; }
    public MessageIds Ids { get; }

    internal MailTools(Settings settings, IReadOnlyMailSession session, TimeProvider clock)
    {
        this.session = session;
        var imap = settings.Imap;
        Deadline = TimeSpan.FromSeconds(Math.Min(imap.TimeoutSeconds, 4_294_967));
        Ids = new(JsonSerializer.Serialize(new { imap.Host, imap.Port, imap.Username }));
        Folders = new(session);
        Content = new(session, Ids, settings.Downloads);
        Search = new(session, Folders, Ids, settings.Search, Content, new(clock), Deadline);
        Threads = new(session, Folders, Ids, settings.Search, Content);
    }

    public static async Task<MailTools> OpenAsync(CancellationToken token)
    {
        var settings = await new SettingsFile().LoadAsync(token);
        return new(settings, new MailSession(settings.Imap, new CredentialStore()), TimeProvider.System);
    }

    public ValueTask DisposeAsync() => session.DisposeAsync();
}
