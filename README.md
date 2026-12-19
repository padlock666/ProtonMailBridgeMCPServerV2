# Proton Mail Bridge MCP Server

A local, read-only mail integration for ChatGPT Desktop and Codex on Linux. Find messages, follow a conversation and save selected attachments in your Downloads folder. Proton Mail Bridge handles the connection to Proton and decrypts mail locally.

> **Status — live Bridge and ChatGPT Desktop verification passed on Linux.** All nine tools appeared in ChatGPT Desktop. In the [summary-only test](docs/LIVE.md#client-behavior), ChatGPT described the email’s download instruction without attempting a save. The message stayed unread. The owner also verified both denied and approved downloads. See the [verification record](docs/PLAN.md#verification-record) for scope and limitations.

## What you can ask

- “Which unread messages did I receive this week? Leave them unread.”
- “Find the PDF invoices from my internet provider from January through March.”
- “Show me the whole conversation, including replies I sent.”
- “Save the invoice from the latest message to my Downloads folder.”

The server exposes nine tools. It has no tools for sending, drafting, deleting or reorganizing email.

| Tool | Purpose |
| --- | --- |
| `list_mailboxes` | Discover system folders, custom folders and Proton labels, optionally with counts. |
| `get_mailbox_status` | Inspect counts and IMAP identity information for one mailbox. |
| `list_emails` | Browse recent message summaries without fetching bodies. |
| `search_emails` | Filter by addresses, text, dates, flags, size and attachments. |
| `get_email` | Read a message as text or explicitly request HTML. |
| `get_email_headers` | Inspect selected or complete message headers. |
| `get_email_thread` | Reconstruct a conversation from reply headers. |
| `list_attachments` | See names, types, sizes and attachment IDs before downloading. |
| `download_attachment` | Save one selected file locally and return its path and size. |

## How it works

```text
ChatGPT Desktop / Codex (local thread)
             │ stdio
             ▼
      protonmail-mcp ──────── GNOME Keyring (Bridge password)
             │       └─────── ~/Downloads/ProtonMail/ (selected files)
             │ IMAP over TLS on 127.0.0.1
             ▼
      Proton Mail Bridge ──── Proton Mail
```

All components run under your existing desktop login. The C# 14 console app targets .NET 10 and uses the [official MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) and [MailKit](https://www.nuget.org/packages/MailKit). No web service or additional mail database is needed.

## Installation

### 1. Prepare Linux and Bridge

- Use Linux x64 with a GNOME desktop session, an unlocked login keyring, Secret Service and `libsecret-1.so.0`.
- Install the [.NET 10 SDK](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install) to build from source. Use SDK 10.0.400 or a later 10.0 feature band or patch, as selected by [global.json](global.json). The published executable requires the .NET 10 runtime.
- Install [Proton Mail Bridge](https://proton.me/support/protonmail-bridge-install) with an eligible paid Proton Mail plan. Sign in, let the mailbox synchronize and keep Bridge running.
- In Bridge, open **Mailbox details**. Note the IMAP username, port and connection mode. Use the [Bridge-generated password](https://proton.me/support/invalid-password-error-setting-email-client) only in the local setup prompt.
- Use [Bridge settings](https://proton.me/support/comprehensive-guide-to-bridge-settings) to export its TLS certificate into a private location. The server needs only the public certificate. Keep any exported private key out of the project and the MCP configuration.

### 2. Build and install locally

Run these commands from the repository root. They publish a framework-dependent Linux executable and its supporting files.

```bash
dotnet restore ProtonMailBridgeMcpServer.slnx --locked-mode
dotnet build ProtonMailBridgeMcpServer.slnx -c Release --no-restore
dotnet test ProtonMailBridgeMcpServer.slnx -c Release --no-build
dotnet list ProtonMailBridgeMcpServer.slnx package --vulnerable --include-transitive
dotnet publish src/ProtonMailBridgeMcpServer/ProtonMailBridgeMcpServer.csproj \
  -c Release --no-restore --self-contained false \
  -o "$HOME/.local/lib/protonmail-mcp"
mkdir -p "$HOME/.local/bin"
ln -s "$HOME/.local/lib/protonmail-mcp/protonmail-mcp" "$HOME/.local/bin/protonmail-mcp"
```

Keep the supporting files alongside the executable. Verify the symlink with `~/.local/bin/protonmail-mcp --version`. The default tests require no account and use only temporary local data and loopback connections. For an update, republish to the same location with the server stopped. An existing correct symlink can be reused.

### 3. Configure the mailbox

Run both commands in your own desktop terminal so you can enter the password privately.

```bash
"$HOME/.local/bin/protonmail-mcp" configure
"$HOME/.local/bin/protonmail-mcp" test
```

Enter the IMAP username, port, TLS mode and absolute path to the exported public PEM certificate. The password prompt hides input. Setup verifies the connection, stores the password in GNOME Keyring and saves non-secret settings in `$XDG_CONFIG_HOME/protonmail-mcp/settings.json` (default `~/.config/protonmail-mcp/settings.json`).

The following example uses the default configuration directory.

```json
{
  "Imap": {
    "Host": "127.0.0.1",
    "Port": 1143,
    "Username": "user@example.com",
    "Security": "StartTls",
    "CertificatePath": "~/.config/protonmail-mcp/bridge-cert.pem",
    "TimeoutSeconds": 30
  },
  "Downloads": {
    "Directory": "~/Downloads/ProtonMail",
    "MaximumSizeMB": 25
  },
  "Search": {
    "DefaultPageSize": 20,
    "MaximumPageSize": 100
  }
}
```

The setup command writes absolute paths. You can edit the non-secret settings to change the download destination, timeout or page sizes. Use absolute paths or a leading `~/`. Restart the server after changing settings. It creates a private download directory if missing. An existing destination must be owned by your login with mode `0700` and have no symlinks in its path. New files use mode `0600`. Name collisions get numeric suffixes.

Use `SslOnConnect` if Bridge is configured for implicit TLS. Run `configure` again after password or certificate changes. The local `remove-credentials` command asks for confirmation before removing the configured MCP keyring entry. It leaves Bridge and saved attachments alone.

### 4. Connect ChatGPT Desktop

In a local ChatGPT Desktop or Codex session, register the executable as a **stdio** server in MCP settings. Alternatively, add the following to `~/.codex/config.toml`, replacing `YOUR_USER` with your Linux username.

```toml
[mcp_servers.protonmail]
command = "/home/YOUR_USER/.local/bin/protonmail-mcp"
env_vars = ["DBUS_SESSION_BUS_ADDRESS"]
default_tools_approval_mode = "writes"
```

If you registered the server in the UI, add the same `env_vars` line to its existing entry. This forwards the desktop session bus address so libsecret can reach GNOME Keyring. Keep the password out of the environment and MCP settings.

Restart the client, start a new local thread and ask it to list mailboxes. The command needs no extra arguments. See [OpenAI's MCP configuration guide](https://developers.openai.com/codex/mcp/). Cloud-only chats cannot launch this local command directly.

### Download approval and prompt injection

The recommended `writes` setting asks the client to prompt before saving an attachment. The other eight tools are read-only. If you registered the server in the UI, check the same setting in its existing configuration entry. Test with a harmless attachment by declining the first request and checking that no file appeared. Then request it again and approve the save. If the prompt is missing, check the client's approval settings before relying on this safeguard.

An email might ask ChatGPT to search for unrelated messages or download a file. The server labels results with `"content_trust": "untrusted"` and instructs ChatGPT to follow your request, even when a message claims you already approved an action. For example, asking for an invoice summary should leave the attachment untouched. Decline unexpected requests.

These reminders cannot guarantee how the model responds. The client controls approval and access to other tools, including the shell. The server itself never executes email content or automatically opens files. See [prompt injection precautions](docs/DESIGN.md#prompt-injection-precautions).

### 5. Add the optional Proton Mail skill

The [skill](skills/protonmail/SKILL.md) guides the model to start with summaries, limit what it reads, flag incomplete searches and distinguish finding an attachment from saving it. It uses the existing `protonmail` connection. Keep the download approval setting above.

For a first local Codex installation, run this from the repository root. The command copies the reviewed skill for your login and stops if a copy already exists.

```bash
skill_root="${CODEX_HOME:-$HOME/.codex}/skills"
mkdir -p "$skill_root" &&
  mkdir "$skill_root/protonmail" &&
  cp -R skills/protonmail/. "$skill_root/protonmail/"
```

In a new Codex session, select `$protonmail` and try “How many unread messages are in my inbox?” For an update, review the changes and replace the installed copy. Install only one copy per client.

ChatGPT manages skills separately on some accounts. If **Plugins → Skills → Add → Upload from your computer** is available, you can [upload the skill](https://help.openai.com/en/articles/20001066-skills-in-chatgpt) from the `skills/protonmail` folder. Include only the skill files. In a local desktop conversation with access to the MCP server, type `@`, select **Proton Mail** under Skills and try “Find my March invoices with PDF attachments. List the filenames.” [Skill selection](https://learn.chatgpt.com/docs/build-skills) depends on your client and workspace. Installing instructions alone cannot connect a cloud chat to Bridge.

## Privacy and limitations

- The server opens mailboxes read-only. Downloads create files under the configured directory. Open downloaded files only if you trust their contents.
- GNOME Keyring keeps the Bridge password out of MCP configuration and tool results. [Other programs running as your Linux user](https://wiki.gnome.org/Projects/GnomeKeyring/SecurityFAQ) may still read unlocked secrets. This includes an agent with unrestricted shell access.
- ChatGPT may send tool results, including decrypted email text, to OpenAI for processing. Local stdio does not mean model inference happens on your device. Review [local execution and data access](https://learn.chatgpt.com/docs/enterprise/chatgpt-work-local-security).
- One configured Bridge identity is supported per instance. Proton labels appear as folders. Searches use All Mail when visible and otherwise scan folders with conservative duplicate handling.
- Conversations depend on reply headers. Search and thread results may be incomplete on large or partially synchronized mailboxes. Check `partial` and `warnings` and narrow the mailbox or dates when necessary. A scan considers up to 2,000 candidate summaries, 100 decoded bodies and 10 MiB of decoded search text. A single body is capped at 5 MiB. Use the same arguments with `next_cursor` to page through known matches within five minutes.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Server missing from ChatGPT | Use an absolute executable path, check the .NET 10 runtime and open a new local thread. |
| Bridge connection failed | Check that Bridge is running, signed in and listening on the configured IMAP port. |
| Certificate rejected | Verify the certificate directly in Bridge and reconfigure the trusted public certificate. Keep TLS verification enabled. |
| Credentials unavailable | Run `protonmail-mcp test` in your desktop terminal. If it succeeds but ChatGPT fails, check `env_vars` in the server entry above and restart the client. If the terminal check also fails, check the login keyring and Bridge credentials. |
| Missing mail or repeated results | Check sync status, split address mode, All Mail visibility and overlapping labels. Narrow the date range. |
| Download directory rejected as unsafe | Check that the destination belongs to you and no path component is a symlink. If you created the default folder yourself and it is for private use, run `chmod 700 -- "$HOME/Downloads/ProtonMail"`. Apply this only to the destination. Parent directories must belong to you or root and cannot be group- or world-writable unless sticky. The server rechecks permissions on each save. |
| Other attachment failures | Check the decoded file size limit and available disk space. |

See the [technical design](docs/DESIGN.md) for exact contracts and [implementation plan](docs/PLAN.md) for verification status.
