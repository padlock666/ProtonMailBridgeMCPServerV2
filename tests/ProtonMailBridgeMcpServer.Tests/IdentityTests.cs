namespace ProtonMailBridgeMcpServer.Tests;

[TestClass]
public sealed class IdentityTests
{
    [TestMethod]
    public void ReferenceIsCanonicalScopedAndGenerationSpecific()
    {
        var ids = new MessageIds("fixture");
        var key = new MessageKey("Labels/📬", 11, 42);
        var encoded = ids.Encode(key);
        Assert.AreEqual(key, ids.Decode(encoded));
        Assert.AreNotEqual(encoded, ids.Encode(key with { Mailbox = "INBOX" }));
        Assert.AreNotEqual(encoded, ids.Encode(key with { Validity = 12 }));
        Assert.AreEqual("stale_message", Assert.Throws<MailException>(() =>
            new MessageIds("another").Decode(encoded)).Code);
        foreach (var malformed in new[] { "", "{", encoded + "=", new string('a', 20000) })
            Assert.Throws<MailException>(() => ids.Decode(malformed));
    }
}
