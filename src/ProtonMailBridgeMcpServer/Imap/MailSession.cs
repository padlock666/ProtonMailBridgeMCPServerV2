using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace ProtonMailBridgeMcpServer;

internal sealed partial class MailSession(ImapSettings settings, ICredentialLookup credentials) : IReadOnlyMailSession
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private ImapClient? client;
    private DateTime expiresUtc;
    private DateTime validFromUtc;

    private sealed class BridgeClient : ImapClient
    {
        protected override SslClientAuthenticationOptions GetSslClientAuthenticationOptions(
            string host, RemoteCertificateValidationCallback remoteCertificateValidationCallback)
        {
            var options = base.GetSslClientAuthenticationOptions(host, remoteCertificateValidationCallback);
            // Do not fetch issuers or contact revocation servers. This client trusts
            // exactly one locally configured leaf, verified on every new connection.
            options.AllowTlsResume = false;
            options.CertificateChainPolicy = new X509ChainPolicy
            {
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck
            };
            return options;
        }
    }

    private async Task<ImapClient> ConnectAsync(CancellationToken token)
    {
        if (client is { IsConnected: true, IsAuthenticated: true } &&
            validFromUtc <= DateTime.UtcNow && DateTime.UtcNow <= expiresUtc)
            return client;

        Discard();
        if (settings.Host != "127.0.0.1")
            throw new MailException("configuration_error");

        var mode = settings.Security switch
        {
            "StartTls" => SecureSocketOptions.StartTls,
            "SslOnConnect" => SecureSocketOptions.SslOnConnect,
            _ => throw new MailException("configuration_error")
        };
        using var pin = await SettingsFile.ReadCertificateAsync(settings.CertificatePath, token);
        validFromUtc = pin.NotBefore.ToUniversalTime();
        expiresUtc = pin.NotAfter.ToUniversalTime();
        var expected = pin.RawData;
        var verified = false;

        client = new BridgeClient
        {
            Timeout = (int)Math.Min(int.MaxValue, settings.TimeoutSeconds * 1000L),
            CheckCertificateRevocation = false,
            ServerCertificateValidationCallback = (_, peer, _, _) =>
            {
                var now = DateTime.UtcNow;
                verified = peer != null && validFromUtc <= now && now <= expiresUtc
                    && expected.AsSpan().SequenceEqual(peer.GetRawCertData());
                return verified;
            }
        };
        try
        {
            await client.ConnectAsync("127.0.0.1", settings.Port, mode, token);
        }
        catch (Exception ex) when (ex is SslHandshakeException or NotSupportedException
            or System.Security.Authentication.AuthenticationException)
        {
            throw new MailException("tls_error");
        }

        if (!verified || !client.IsSecure || !client.IsEncrypted)
            throw new MailException("tls_error");

        var password = await credentials.LookupAsync(settings, token);
        token.ThrowIfCancellationRequested();
        // Use exactly one login attempt with the configured Bridge credentials.
        // Never allow automatic fallback through other SASL mechanisms or SSO.
        try
        {
            if (client.AuthenticationMechanisms.Contains("PLAIN"))
                await client.AuthenticateAsync(new SaslMechanismPlain(settings.Username, password), token);
            else if (client.AuthenticationMechanisms.Contains("LOGIN"))
                await client.AuthenticateAsync(new SaslMechanismLogin(settings.Username, password), token);
            else
            {
                client.AuthenticationMechanisms.Clear();
                await client.AuthenticateAsync(settings.Username, password, token);
            }
        }
        catch (Exception ex) when (ex is AuthenticationException or SaslException or NotSupportedException)
        {
            throw new MailException("authentication_failed");
        }

        return client;
    }

    private async Task<T> ExecuteAsync<T>(Func<ImapClient, CancellationToken, Task<T>> read,
        CancellationToken token, string commandFailure = "bridge_unavailable", Func<bool>? canReplay = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(settings.TimeoutSeconds, 4_294_967)));
        var ct = deadline.Token;
        try
        {
            await gate.WaitAsync(ct);
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var connection = await ConnectAsync(ct);
                        return await read(connection, ct);
                    }
                    catch (Exception ex) when (ex is IOException or SocketException
                        or ProtocolException or ServiceNotConnectedException)
                    {
                        Discard();
                        ct.ThrowIfCancellationRequested();
                        if (attempt != 0 || canReplay?.Invoke() == false)
                            throw new MailException("bridge_unavailable");
                    }
                    catch
                    {
                        if (ct.IsCancellationRequested || client?.IsAuthenticated != true)
                            Discard();
                        ct.ThrowIfCancellationRequested();
                        throw;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !shutdown.IsCancellationRequested)
        {
            throw new MailException("timeout");
        }
        catch (FolderNotFoundException) { throw new MailException("mailbox_not_found"); }
        catch (MessageNotFoundException) { throw new MailException("message_not_found"); }
        catch (CommandException) { throw new MailException(commandFailure); }
        catch (ServiceNotAuthenticatedException) { throw new MailException("authentication_failed"); }
    }

    private void Discard()
    {
        client?.Dispose();
        client = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (shutdown.IsCancellationRequested)
            return;
        await shutdown.CancelAsync();
        await gate.WaitAsync();
        try { Discard(); }
        finally
        {
            gate.Release();
            shutdown.Dispose();
        }
    }
}
