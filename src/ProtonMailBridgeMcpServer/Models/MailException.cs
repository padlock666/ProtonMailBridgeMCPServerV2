namespace ProtonMailBridgeMcpServer;

internal sealed class MailException(string code) : Exception(Describe(code))
{
    public string Code { get; } = code;
    public bool Retryable => Code is "bridge_unavailable" or "timeout" or "mailbox_list_failed";

    private static string Describe(string code) => code switch
    {
        "configuration_error" => "Check local settings and run protonmail-mcp configure.",
        "credential_unavailable" => "Unlock the login keyring and run protonmail-mcp test or configure.",
        "tls_error" => "Verify the Bridge certificate, connection mode and local clock.",
        "authentication_failed" => "Check Mailbox details and run protonmail-mcp configure.",
        "bridge_unavailable" => "Check Bridge is running and synchronized, then retry.",
        "timeout" => "The request timed out. Narrow the request and retry.",
        "invalid_arguments" => "Check the arguments against the tool schema and configured limits.",
        "mailbox_list_failed" => "Could not list mailboxes. Check Bridge sync and retry.",
        "mailbox_not_found" => "List mailboxes and choose an existing name.",
        "mailbox_not_selectable" => "Choose a selectable mailbox.",
        "invalid_cursor" => "Restart pagination without a cursor.",
        "stale_message" or "message_not_found" => "List messages again to obtain a current identifier.",
        "attachment_not_found" => "List attachments again and choose a part from this message.",
        "attachment_too_large" => "The decoded attachment exceeds the configured size limit.",
        "unsafe_path" => "Check the download directory ownership, permissions and path.",
        "decode_failed" => "Could not decode this message or part. Inspect it in Proton Mail.",
        "download_failed" => "Check disk space and download directory access.",
        _ => "The operation failed. Run protonmail-mcp test."
    };
}
