using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ProtonMailBridgeMcpServer.Tests;

// Loopback-only test server. The script accepts a small allowlist and never
// records credentials. All certificates and login values are synthetic.
internal sealed class ScriptedBridge : IAsyncDisposable, ICredentialLookup
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 certificate;
    private readonly CancellationTokenSource stop = new();
    private readonly Task server;
    private readonly string path = Path.GetTempFileName();
    private readonly ConcurrentQueue<string> transcript = new();

    public string[] Commands => transcript.ToArray();
    public int Connections { get; private set; }
    public int Lookups { get; private set; }
    public bool MissingStartTls { get; init; }
    public bool BadLogin { get; init; }
    public bool SingleHit { get; init; }
    public bool StallSearch { get; init; }
    public int DropSearches { get; set; }
    public bool ChangeGeneration { get; init; }
    public int DropFetches { get; set; }
    public bool DropSecondChunk { get; init; }
    public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ImapSettings Settings { get; }
    private int Generation => ChangeGeneration && Connections > 1 ? 32 : 31;

    public ScriptedBridge(string security = "StartTls", bool expired = false, bool wrongPin = false)
    {
        certificate = MakeCertificate(expired);
        using var pin = wrongPin ? MakeCertificate(false) : null;
        File.WriteAllText(path, (pin ?? certificate).ExportCertificatePem());
        listener.Start();
        Settings = new ImapSettings
        {
            Username = "fixture@example.test",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Security = security,
            CertificatePath = path,
            TimeoutSeconds = 5
        };
        server = RunAsync(stop.Token);
    }

    private static X509Certificate2 MakeCertificate(bool expired)
    {
        using var signer = ECDsa.Create();
        var request = new CertificateRequest("CN=fixture", signer, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),
            DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1));
    }

    public Task<string> LookupAsync(ImapSettings settings, CancellationToken token)
    {
        Lookups++;
        return Task.FromResult(Guid.NewGuid().ToString("N"));
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            Connections++;
            try { await ServeAsync(client.GetStream(), token); }
            catch (Exception ex) when (ex is IOException or AuthenticationException) { }
        }
    }

    public bool Plain { get; init; }
    public bool Unselect { get; init; } = true;
    private string Capabilities => "IMAP4rev1" + (Unselect ? " UNSELECT" : "") + (Plain ? " AUTH=PLAIN" : "");
    private const string Inbox = "* LIST (\\HasNoChildren) \"/\" INBOX\r\n";
    private const string Sent = "* LIST (\\HasNoChildren) \"/\" Sent\r\n";
    private const string Links = "Message-ID: <a@example.test>\r\nIn-Reply-To: <x@example.test>\r\n" +
        "References: <p@example.test> <x@example.test>\r\n\r\n";
    private const string Headers = "Subject: =?utf-8?B?8J+Tpg==?=\r\nReceived: one\r\nReceived: two\r\n" + Links;
    public const string Envelope = "(\"Tue, 10 Mar 2026 10:00:00 +0100\" \"=?utf-8?B?8J+Tpg==?=\" " +
        "((NIL NIL \"a\" \"example.test\")) NIL NIL ((NIL NIL \"b\" \"example.test\")) " +
        "NIL NIL \"<x@example.test>\" \"<a@example.test>\")";
    public string Structure { get; init; } = "((\"text\" \"plain\" (\"charset\" \"utf-8\") NIL NIL \"7bit\" 4 1)" +
        "(\"application\" \"pdf\" NIL NIL NIL \"base64\" 65540 NIL (\"attachment\" (\"filename\" \"bill.pdf\"))) " +
        "\"mixed\")";

    private async Task ServeAsync(NetworkStream network, CancellationToken token)
    {
        bool secure = Settings.Security == "SslOnConnect";
        using var tls = new SslStream(network);
        Stream stream = network;
        if (secure)
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
            stream = tls;
        }

        Task Send(string line) => stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), token).AsTask();
        string CapabilitiesNow() => secure || MissingStartTls ? Capabilities : Capabilities + " STARTTLS";
        await Send($"* OK [CAPABILITY {CapabilitiesNow()}] ready");
        string folder = "";
        using var plainReader = new StreamReader(network, leaveOpen: true);
        while (true)
        {
            using var tlsReader = secure ? new StreamReader(tls, leaveOpen: true) : null;
            var input = tlsReader ?? plainReader;
            if (await input.ReadLineAsync(token) is not { } line)
                return;
            int split = line.IndexOf(' ');
            string tag = line[..split];
            string command = line[(split + 1)..];
            if (command.StartsWith("LOGIN ", StringComparison.Ordinal) || command == "AUTHENTICATE PLAIN")
            {
                transcript.Enqueue(!secure ? "INSECURE" : command.StartsWith("LOGIN ", StringComparison.Ordinal)
                    ? "LOGIN" : "AUTHENTICATE PLAIN");
                if (command == "AUTHENTICATE PLAIN")
                {
                    await Send("+ ");
                    await input.ReadLineAsync(token);
                }
                await Send(BadLogin ? $"{tag} NO invalid" : $"{tag} OK [CAPABILITY {Capabilities}] hello");
                continue;
            }

            transcript.Enqueue(command);
            if (command == "CAPABILITY")
                await Send($"* CAPABILITY {CapabilitiesNow()}");
            else if (command == "STARTTLS" && !secure && !MissingStartTls)
            {
                await Send($"{tag} OK begin");
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
                stream = tls;
                secure = true;
                continue;
            }
            else if (!secure) Assert.Fail("Unexpected command before TLS.");
            else if (command.StartsWith("LIST ", StringComparison.Ordinal))
            {
                if (command == "LIST \"\" \"\"")
                    await Send("* LIST (\\Noselect) \"/\" \"\"");
                else if (command.Contains("INBOX", StringComparison.Ordinal))
                    await Send(Inbox.TrimEnd());
                else if (command.Contains("Sent", StringComparison.Ordinal))
                    await Send(Sent.TrimEnd());
                else
                    await Send(Inbox + Sent + "* LIST (\\Noselect) \"/\" Labels\r\n* LIST () \"/\" Labels/Travel");
            }
            else if (command.StartsWith("EXAMINE ", StringComparison.Ordinal))
            {
                folder = command[8..].Trim('"');
                await Send($"* 2 EXISTS\r\n* 0 RECENT\r\n* OK [UIDVALIDITY {Generation}] valid\r\n" +
                    "* OK [UIDNEXT 59] next\r\n* FLAGS (\\Seen \\Flagged)");
                await Send($"{tag} OK [READ-ONLY] opened");
                continue;
            }
            else if (command == "UNSELECT") folder = "";
            else if (command.StartsWith("STATUS INBOX ", StringComparison.Ordinal))
                await Send($"* STATUS INBOX (MESSAGES 2 UNSEEN 1 UIDNEXT 59 UIDVALIDITY {Generation})");
            else if (command.StartsWith("UID SEARCH ", StringComparison.Ordinal))
            {
                SearchStarted.TrySetResult();
                if (DropSearches-- > 0) return;
                if (StallSearch) await Task.Delay(Timeout.Infinite, token);
                await Send(SingleHit ? "* SEARCH 42" : "* SEARCH 11 42");
            }
            else if (command.StartsWith("UID FETCH 42 ", StringComparison.Ordinal))
            {
                if (DropFetches-- > 0) return;
                if (command.Contains("BODYSTRUCTURE", StringComparison.Ordinal))
                {
                    await Send($"* 2 FETCH (UID 42 FLAGS (\\Flagged) INTERNALDATE \"10-Mar-2026 09:00:01 +0000\" " +
                        $"RFC822.SIZE 70512 ENVELOPE {Envelope} BODYSTRUCTURE {Structure} " +
                        $"BODY[HEADER.FIELDS (MESSAGE-ID IN-REPLY-TO REFERENCES)] {{{Links.Length}}}\r\n{Links})");
                }
                else if (command.Contains("BODY.PEEK[HEADER]", StringComparison.Ordinal))
                {
                    string headers = $"X-Folder: {folder}\r\n{Headers}";
                    await Send($"* 2 FETCH (UID 42 BODY[HEADER] {{{headers.Length}}}\r\n{headers})");
                }
                else if (command.Contains("BODY.PEEK[1]<0.65536>", StringComparison.Ordinal))
                    await Send("* 2 FETCH (UID 42 BODY[1]<0> {4}\r\nbody)");
                else if (command.Contains("BODY.PEEK[2]<0.65536>", StringComparison.Ordinal))
                    await Send("* 2 FETCH (UID 42 BODY[2]<0> {65536}\r\n" + new string('A', 65536) + ")");
                else if (command.Contains("BODY.PEEK[2]<65536.65536>", StringComparison.Ordinal))
                {
                    if (DropSecondChunk) return;
                    await Send("* 2 FETCH (UID 42 BODY[2]<65536> {4}\r\nAQID)");
                }
                else Assert.Fail("Unknown FETCH request.");
            }
            else Assert.Fail($"Unexpected command {command.Split(' ')[0]}.");
            await Send($"{tag} OK done");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try { await server; }
        catch (OperationCanceledException) { }
        finally
        {
            stop.Dispose();
            listener.Stop();
            certificate.Dispose();
            File.Delete(path);
        }
    }
}
