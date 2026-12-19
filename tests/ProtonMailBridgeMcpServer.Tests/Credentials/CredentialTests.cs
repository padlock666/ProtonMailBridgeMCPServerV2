using System.Runtime.InteropServices;

namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class CredentialTests
{
    private readonly ImapSettings identity = new() { Username = "user@example.com" };
    private readonly string marker = Guid.NewGuid().ToString("N");

    [TestMethod]
    public async Task KeyringAttributesSeparateUsersAndPortsDuringReplacementAndRemoval()
    {
        var entries = new Dictionary<string, string>();
        var requests = new List<Scope>();
        var store = new CredentialStore((attributes, _) =>
        {
            if (attributes.Count != 5 || attributes["application"] != "protonmail-mcp" ||
                attributes["host"] != "127.0.0.1" || attributes["protocol"] != "imap" ||
                attributes.Values.Any(value => value.Contains(marker)))
                throw new InvalidOperationException();
            var scope = new Scope(entries, attributes["username"] + ":" + attributes["port"]);
            requests.Add(scope);
            return scope;
        });
        var otherUser = identity with { Username = "other@example.com" };
        var otherPort = identity with { Port = 993 };
        await store.StoreAsync(identity, "first", default);
        await store.StoreAsync(identity, marker, default);
        Assert.HasCount(1, entries);
        Assert.IsTrue(marker.Equals(entries["user@example.com:1143"], StringComparison.Ordinal));
        Assert.IsTrue(marker.Equals(await store.LookupAsync(identity, default), StringComparison.Ordinal));
        await Assert.ThrowsAsync<MailException>(() => store.LookupAsync(otherUser, default));
        await Assert.ThrowsAsync<MailException>(() => store.RemoveAsync(otherPort, default));
        await store.StoreAsync(otherPort, "second", default);
        await store.StoreAsync(otherUser, "third", default);
        await store.RemoveAsync(identity, default);
        await Assert.ThrowsAsync<MailException>(() => store.LookupAsync(identity, default));
        Assert.AreEqual("second", await store.LookupAsync(otherPort, default));
        Assert.AreEqual("third", await store.LookupAsync(otherUser, default));
        Assert.AreEqual(3, requests.Sum(x => x.PasswordFrees));
        Assert.IsTrue(requests.All(x => x.Disposed));
        await Assert.ThrowsAsync<MailException>(() => store.RemoveAsync(identity with
        {
            Username = identity.Username + "\0truncated"
        }, default));
    }

    [TestMethod]
    public async Task MissingLibraryAndUnavailableBusAreSanitized()
    {
        foreach (var failure in new Exception[] { new DllNotFoundException(marker), new IOException(marker) })
        {
            var store = new CredentialStore((_, _) => throw failure);
            var error = await Assert.ThrowsAsync<MailException>(() => store.LookupAsync(identity, default));
            Assert.AreEqual("credential_unavailable", error.Code);
            Assert.DoesNotContain(marker, error.ToString());
            await Assert.ThrowsAsync<MailException>(() => store.StoreAsync(identity, marker, default));
            await Assert.ThrowsAsync<MailException>(() => store.RemoveAsync(identity, default));
        }
    }

    [TestMethod]
    public async Task LockedKeyringReleasesNativePasswordAndError()
    {
        var requests = new List<Scope>();
        var store = new CredentialStore((_, _) =>
        {
            var scope = new Scope(new Dictionary<string, string> { ["key"] = marker }, "key") { Locked = true };
            requests.Add(scope);
            return scope;
        });
        var error = await Assert.ThrowsAsync<MailException>(() => store.LookupAsync(identity, default));
        Assert.AreEqual("credential_unavailable", error.Code);
        Assert.DoesNotContain(marker, error.ToString());
        await Assert.ThrowsAsync<MailException>(() => store.StoreAsync(identity, marker, default));
        await Assert.ThrowsAsync<MailException>(() => store.RemoveAsync(identity, default));
        Assert.AreEqual(1, requests.Sum(x => x.PasswordFrees));
        Assert.IsTrue(requests.All(x => x.ErrorFrees == 1 && x.Disposed));
    }

    [TestMethod]
    public async Task CancellationDisposesScopeAndReturnedPassword()
    {
        using var cancellation = new CancellationTokenSource();
        var scope = new Scope(new Dictionary<string, string> { ["key"] = marker }, "key")
        {
            OnLookup = cancellation.Cancel
        };
        var store = new CredentialStore((_, _) => scope);
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.LookupAsync(identity, cancellation.Token));
        Assert.IsTrue(scope.Disposed);
        Assert.AreEqual(1, scope.PasswordFrees);
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.RemoveAsync(identity, cancellation.Token));
    }

    private sealed class Scope(Dictionary<string, string> entries, string key) : ISecretSession
    {
        public int PasswordFrees { get; private set; }
        public int ErrorFrees { get; private set; }
        public bool Disposed { get; private set; }
        public bool Locked { get; init; }
        public Action? OnLookup { get; init; }

        public nint Lookup(out nint error)
        {
            error = Locked ? 1 : 0;
            OnLookup?.Invoke();
            return entries.TryGetValue(key, out var value) ? Marshal.StringToCoTaskMemUTF8(value) : 0;
        }

        public bool Store(string password, out nint error)
        {
            error = Locked ? 1 : 0;
            if (Locked) return false;
            entries[key] = password;
            return true;
        }

        public bool Remove(out nint error)
        {
            error = Locked ? 1 : 0;
            return !Locked && entries.Remove(key);
        }

        public void FreePassword(nint password)
        {
            Marshal.ZeroFreeCoTaskMemUTF8(password);
            PasswordFrees++;
        }

        public void FreeError(nint error) => ErrorFrees++;
        public void Dispose() => Disposed = true;
    }
}
