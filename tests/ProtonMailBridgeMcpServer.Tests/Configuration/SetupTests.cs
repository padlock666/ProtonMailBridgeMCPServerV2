using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class SetupTests
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory();
    private SettingsFile file = null!;
    private readonly FakeTerminal terminal = new();
    private readonly FakeStore store = new();
    private readonly string marker = Guid.NewGuid().ToString("N");

    [TestInitialize]
    public void SetUp()
    {
        file = new SettingsFile(home.FullName, Path.Join(home.FullName, "custom"));
        Directory.CreateDirectory(file.DirectoryPath);
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=synthetic", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllText(file.DefaultCertificate, certificate.ExportCertificatePem());
    }

    [TestCleanup]
    public void Cleanup() => home.Delete(recursive: true);

    [TestMethod]
    public async Task ValidateDefaultsExpandHomeAndSavePrivately()
    {
        Assert.AreEqual(Path.Join(home.FullName, ".config/protonmail-mcp"),
            new SettingsFile(home.FullName, "relative").DirectoryPath);
        Assert.AreEqual(Path.Join(home.FullName, "custom/protonmail-mcp"), file.DirectoryPath);
        await File.WriteAllTextAsync(file.FilePath, """{"Imap":{"Username":"user@example.com"}}""");
        var settings = await file.LoadAsync(default);
        Assert.AreEqual(new ImapSettings { Username = "user@example.com", CertificatePath = file.DefaultCertificate }, settings.Imap);
        Assert.AreEqual(new DownloadSettings { Directory = Path.Join(home.FullName, "Downloads/ProtonMail") }, settings.Downloads);
        Assert.AreEqual(new SearchSettings(), settings.Search);
        var update = settings with
        {
            Imap = settings.Imap with { Port = 993, Security = "SslOnConnect", TimeoutSeconds = 12 },
            Downloads = new() { Directory = "~/custom/downloads", MaximumSizeMB = 123 },
            Search = new() { DefaultPageSize = 2, MaximumPageSize = 5 }
        };
        await file.SaveAsync(update, default);
        Assert.AreEqual(file.Validate(update), await file.LoadAsync(default));
        Assert.AreEqual((UnixFileMode)0x180, File.GetUnixFileMode(file.FilePath));
        Assert.AreEqual((UnixFileMode)0x1C0, File.GetUnixFileMode(file.DirectoryPath));
        Assert.DoesNotContain("password", (await File.ReadAllTextAsync(file.FilePath)).ToLowerInvariant());
        await Assert.ThrowsAsync<OperationCanceledException>(() => file.SaveAsync(settings, new CancellationToken(true)));
        Assert.AreEqual(file.Validate(update), await file.LoadAsync(default));
        Assert.IsEmpty(Directory.GetFiles(file.DirectoryPath, ".settings-*"));
    }

    [TestMethod]
    public async Task RejectMalformedMissingUnknownAndOutOfRangeValues()
    {
        foreach (var json in new[]
        {
            "{", "{}", "null", """{"Imap":null}""", """{"Imap":{"Username":" "}}""",
            """{"Imap":{"Username":null}}""", """{"Imap":{"Username":"x","Username":"y"}}""",
            """{"Imap":{"Username":"u","Host":"::1"}}""", """{"Imap":{"Username":"x","Port":0}}""",
            """{"Imap":{"Username":"x","Port":65536}}""", """{"Imap":{"Username":"x","Port":"123"}}""",
            """{"Imap":{"Username":"x","Security":"None"}}""", """{"Imap":{"Username":"x","TimeoutSeconds":0}}""",
            """{"Imap":{"Username":"x","CertificatePath":"relative"}}""", """{"Imap":{"Username":"x","CertificatePath":""}}""",
            """{"Imap":{"Username":"x"},"Downloads":{"Directory":"relative"}}""",
            """{"Imap":{"Username":"x"},"Downloads":{"MaximumSizeMB":-1}}""",
            """{"Imap":{"Username":"x"},"Search":{"DefaultPageSize":0}}""",
            """{"Imap":{"Username":"x"},"Search":{"MaximumPageSize":5}}""",
            """{"Imap":{"Username":"x"},"Password":""}""", """{"Imap":{"Username":"x","Password":""}}"""
        })
        {
            await File.WriteAllTextAsync(file.FilePath, json);
            var error = await Assert.ThrowsAsync<MailException>(() => file.LoadAsync(default), json);
            Assert.AreEqual("configuration_error", error.Code);
        }

        await File.WriteAllTextAsync(file.FilePath, """{"Imap":{"Username":"x"}}""");
        await File.AppendAllTextAsync(file.DefaultCertificate, "\n-----BEGIN PRIVATE KEY-----\n");
        await Assert.ThrowsAsync<MailException>(() => file.LoadAsync(default));
        await File.WriteAllTextAsync(file.DefaultCertificate, "invalid");
        await Assert.ThrowsAsync<MailException>(() => file.LoadAsync(default));
        File.Delete(file.DefaultCertificate);
        await Assert.ThrowsAsync<MailException>(() => file.LoadAsync(default));
    }

    [TestMethod]
    public async Task HelpAndVersionStayOfflineAndInvalidArgumentsAreNeverEchoed()
    {
        var cli = new Cli(terminal, () => throw new InvalidOperationException(), store, (_, _, _) => throw new InvalidOperationException());
        terminal.Interactive = false;
        Assert.AreEqual(0, await cli.ExecuteAsync(["--help"], default));
        Assert.AreEqual(0, await cli.ExecuteAsync(["--version"], default));
        Assert.AreEqual(1, await cli.ExecuteAsync(["configure"], default));
        Assert.AreEqual(1, await cli.ExecuteAsync(["remove-credentials"], default));
        Assert.AreEqual(2, await cli.ExecuteAsync(["configure", "unexpected"], default));
        Assert.AreEqual(2, await cli.ExecuteAsync(["unknown"], default));
        Assert.DoesNotContain("unexpected", terminal.Output);
        Assert.AreEqual(0, store.Writes);
    }

    [TestMethod]
    public async Task VerifyBeforeSavingAndConfirmRemovalOnlyForConfiguredIdentity()
    {
        bool verified = false;
        var cli = new Cli(terminal, () => file, store, async (identity, lookup, ct) =>
        {
            if (await lookup.LookupAsync(identity, ct) != marker)
                throw new InvalidOperationException();
            verified = true;
        });
        terminal.Answers = new(["user@example.com", "", "", "", marker]);
        Assert.AreEqual(0, await cli.ExecuteAsync(["configure"], default));
        Assert.IsTrue(verified);
        Assert.AreEqual(1, terminal.Hidden);
        Assert.AreEqual(1, store.Writes);
        Assert.AreEqual(0, store.Lookups);
        var saved = await File.ReadAllTextAsync(file.FilePath);
        Assert.DoesNotContain(marker, saved);
        verified = false;
        Assert.AreEqual(0, await cli.ExecuteAsync(["test"], default));
        Assert.IsTrue(verified);
        Assert.AreEqual(1, store.Lookups);

        var failing = new Cli(terminal, () => file, store, (_, _, _) => throw new IOException(marker));
        terminal.Answers = new(["another@example.com", "993", "SslOnConnect", "", marker]);
        Assert.AreEqual(1, await failing.ExecuteAsync(["configure"], default));
        Assert.AreEqual(saved, await File.ReadAllTextAsync(file.FilePath));
        Assert.AreEqual(1, store.Writes);

        File.Delete(file.DefaultCertificate);
        terminal.Answers = new(["", "Y"]);
        Assert.AreEqual(0, await cli.ExecuteAsync(["remove-credentials"], default));
        Assert.AreEqual(0, store.Removals);
        Assert.AreEqual(0, await cli.ExecuteAsync(["remove-credentials"], default));
        Assert.AreEqual(1, store.Removals);
        Assert.AreEqual(saved, await File.ReadAllTextAsync(file.FilePath));
        Assert.DoesNotContain(marker, terminal.Output);
    }

    [TestMethod]
    public async Task ReportPartialSaveFailuresAndCancellation()
    {
        var cli = new Cli(terminal, () => file, store, (_, _, _) => Task.CompletedTask);
        terminal.Answers = new(["user@example.com", "", "", "", marker]);
        Assert.AreEqual(1, await cli.ExecuteAsync(["configure"], new CancellationToken(true)));
        Assert.AreEqual(0, store.Writes);
        Directory.CreateDirectory(file.FilePath);
        Assert.AreEqual(1, await cli.ExecuteAsync(["configure"], default));
        Assert.AreEqual(1, store.Writes);
        Assert.Contains("Credential saved, but settings could not be saved", terminal.Output);
        Assert.DoesNotContain(marker, terminal.Output);
        Assert.IsEmpty(Directory.GetFiles(file.DirectoryPath, ".settings-*"));
    }

    private sealed class FakeTerminal : ITerminal
    {
        public bool Interactive { get; set; } = true;
        public string Output { get; private set; } = "";
        public Queue<string> Answers { get; set; } = [];
        public int Hidden { get; private set; }

        public string Prompt(string prompt, bool hidden)
        {
            Output += prompt;
            if (hidden) Hidden++;
            return Answers.Dequeue();
        }
        public void Print(string message, bool diagnostic) => Output += message;
    }

    private sealed class FakeStore : ICredentialStore
    {
        private readonly Dictionary<ImapSettings, string> entries = [];
        public int Writes { get; private set; }
        public int Lookups { get; private set; }
        public int Removals { get; private set; }

        public Task<string> LookupAsync(ImapSettings settings, CancellationToken token)
        {
            Lookups++;
            return Task.FromResult(entries[settings]);
        }

        public Task StoreAsync(ImapSettings settings, string password, CancellationToken token)
        {
            entries[settings] = password;
            Writes++;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(ImapSettings settings, CancellationToken token)
        {
            if (entries.Remove(settings)) Removals++;
            return Task.CompletedTask;
        }
    }
}
