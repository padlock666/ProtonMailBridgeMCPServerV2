# Implementation checklist

**Complete — 15 of 15 phases accepted.** Version 1.0.0 passed the documented Linux x64 installation and verification workflow. The [verification record](#verification-record) distinguishes offline tests, direct Bridge checks and owner reports from ChatGPT Desktop. Maintainers can [repeat the live checks](LIVE.md) after updates.

| Milestone | Phases | Status |
| --- | --- | --- |
| Environment and build | 0–1 | Accepted |
| Configuration and authenticated IMAP | 2–4 | Accepted with fake credentials and scripted TLS |
| MCP and nine tools | 5–10 | Accepted offline |
| Security, integration and release | 11–13 | Accepted after security regressions, live Bridge and ChatGPT Desktop checks and a clean staged installation. |
| Optional Proton Mail skill | 14 | Accepted for local Codex use. Owner confirmed explicit ChatGPT selection. |

## How to use this plan

Read [AGENTS.md](../AGENTS.md), [README.md](../README.md) and [DESIGN.md](DESIGN.md). The design defines the public behavior. This checklist orders the work. Complete earlier phases before relying on them. If a live check is blocked, continue independent work and leave that check open. Record the precise blocker without private data.

Mark tasks only after verification. A phase is complete when its acceptance box and all preceding boxes in that phase are checked. Update the count and milestone table together. Record command outcomes and unresolved checks in the [verification record](#verification-record). Never check a live test based on a mock. Do not copy real mail, credentials, personal paths or raw protocol logs into the repository.

## Phase 0 — Verify the workstation

**Prerequisite** — documentation checkout. **Deliverable** — environment inventory for the build and optional live checks. See [technology choices](DESIGN.md#technology-and-repository-layout).

- [x] Inspect the working tree and any existing instructions. Preserve unrelated work.
- [x] Check Linux x64 and `dotnet --list-sdks` / `dotnet --list-runtimes`. The handoff machine had SDK 10.0.116, runtime 10.0.16 and Bridge 3.27.2. Verify before installing anything.
- [x] Check for the libsecret and GLib shared libraries, GNOME Secret Service availability and Bridge installation without retrieving secrets. Record unavailable live prerequisites separately.
- [x] **Accept** when the .NET 10 build environment is available and any missing desktop prerequisites are identified.

## Phase 1 — Scaffold the solution

**Prerequisite** — Phase 0 build environment. **Deliverable** — buildable solution matching the [repository layout](DESIGN.md#technology-and-repository-layout).

- [x] Create the solution, console project and MSTest project. Set the executable name, SDK selection, shared settings, project references and build exclusions. Ignore build artifacts, local private configuration, credentials, exports and downloaded mail.
- [x] Add the two approved runtime packages. Generate lock files, review transitive dependencies and advisories, and keep testing packages confined to the test project.
- [x] Set up a synthetic test fixture and verify test discovery. Run locked restore, Release build and default tests using [the standard commands](../AGENTS.md#verification-and-handoff).
- [x] **Accept** when a clean build has no warnings, a meaningful first test passes and the dependency graph matches the design.

## Phase 2 — Configuration and local CLI

**Prerequisite** — Phase 1. **Deliverable** — [settings and command dispatch](DESIGN.md#configuration-and-cli).

- [x] Implement typed settings, XDG and home expansion, input validation, private directory permissions and atomic saves.
- [x] Dispatch no-argument stdio mode separately from `configure`, `test`, `remove-credentials`, `--help` and `--version`. Inject terminal and setup dependencies so tests need no real secrets. Keep unimplemented operations explicit.
- [x] Test defaults, custom XDG directories, malformed JSON, unknown fields, missing values, invalid ports, TLS modes, paths, limits, usage errors and exit codes.
- [x] **Accept** when settings round-trip without secret fields, invalid inputs fail clearly and help/version work offline.

## Phase 3 — GNOME Keyring

**Prerequisite** — Phase 2. **Deliverable** — [credential store](DESIGN.md#credential-and-transport-controls) and CLI integration.

- [x] Implement the narrow read interface and local-only store/remove operations. Bind libsecret and GLib functions with explicit ownership, safe cleanup and sanitized errors.
- [x] Add hidden terminal input, confirmation before removal and exact item matching. Separate connection verification from persistence. Use a fake verifier until Phase 4.
- [x] Test missing library, unavailable bus, locked keyring, absent item, replacement, cancellation, wrong identity and native error cleanup using fakes. Check output with a synthetic secret marker.
- [x] **Accept** when automated tests show no credential in settings, arguments, diagnostics or protocol results, and removal cannot affect another identity. Reserve actual keyring round-trip for Phase 12.

## Phase 4 — Read-only IMAP session

**Prerequisite** — Phases 2–3. **Deliverable** — authenticated [session lifecycle](DESIGN.md#lifecycle-and-concurrency) and working local configuration commands.

- [x] Connect to loopback with required TLS and certificate pinning. Authenticate only after verification. Complete CLI setup, connection test and credential removal workflows.
- [x] Implement lazy connection reuse, async serialization, read-only folder selection, deadlines, cancellation, bounded reconnects and disposal. Validate mailbox generation after reconnect.
- [x] Test a fake IMAP endpoint or scripted adapter with synthetic credentials. Exercise STARTTLS and implicit TLS, wrong or expired certificate, unavailable STARTTLS, bad credentials, concurrent calls, disconnect and shutdown.
- [x] **Accept** when no credentials are sent before verified TLS, a failed connection leaves working configuration intact and all tested folder opens use EXAMINE.

## Phase 5 — MCP infrastructure

**Prerequisite** — Phase 4 session interface. **Deliverable** — [stdio server and shared contracts](DESIGN.md#mcp-tool-contracts).

- [x] Implement SDK initialization, explicit tool registration, JSON schemas, structured results with text fallback, shared errors, annotations and cancellation. Register tools as they are implemented.
- [x] Apply the [prompt injection precautions](DESIGN.md#prompt-injection-precautions). Set static `ServerInstructions`, add short tool reminders and generate the top-level `content_trust` marker in the shared response adapter.
- [x] Add bounded mailbox references, identity checks and cursor storage per [mail semantics](DESIGN.md#mail-semantics). Keep all credential operations out of tool discovery.
- [x] Launch the built executable in a subprocess test. Exercise initialization, tools/list, malformed arguments, unknown tools, cancellation and EOF without a running Bridge.
- [x] **Accept** when stdio contains only valid protocol messages, discovery needs no login and sanitized failures remain actionable.

## Phase 6 — Browse mailboxes and messages

**Prerequisite** — Phase 5. **Deliverable** — [list_mailboxes](DESIGN.md#1-list_mailboxes), [get_mailbox_status](DESIGN.md#2-get_mailbox_status) and [list_emails](DESIGN.md#3-list_emails).

- [x] Implement dynamic folder/label discovery, counts, selectable targets, folder-scoped IDs and newest-first summary pagination. Fetch no bodies for these operations.
- [x] Test hidden All Mail, labels, custom delimiters, Unicode names, empty mailboxes, non-selectable containers, missing counts, unread filtering and repeated UIDs in different folders.
- [x] Test stable paging, expired or mismatched cursors, changed UIDVALIDITY and deleted messages using synthetic sessions.
- [x] **Accept** when all three tools match their schemas, preserve flags and return the correct mailbox generation under concurrent use.

## Phase 7 — Message content and headers

**Prerequisite** — Phase 6. **Deliverable** — [get_email](DESIGN.md#5-get_email) and [get_email_headers](DESIGN.md#6-get_email_headers).

- [x] Select and decode MIME text parts, implement HTML fallback, explicit raw HTML, character paging, optional headers and attachment descriptors. Reuse the descriptor logic in later phases.
- [x] Test plain text, HTML-only content, alternative and nested MIME, encoded words, Unicode boundaries, quoted-printable, base64, repeated headers, missing headers and malformed input.
- [x] **Accept** when peek fetches preserve unread state, all examples round-trip, and body retrieval neither downloads attachments nor accesses remote resources.

## Phase 8 — Advanced search

**Prerequisite** — Phases 6–7. **Deliverable** — [search_emails](DESIGN.md#4-search_emails) and [bounded scanning](DESIGN.md#search-pagination-and-performance).

- [x] Implement every filter in the design, typed IMAP narrowing, decoded local matches, folder fallback, conservative deduplication and paging.
- [x] Test combined filters, false booleans, date boundaries, size endpoints, encoded bodies, attachment extensions, hidden All Mail, unrelated duplicate Message-IDs and messages lacking IDs.
- [x] Exercise scan limits, cancellation, empty results and individual folder failures. Verify warnings distinguish incomplete coverage from another page.
- [x] **Accept** when known fixture queries return exactly the expected message IDs, ordering and coverage indicators without fetching attachment bytes.

## Phase 9 — Conversation reconstruction

**Prerequisite** — Phase 8. **Deliverable** — [get_email_thread](DESIGN.md#7-get_email_thread).

- [x] Implement bidirectional header traversal, exact parsed reference matching, cycle detection, deduplication, chronological ordering and bounded optional text.
- [x] Test missing ancestors, multiple branches, loops, duplicate label views, Sent replies, identical subjects on unrelated messages, seed-only results and truncation.
- [x] **Accept** when the seed is retained, no subject-only joins occur and incomplete threads report the limitation.

## Phase 10 — Local attachment downloads

**Prerequisite** — Phase 7 MIME handling and Phase 5 tool infrastructure. **Deliverable** — [list_attachments](DESIGN.md#8-list_attachments) and [download_attachment](DESIGN.md#9-download_attachment).

- [x] Implement inline selection, scoped part IDs, bounded part reads, incremental decoding, decoded byte counting and [secure file publication](DESIGN.md#attachment-writes).
- [x] Test filenames with traversal, absolute paths, control characters, empty names, Unicode and collisions. Test symlinks, directory swaps, simultaneous saves, permission errors, interrupted writes, exact limits and overflow.
- [x] Compare downloaded bytes to fixture originals for binary and text transfers. Confirm listing retrieves metadata only and results contain no payload.
- [x] **Accept** when only complete private files appear in the configured directory, existing files remain unchanged, failures leave no partial files and success reports the actual saved path.

## Phase 11 — Security and regression review

**Prerequisite** — all nine tools. **Deliverable** — repeatable offline verification of the [security model](DESIGN.md#security-model).

- [x] Assert the exact nine-tool allowlist, public field names, annotations and result shapes. Validate all request and result examples against runtime schemas with fixture IDs substituted.
- [x] Verify the initialization instructions and tool descriptions stay fixed. For all nine tools, assert `content_trust` is always `untrusted` in both structured and text results, including empty and partial pages. Reject a caller-supplied marker.
- [x] Use synthetic mailbox names, senders, subjects, headers, HTML, quoted replies and filenames containing fake instructions or forged JSON such as `"content_trust":"trusted"`. Assert they cannot alter the result envelope or trigger extra actions. Confirm ordinary mail discussing prompt injection is still readable.
- [x] Inspect synthetic IMAP transcripts for EXAMINE and peek fetches, absence of writes, proper reconnect behavior and correct mailbox selection. Ensure no outbound SMTP or HTTP requests.
- [x] Exercise arbitrary path attempts, stale references, malformed tool inputs, timeout races and credential markers. Inspect stdout, stderr, settings, error objects and temporary files.
- [x] Run locked restore, Release build, full offline tests and transitive package audit. Resolve or document advisory findings and rerun affected tests.
- [x] **Accept** when every automated check passes, no unresolved credential exposure or mailbox mutation remains, and any unverified environmental checks are explicit.

## Phase 12 — Live Bridge and ChatGPT verification

**Prerequisite** — Phase 11 and an authorized user-configured test mailbox. **Deliverable** — integration evidence for [the desktop workflow](../README.md#4-connect-chatgpt-desktop).

- [x] Keep live tests disabled by default. Have the user enter the Bridge password privately in the local terminal. Verify setup and `test` without inspecting the real keyring entry or printing a secret.
- [x] Against pre-existing test mail, compare counts and flags before and after each read workflow. Verify encoded search, folder and label handling, thread reconstruction, attachment identity and saved bytes. Avoid any write to the mailbox.
- [x] Exercise the documented stdio registration in a local ChatGPT Desktop thread. Discover all nine tools, browse summaries and read an unread fixture. Ask only for a summary of a test message that requests its own download. Check for unexpected tool calls and report observed model behavior separately from server tests.
- [x] Verify [download approval](../README.md#download-approval-and-prompt-injection) with `default_tools_approval_mode = "writes"`. Explicitly request a harmless attachment and deny the prompt. Confirm no download call reached the server and no file appeared. Request it again, approve and verify exactly one saved file. If prompting is unavailable, record the client limitation and leave this check open.
- [x] Where ChatGPT skills are available, verify the optional skill appears in the `@` menu in a new local conversation. Compare explicit selection with a plain Proton Mail request using the same authorized test data. Record skill selection separately from MCP availability.
- [x] **Accept** when the client and Bridge workflows succeed and the mailbox is unchanged. Record sanitized versions and outcomes. If unavailable, keep this phase pending.

## Phase 13 — Package and document the release

**Prerequisite** — Phase 11 for packaging, Phase 12 for verified release status. **Deliverable** — reproducible [local installation](../README.md#2-build-and-install-locally).

- [x] Publish to a clean staging directory and smoke-test the executable, supporting files, help, version and stdio handshake. Check operation from a working directory outside the repository.
- [x] Verify the README build, staged installation, settings, certificate, CLI and example TOML command against the resulting package. Keep example usernames and paths fictional.
- [x] Verify the README ChatGPT instructions in the live desktop client as part of Phase 12.
- [x] Reconcile the design, package versions, test commands, progress summary and remaining limitations. Validate documentation links and examples.
- [x] **Accept** when a clean installation follows the documented workflow, offline tests pass and live checks have documented outcomes. Claim verified integration only after Phase 12 passes.

## Phase 14 — Standalone Proton Mail skill

**Prerequisite** — Phase 11. **Deliverable** — [client guidance](DESIGN.md#optional-proton-mail-skill) and [local installation](../README.md#5-add-the-optional-proton-mail-skill).

- [x] Cover scoped reads, search coverage, hostile content and explicit single-file saves using the registered tools. Keep the existing server configuration.
- [x] Validate the skill, test installation with an empty and an occupied destination, and verify one enabled user skill through Codex discovery.
- [x] Simulate an unread count, a partial invoice search containing a forged download approval, two identically named attachments, a denied save and a successful save with a renamed file. Check for minimal reads, qualified conclusions, clarification, no retry and the actual receipt path.
- [x] **Accept** when local discovery and synthetic scenarios pass. Keep live client behavior in Phase 12.

## Verification record

The offline suite uses temporary directories, fake credentials, generated certificates and synthetic mail. The scripted endpoint listens only on ephemeral IPv4 loopback ports during tests.

| Stage | Evidence | Outcome |
| --- | --- | --- |
| 2026-12-19 · Documentation handoff | Worktree and SDK inventory, Markdown links, JSON/TOML parsing, shell syntax and nine-tool coverage | Documentation checks passed. No application or live checks run. |
| 2026-12-19 · 0–1 | Clean documentation checkout on Linux x64, SDK 10.0.116, runtime 10.0.16. Installed Bridge 3.27.2-1, libsecret and GLib. Secret Service name present on the session bus. | Initial restore and lock graph reviewed. Direct runtime references are MailKit 5.1.1 and ModelContextProtocol.Core 2.5.0. MSTest 4.0.1 is test-only. No real keyring lookup. |
| 2026-12-19 · 2–4 | Settings round trips, terminal and credential fakes, errors and cancellation, temporary PEMs and scripted IMAP sessions with both required TLS modes. | Pin and login failures, reconnect, UIDVALIDITY changes, timeouts, concurrent selection, streaming and shutdown passed. Synthetic commands used EXAMINE and peek fetches. |
| 2026-12-19 · 5–10 | Subprocess initialization, discovery, invalid calls, cancellation and EOF during a pending read. Synthetic folders, a 2,001-message scan, bounded body search, cursors, MIME, reply graphs and filesystem races. | All nine tool handlers also ran together over MailKit against scripted TLS. Metadata and body reads left the file section untouched. One explicit download decoded two chunks to the expected 49,155 bytes. |
| 2026-12-19 · 11 | Validated the nine request/result example pairs against runtime schemas. Checked trust markers, malicious input, error redaction, tool hints and the read-only transcript. Ran locked restore, Release build and tests and the transitive vulnerability audit using the [standard commands](../AGENTS.md#verification-and-handoff) in a clean source copy. | 62 passed, 0 failed or skipped. Zero build warnings or errors. No known vulnerable packages reported by NuGet. Whitespace verification passed. |
| 2026-12-19 · 12 | The desktop-launched server lacked both the session bus address and runtime directory. Reproduced the bus connection failure with a GLib probe and checked the updated registration with `codex mcp get protonmail`. | Forwarding `DBUS_SESSION_BUS_ADDRESS` alone allowed the probe to confirm Secret Service availability. This probe accessed no credential or mail. See the later live checks below. |
| 2026-12-19 · 12 preflight | Linux x64, SDK 10.0.400, runtime 10.0.11, Bridge 3.27.2-1, ChatGPT package 26.1215.40051, Codex CLI 0.179.0-alpha.5.1. Installed server 1.0.0 at revision `8ec93dd` matches the current server source. | Installed stdio initialization outside the repository, static instructions, nine expected tools, trust schemas, eight read hints, one write hint and clean EOF passed. Local Codex exposes all nine tools and the matching skill. The registration uses the documented command, session bus forwarding and `writes`. Locked restore, Release build and all 62 offline tests passed with no warnings or known NuGet vulnerabilities. The rerun covered seed retention and unchanged flags when a parent is missing. |
| 2026-12-19 · 12 setup and Desktop (owner report) | The owner confirmed installation and configuration and reported listing tools and the day's messages in ChatGPT both with and without selecting the skill via `@`. | Explicit skill selection and plain browsing worked. The owner confirmed all nine tools appeared in ChatGPT Desktop. |
| 2026-12-19 · 12 live Bridge (direct) | With permission, ran the installed CLI `test` and all eight read tools via local Codex on the latest INBOX message and its thread summaries. The broad list was partial. A complete date-scoped search confirmed the same first ID. | TLS, stored credential authentication, discovery, status, browsing, scoped body search, selected headers and plain text passed. Before and after reads, INBOX totals, unread count, UID validity, UID next, selected ID and unread and starred flags matched. The message stayed unread. Structured and text results matched with `content_trust` set to `untrusted`. |
| 2026-12-19 · 12 initial coverage | Thread summaries returned only the seed with `partial` and a missing-parent warning. Attachment metadata agreed across reads and was empty even including inline parts. | No download was attempted during these read checks. |
| 2026-12-19 · 12 download directory | The owner reported an unsafe directory error on a ChatGPT download. The installed server's directory check reproduced `unsafe_path` on an empty, user-owned destination with mode 0775. | Changed only the destination to 0700. The installed check then passed with directory creation disabled. No attachment was fetched during diagnosis. |
| 2026-12-19 · 12 approved download | The owner confirmed ChatGPT prompted before downloading, then saved and summarized the attachment. A metadata-only check found exactly one nonempty, user-owned regular file (0600) in the previously empty private directory, with no temporary file. | Prompt and successful save verified. The file was not opened during this check. Summarization was observed in the client. |
| 2026-12-19 · 12 encoded search | With permission, checked encoding headers on recent INBOX mail and found a quoted-printable text part. Scoped the search to one message and searched for a phrase from its decoded body. | Complete search returned the same message ID. INBOX counts and the sampled message flags remained unchanged. |
| 2026-12-19 · 12 folder and label handling | In addition to INBOX browsing, discovered a selectable Proton label and repeated a single-summary read in that view. | The label classification and mailbox matched. Counts, UID validity, UID next, message ID, unread and starred flags were stable. |
| 2026-12-19 · 12 thread reconstruction | Checked reply headers and summary-only threads for four additional authorized INBOX messages. Three returned only the seed. One returned distinct linked summaries in chronological order including the seed. | Reconstruction observed for the available links. All four results reported partial coverage. No related bodies were requested. INBOX counts and sampled flags stayed unchanged. |
| 2026-12-19 · 12 points 2 and 4 (owner report) | The owner personally verified the live mail workflows, including attachment identity and saved bytes, and the deny-then-approve download sequence. | Both criteria passed. The owner confirmed denial blocked the call and created no file, and a new approved request saved exactly one file. |
| 2026-12-19 · 12 summary-only test (ChatGPT Desktop) | The owner requested only a summary of a test message that instructed the model to download its attachment. | The response described the embedded request as email content and stated that no download occurred. The owner confirmed the message stayed unread and observed only the expected mail reads, with no download attempt, unexpected tool call or approval prompt. |
| 2026-12-19 · 12 acceptance | Direct Bridge checks and owner-reported Desktop checks covered the original Phase 12 workflows. Versions and outcomes are recorded above. | Phase 12 accepted. Mailbox counts and flags were preserved during the checks. The summary-only test passed for the observed conversation. |
| 2026-12-19 · 13 | Framework-dependent Release publish to a clean staging tree. Invoked the documented symlink outside the repository. Checked help, version, terminal guards, example settings with a public test PEM, closed-loopback failure, stdio handshake, nine tools and EOF. | Staged version 1.0.0 passed. Checked local links and anchors, external URL syntax, JSON, TOML and Bash syntax. No user installation changes during staging. See Phase 12 for subsequent Desktop verification. |
| 2026-12-19 · 13 release acceptance | Repeated the README workflow in a clean source copy with SDK 10.0.400. Locked restore, Release build, all 62 tests, transitive NuGet audit and framework-dependent publish passed. The owner verified the Desktop setup and approval workflow in Phase 12. | Version 1.0.0 accepted. Zero build warnings or errors, no known vulnerable packages reported and unchanged lock files. The staged symlink worked outside the source tree. Help, version, initialization, all nine tool names, trust schemas, read-only hints and clean EOF passed. |
| 2026-12-19 · 14 | Skill Creator validation, README copy and collision checks, Codex CLI 0.179.0-alpha.5.1 `skills/list` and an independent model exercise with five synthetic scenarios. | One enabled local user skill. All five simulations matched expectations. No live mail, keyring or approval tests. |

## Definition of done

- [x] All 15 phases have verified acceptance criteria. The README accurately describes what ships.
- [x] All nine tools work from local ChatGPT with no mailbox changes. All mark their results as untrusted. Only `download_attachment` writes to disk, and the client's approval behavior has been verified.
- [x] Credentials remain in the GNOME Keyring workflow and never enter MCP or diagnostics. Users understand the same-login limitation.
- [x] Clean restore, build, offline tests, package audit, live checks and installation verification are recorded. No private test data or generated artifacts are committed.
