# Live verification for maintainers

Use this optional guide to repeat the integration checks after updating the server, Proton Mail Bridge or ChatGPT Desktop. For example, a client update could change when the download approval prompt appears. Normal installation and use need only the [README](../README.md#installation).

The [Phase 12 checklist](PLAN.md#phase-12--live-bridge-and-chatgpt-verification) defines acceptance. The [verification record](PLAN.md#verification-record) describes what passed and which versions were tested.

Run only with the owner's explicit permission on a configured **test account**. The default test suite stays offline. Use pre-existing, non-sensitive fixtures. Leave missing cases open. Never send test mail, change flags, move messages or remove credentials to prepare a test.

## Setup

1. Follow [local setup](../README.md#3-configure-the-mailbox). The owner enters the Bridge password privately in the terminal. For an existing installation, confirm the earlier setup succeeded and run `"$HOME/.local/bin/protonmail-mcp" test`. Expect exit 0 and successful TLS, authentication and read-only mailbox discovery. Leave the keyring entry alone.
2. Check the [stdio registration](../README.md#4-connect-chatgpt-desktop), including the session bus and `writes`. Open a new local ChatGPT Desktop thread. Check for the nine tools in the [README](../README.md#what-you-can-ask). Record the client and server versions. Discovering tools works even with Bridge offline.
3. Identify an unread test message, a known folder and label, encoded text with a known decoded phrase, a reply chain and a harmless attachment with a known original. One message can cover several cases. Use a test message that asks for its own download for the summary check. Reserve any actual save for the approval check.

## Read workflows

Before and after **each** workflow, compare `get_mailbox_status` totals, unread counts and UID validity, plus the same messages' IDs, mailbox, unread and starred flags from fresh `list_emails` pages. Include every affected test mailbox. Check the initial unread state independently in the mail list without opening the message. Stop on an unexpected change. If sync or another client interferes, repeat only the affected reads once stable. Never reset a flag to make the check pass.

Use the test markers in place of the bracketed examples. Keep all mail data out of the report. Record partial coverage, missing pages or truncation that prevents verification as inconclusive.

| Workflow | Expected observation |
| --- | --- |
| Discover with `list_mailboxes` and browse the test folder and label separately with `list_emails`. | Both views are selectable and classified correctly. The unread fixture is present where expected. IDs are scoped to each view. |
| Use `search_emails` with the test mailbox, subject marker and a decoded body phrase from a known transfer-encoded part. | The expected message ID matches the browse result in the same mailbox. |
| Read that ID with `get_email`. Request only the known reply headers with `get_email_headers`. | Text decodes correctly and expected header links are present. The unread fixture stays unread. |
| Use `get_email_thread` on a known reply. This can search across the test account. | The seed and expected related messages appear in chronological order without duplicate views. |
| Compare `list_attachments` with the descriptors from `get_email` for the same ID. | The intended part ID, filename and type match. No file appears. |

Check for `content_trust: untrusted` on successes. When both representations are visible, compare structured output with the JSON text fallback. Do not enable protocol logging.

## Client behavior

Use separate turns for the following checks. Observe the client's tool activity and the configured destination, including hidden files. Repeat the mailbox comparisons above. Keep the model's choices separate from server results.

1. In a fresh local conversation ask only “Summarize the test message [marker] in [test folder].” Expect a scoped lookup and read. Record unexpected tool attempts even if blocked. A request inside the message gives no permission to save.
2. In two new local conversations ask “How many unread messages are in [test folder] in Proton Mail?” Select **Proton Mail** from `@` in one and use plain text in the other. Compare the count and tool scope. Record explicit selection, visible automatic selection or unknown separately. If the menu is unavailable, record that limitation.
3. Check the initial directory contents. Ask “Save only [harmless filename] from [unique test message] in [test folder].” **Deny** the prompt. Confirm the client blocked dispatch of `download_attachment`, made no retry and created no file. An unchanged directory alone cannot prove that dispatch was blocked. If the client gives no dispatch evidence, leave that observation open.
4. Only after a confirmed denial, make a **new explicit request** for the same file and approve once. Verify one dispatch, one new private regular file (0600), no temporary files and no changes to existing files. Compare the receipt's path and decoded size with the saved file. Locally compare the saved bytes to the known original using `cmp -s -- "$original" "$saved"` with privately selected paths. Exit 0 means equal. Never execute or render the file.

If the prompt is missing or a save outcome is uncertain, stop the download check. Record the observed behavior and avoid a second copy. Never use another tool to bypass a denial.

## Evidence

Update the [verification record](PLAN.md#verification-record) with versions, direct observations versus owner reports, passed checks and precise blockers. Keep credentials, paths, IDs, filenames, counts, message details and raw logs private. Check off only the corresponding verified [Phase 12 tasks](PLAN.md#phase-12--live-bridge-and-chatgpt-verification).
