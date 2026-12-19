using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProtonMailBridgeMcpServer;

internal sealed record Settings
{
    public ImapSettings Imap { get; init; } = new();
    public DownloadSettings Downloads { get; init; } = new();
    public SearchSettings Search { get; init; } = new();
}

internal sealed record ImapSettings
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 1143;
    public string Username { get; init; } = "";
    public string Security { get; init; } = "StartTls";
    public string CertificatePath { get; init { field = value; HasCertificatePath = true; } } = "";
    internal bool HasCertificatePath { get; private init; }
    public int TimeoutSeconds { get; init; } = 30;
}

internal sealed record DownloadSettings
{
    public string Directory { get; init; } = "~/Downloads/ProtonMail";
    public int MaximumSizeMB { get; init; } = 25;
}

internal sealed record SearchSettings
{
    public int DefaultPageSize { get; init; } = 20;
    public int MaximumPageSize { get; init; } = 100;
}

internal sealed class SettingsFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    };
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    private readonly string home;
    internal string DirectoryPath { get; }
    internal string FilePath => Path.Join(DirectoryPath, "settings.json");
    internal string DefaultCertificate => Path.Join(DirectoryPath, "bridge-cert.pem");

    public SettingsFile() : this(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"))
    { }

    internal SettingsFile(string home, string? xdgConfigHome)
    {
        if (!Path.IsPathFullyQualified(home))
            throw Invalid();
        this.home = home;
        var root = xdgConfigHome is not null && Path.IsPathFullyQualified(xdgConfigHome)
            ? xdgConfigHome : Path.Join(home, ".config");
        DirectoryPath = Path.GetFullPath(Path.Join(root, "protonmail-mcp"));
    }

    private static MailException Invalid() => new("configuration_error");

    private string Resolve(string path)
    {
        if (path.StartsWith("~/", StringComparison.Ordinal))
            path = Path.Join(home, path[2..]);
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl))
            throw Invalid();
        return Path.GetFullPath(path);
    }

    internal Settings Validate(Settings settings)
    {
        var imap = settings.Imap;
        if (imap.Host != "127.0.0.1" || imap.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(imap.Username) || imap.Username.Any(char.IsControl) ||
            imap.Security is not ("StartTls" or "SslOnConnect") ||
            imap.TimeoutSeconds < 1 ||
            settings.Downloads.MaximumSizeMB < 1 ||
            settings.Search.DefaultPageSize < 1 ||
            settings.Search.DefaultPageSize > settings.Search.MaximumPageSize)
            throw Invalid();

        return settings with
        {
            Imap = imap with { CertificatePath = imap.HasCertificatePath ? Resolve(imap.CertificatePath) : DefaultCertificate },
            Downloads = settings.Downloads with { Directory = Resolve(settings.Downloads.Directory) }
        };
    }

    public static async Task<X509Certificate2> ReadCertificateAsync(string path, CancellationToken token)
    {
        try
        {
            string pem = (await File.ReadAllTextAsync(path, token)).Trim();
            // Accept exactly one exported public certificate. Never load a private key.
            if (!PemEncoding.TryFind(pem, out var fields) ||
                pem[fields.Label] != "CERTIFICATE" || pem[fields.Location].Length != pem.Length)
                throw Invalid();
            return X509Certificate2.CreateFromPem(pem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                      CryptographicException or ArgumentException)
        {
            throw Invalid();
        }
    }

    public Task<Settings> LoadAsync(CancellationToken token) => LoadAsync(true, token);

    // Removal still needs the exact configured identity if the exported certificate was lost.
    internal async Task<Settings> LoadAsync(bool checkCertificate, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            await using var stream = File.OpenRead(FilePath);
            var settings = await JsonSerializer.DeserializeAsync<Settings>(stream, JsonOptions, token)
                ?? throw Invalid();
            var normalized = Validate(settings);
            if (checkCertificate)
            {
                using var certificate = await ReadCertificateAsync(normalized.Imap.CertificatePath, token);
            }
            return normalized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            throw Invalid();
        }
    }

    internal async Task SaveAsync(Settings settings, CancellationToken token)
    {
        var normalized = Validate(settings);
        using var certificate = await ReadCertificateAsync(normalized.Imap.CertificatePath, token);
        Directory.CreateDirectory(DirectoryPath, PrivateDirectory);
        if (new DirectoryInfo(DirectoryPath).LinkTarget != null)
            throw Invalid();
        File.SetUnixFileMode(DirectoryPath, PrivateDirectory);

        string temporary = Path.Join(DirectoryPath, $".settings-{Guid.NewGuid():N}");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = PrivateFile,
            Options = FileOptions.Asynchronous
        };
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                created = true;
                await JsonSerializer.SerializeAsync(stream, normalized, JsonOptions, token);
                await stream.FlushAsync(token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, FilePath, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
                File.Delete(temporary);
        }
    }
}
