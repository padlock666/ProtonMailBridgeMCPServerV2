using System.Globalization;

namespace ProtonMailBridgeMcpServer;

internal interface ITerminal
{
    bool Interactive { get; }
    string Prompt(string prompt, bool hidden = false);
    void Print(string message, bool diagnostic = false);
}

internal sealed class Terminal : ITerminal
{
    public bool Interactive => !Console.IsInputRedirected && !Console.IsErrorRedirected;

    public void Print(string message, bool diagnostic = false) =>
        (diagnostic ? Console.Error : Console.Out).WriteLine(message);

    public string Prompt(string prompt, bool hidden = false)
    {
        Console.Error.Write(prompt + " ");
        if (!hidden)
            return Console.ReadLine()?.Trim() ?? throw new OperationCanceledException();

        var buffer = new char[4096];
        try
        {
            int length = 0;
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return new string(buffer, 0, length);
                if (key.Key == ConsoleKey.Escape)
                    throw new OperationCanceledException();
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (length > 0) buffer[--length] = '\0';
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    if (length == buffer.Length) throw new MailException("credential_unavailable");
                    buffer[length++] = key.KeyChar;
                }
            }
        }
        finally
        {
            Array.Clear(buffer);
            Console.Error.WriteLine();
        }
    }
}

internal sealed class Cli(ITerminal terminal, Func<SettingsFile> settingsFile, ICredentialStore credentials,
    Func<ImapSettings, ICredentialLookup, CancellationToken, Task> verify)
{
    private const string Usage = """
        Usage: protonmail-mcp [configure|test|remove-credentials|--help|--version]
        No arguments starts the local stdio MCP server.
        configure           Verify Bridge and store the password in GNOME Keyring.
        test                Verify the configured read-only connection.
        remove-credentials  Confirm removal of the configured MCP keyring item.
        """;

    public static Task<int> RunAsync(string[] args, CancellationToken token) =>
        new Cli(new Terminal(), () => new SettingsFile(), new CredentialStore(),
            static async (imap, lookup, ct) =>
            {
                await using var session = new MailSession(imap, lookup);
                await session.ListAsync(ct);
            }).ExecuteAsync(args, token);

    internal async Task<int> ExecuteAsync(string[] args, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            switch (args)
            {
                case ["--help"]:
                    terminal.Print(Usage);
                    break;
                case ["--version"]:
                    terminal.Print($"protonmail-mcp {typeof(Cli).Assembly.GetName().Version?.ToString(3)}");
                    break;
                case ["configure" or "remove-credentials"] when !terminal.Interactive:
                    terminal.Print("Use an interactive desktop terminal.", diagnostic: true);
                    return 1;
                case ["configure"]:
                    await ConfigureAsync(settingsFile(), token);
                    break;
                case ["test"]:
                    var saved = await settingsFile().LoadAsync(token);
                    await verify(saved.Imap, credentials, token);
                    terminal.Print("TLS, authentication and read-only mailbox discovery succeeded.");
                    break;
                case ["remove-credentials"]:
                    var current = await settingsFile().LoadAsync(checkCertificate: false, token);
                    if (terminal.Prompt("Remove this MCP keyring item? [y/N]").Equals("y", StringComparison.OrdinalIgnoreCase))
                    {
                        using var timeout = Deadline(current.Imap, token);
                        await credentials.RemoveAsync(current.Imap, timeout.Token);
                        terminal.Print("MCP credential removed.");
                    }
                    else
                    {
                        terminal.Print("Canceled. The keyring was left unchanged.");
                    }
                    break;
                default:
                    terminal.Print(Usage, diagnostic: true);
                    return 2;
            }
            return 0;
        }
        catch (MailException failure)
        {
            terminal.Print(failure.Message, diagnostic: true);
        }
        catch (OperationCanceledException)
        {
            terminal.Print("Operation canceled or timed out.", diagnostic: true);
        }
        catch (Exception)
        {
            terminal.Print("Operation failed. Check local configuration and permissions.", diagnostic: true);
        }
        return 1;
    }

    private static CancellationTokenSource Deadline(ImapSettings imap, CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(imap.TimeoutSeconds, 4_294_967)));
        return timeout;
    }

    private async Task ConfigureAsync(SettingsFile file, CancellationToken token)
    {
        Settings settings = new();
        if (File.Exists(file.FilePath))
        {
            try
            {
                settings = await file.LoadAsync(checkCertificate: false, token);
            }
            catch (MailException)
            {
                terminal.Print("Existing settings are invalid. Setup will use defaults.", diagnostic: true);
            }
        }

        string username = terminal.Prompt("Bridge IMAP username:");
        string port = terminal.Prompt("IMAP port [1143]:");
        string security = terminal.Prompt("IMAP TLS mode (StartTls or SslOnConnect) [StartTls]:");
        string path = terminal.Prompt("Public PEM path [bridge-cert.pem in the configuration directory]:");
        settings = file.Validate(settings with
        {
            Imap = settings.Imap with
            {
                Username = username,
                Port = port == "" ? 1143 :
                    int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0,
                Security = security == "" ? "StartTls" : security,
                CertificatePath = path == "" ? file.DefaultCertificate : path
            }
        });

        using var certificate = await SettingsFile.ReadCertificateAsync(settings.Imap.CertificatePath, token);
        string password = terminal.Prompt("Bridge-generated password (hidden, not the Proton account password):", hidden: true);
        if (string.IsNullOrEmpty(password) || password.Contains('\0'))
            throw new MailException("credential_unavailable");

        await verify(settings.Imap, new PendingCredential(password), token);
        using var timeout = Deadline(settings.Imap, token);
        await credentials.StoreAsync(settings.Imap, password, timeout.Token);
        try
        {
            await file.SaveAsync(settings, token);
        }
        catch
        {
            terminal.Print("Credential saved, but settings could not be saved. Run configure again.", diagnostic: true);
            throw;
        }
        terminal.Print("Verified Bridge. Saved the MCP keyring item and local settings.");
    }

    private sealed class PendingCredential(string password) : ICredentialLookup
    {
        public Task<string> LookupAsync(ImapSettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(password);
        }
    }
}
