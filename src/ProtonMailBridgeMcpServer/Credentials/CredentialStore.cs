using System.Globalization;
using System.Runtime.InteropServices;

namespace ProtonMailBridgeMcpServer;

internal interface ICredentialLookup
{
    Task<string> LookupAsync(ImapSettings settings, CancellationToken token);
}

internal interface ICredentialStore : ICredentialLookup
{
    Task StoreAsync(ImapSettings settings, string password, CancellationToken token);
    Task RemoveAsync(ImapSettings settings, CancellationToken token);
}

// One synchronous libsecret operation per scope. The session owns the attribute table,
// schema and cancellable. The caller must release returned password and error pointers.
internal interface ISecretSession : IDisposable
{
    nint Lookup(out nint error);
    bool Store(string password, out nint error);
    bool Remove(out nint error);
    void FreePassword(nint password);
    void FreeError(nint error);
}

internal sealed class CredentialStore(
    Func<IReadOnlyDictionary<string, string>, CancellationToken, ISecretSession> open) : ICredentialStore
{
    public CredentialStore() : this((attributes, token) => new SecretSession(attributes, token)) { }

    public Task<string> LookupAsync(ImapSettings settings, CancellationToken token) =>
        ExecuteAsync(settings, token, Operation.Lookup);

    public Task StoreAsync(ImapSettings settings, string password, CancellationToken token) =>
        ExecuteAsync(settings, token, Operation.Store, password);

    public Task RemoveAsync(ImapSettings settings, CancellationToken token) =>
        ExecuteAsync(settings, token, Operation.Remove);

    private enum Operation { Lookup, Store, Remove }

    private static MailException Unavailable() => new("credential_unavailable");

    private Task<string> ExecuteAsync(ImapSettings settings, CancellationToken token, Operation operation,
        string? password = null) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (settings.Host != "127.0.0.1" || settings.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(settings.Username) || settings.Username.Any(char.IsControl))
            throw Unavailable();

        var attributes = new Dictionary<string, string>
        {
            ["application"] = "protonmail-mcp",
            ["protocol"] = "imap",
            ["username"] = settings.Username,
            ["host"] = settings.Host,
            ["port"] = settings.Port.ToString(CultureInfo.InvariantCulture)
        };
        try
        {
            using var session = open(attributes, token);
            nint secret = 0;
            nint error = 0;
            try
            {
                bool success = operation switch
                {
                    Operation.Lookup => (secret = session.Lookup(out error)) != 0,
                    Operation.Remove => session.Remove(out error),
                    Operation.Store when !string.IsNullOrEmpty(password) && !password.Contains('\0') =>
                        session.Store(password, out error),
                    _ => false
                };
                if (!success || error != 0)
                    throw Unavailable();
                if (operation != Operation.Lookup)
                    return string.Empty;
                token.ThrowIfCancellationRequested();
                return Marshal.PtrToStringUTF8(secret) is { Length: > 0 } value ? value : throw Unavailable();
            }
            finally
            {
                if (secret != 0) session.FreePassword(secret);
                if (error != 0) session.FreeError(error);
            }
        }
        catch (Exception)
        {
            // Never propagate native errors, which can include private attributes.
            token.ThrowIfCancellationRequested();
            throw Unavailable();
        }
    }, token);
}
