using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class StdioTests
{
    [TestMethod]
    public async Task DiscoveryErrorsCancellationAndEofUseOnlyJsonRpc()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var home = Directory.CreateTempSubdirectory();
        using var process = new Process
        {
            StartInfo = new(Path.Join(AppContext.BaseDirectory, "protonmail-mcp"))
            {
                UseShellExecute = false,
                WorkingDirectory = home.FullName,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Environment =
                {
                    ["XDG_CONFIG_HOME"] = home.FullName,
                    ["DBUS_SESSION_BUS_ADDRESS"] = $"unix:path={home.FullName}/absent-bus"
                }
            }
        };
        var marker = Guid.NewGuid().ToString("N");

        async Task SendAsync(object message)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }

        Task CallAsync(int id, string name, object arguments) =>
            SendAsync(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name, arguments } });

        async Task<JsonElement> ReceiveAsync()
        {
            var line = await process.StandardOutput.ReadLineAsync(token);
            Assert.IsNotNull(line);
            Assert.DoesNotContain(marker, line);
            var response = JsonSerializer.Deserialize<JsonElement>(line);
            Assert.AreEqual("2.0", response.GetProperty("jsonrpc").GetString());
            return response;
        }

        async Task<JsonElement> ResultAsync(int id)
        {
            var response = await ReceiveAsync();
            Assert.AreEqual(id, response.GetProperty("id").GetInt32());
            return response.GetProperty("result");
        }

        async Task ExpectFailureAsync(int id, string code)
        {
            var result = await ResultAsync(id);
            Assert.IsTrue(result.GetProperty("isError").GetBoolean());
            var content = result.GetProperty("content")[0];
            Assert.AreEqual("text", content.GetProperty("type").GetString());
            var failure = JsonSerializer.Deserialize<JsonElement>(content.GetProperty("text").GetString()!);
            Assert.AreEqual(code, failure.GetProperty("code").GetString());
            Assert.IsFalse(failure.GetProperty("retryable").GetBoolean());
            Assert.IsFalse(string.IsNullOrWhiteSpace(failure.GetProperty("message").GetString()));
        }

        try
        {
            Assert.IsTrue(process.Start());
            var diagnostics = process.StandardError.ReadToEndAsync(token);
            await SendAsync(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-11-25",
                    capabilities = new { },
                    clientInfo = new { name = "offline-client", version = "1" }
                }
            });
            var initialized = await ResultAsync(1);
            Assert.AreEqual("protonmail-mcp", initialized.GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.AreEqual("2025-11-25", initialized.GetProperty("protocolVersion").GetString());
            Assert.IsTrue(initialized.GetProperty("capabilities").TryGetProperty("tools", out _));
            Assert.AreEqual(StdioHost.Instructions, initialized.GetProperty("instructions").GetString());

            await SendAsync(new { jsonrpc = "2.0", method = "notifications/initialized" });
            await SendAsync(new { jsonrpc = "2.0", id = 2, method = "tools/list" });
            var tools = (await ResultAsync(2)).GetProperty("tools");
            Assert.AreEqual(9, tools.GetArrayLength());
            foreach (var tool in tools.EnumerateArray())
            {
                Assert.Contains("untrusted", tool.GetProperty("description").GetString()!);
                Assert.IsFalse(tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
                Assert.AreEqual("untrusted", tool.GetProperty("outputSchema").GetProperty("properties")
                    .GetProperty("content_trust").GetProperty("const").GetString());
            }

            await CallAsync(3, "search_emails", new { limit = marker });
            await ExpectFailureAsync(3, "invalid_arguments");
            await CallAsync(4, "get_email", new { });
            await ExpectFailureAsync(4, "invalid_arguments");
            await CallAsync(5, "search_emails", new { query = marker });
            await ExpectFailureAsync(5, "configuration_error");
            await CallAsync(6, marker, new { });
            var unknown = await ReceiveAsync();
            Assert.AreEqual(6, unknown.GetProperty("id").GetInt32());
            Assert.AreEqual(-32602, unknown.GetProperty("error").GetProperty("code").GetInt32());
            await CallAsync(10, "search_emails", new[] { marker });
            var malformed = await ReceiveAsync();
            Assert.AreEqual(10, malformed.GetProperty("id").GetInt32());
            Assert.IsLessThan(0, malformed.GetProperty("error").GetProperty("code").GetInt32());

            // Hold the IMAP greeting on a private loopback endpoint. Cancellation must
            // interrupt the pending read before either TLS or credential lookup occurs.
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var file = new SettingsFile(home.FullName, home.FullName);
            Directory.CreateDirectory(file.DirectoryPath);
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=synthetic", key, HashAlgorithmName.SHA256);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            await File.WriteAllTextAsync(file.DefaultCertificate, certificate.ExportCertificatePem(), token);
            await file.SaveAsync(new Settings
            {
                Imap = new() { Username = "user@example.com", Port = ((IPEndPoint)listener.LocalEndpoint).Port }
            }, token);
            await CallAsync(7, "list_mailboxes", new { });
            using var connection = await listener.AcceptTcpClientAsync(token);
            await SendAsync(new
            {
                jsonrpc = "2.0",
                method = "notifications/cancelled",
                @params = new { requestId = 7, reason = marker }
            });
            Assert.AreEqual(0, await connection.GetStream().ReadAsync(new byte[1], token));

            await SendAsync(new { jsonrpc = "2.0", id = 8, method = "ping" });
            var ping = await ReceiveAsync();
            if (ping.GetProperty("id").GetInt32() == 7)
            {
                Assert.IsTrue(ping.TryGetProperty("error", out _));
                ping = await ReceiveAsync();
            }
            Assert.AreEqual(8, ping.GetProperty("id").GetInt32());
            Assert.IsTrue(ping.TryGetProperty("result", out _));

            await CallAsync(9, "list_mailboxes", new { });
            using var interrupted = await listener.AcceptTcpClientAsync(token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            Assert.AreEqual(0, await interrupted.GetStream().ReadAsync(new byte[1], token));
            Assert.AreEqual(0, process.ExitCode);
            Assert.AreEqual("", await process.StandardOutput.ReadToEndAsync(token));
            Assert.AreEqual("", await diagnostics);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
            home.Delete(recursive: true);
        }
    }
}
