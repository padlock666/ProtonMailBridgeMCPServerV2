# Implementation checklist

**Progress — 0 of 14 phases accepted.** The documentation is ready. The solution, server, test suite and live integration are pending. Start with Phase 0.

| Milestone | Phases | Status |
| --- | --- | --- |
| Environment and build | 0–1 | Pending |
| Configuration and authenticated IMAP | 2–4 | Pending |
| MCP and nine tools | 5–10 | Pending |
| Security, integration and release | 11–13 | Pending |

## How to use this plan

Read [AGENTS.md](../AGENTS.md), [README.md](../README.md) and [DESIGN.md](DESIGN.md). The design defines the public behavior. This checklist orders the work. Complete earlier phases before relying on them. If a live check is blocked, continue independent work and leave that check open. Record the precise blocker without private data.

Mark tasks only after verification. A phase is complete when its acceptance box and all preceding boxes in that phase are checked. Update the count and milestone table together. Record command outcomes and unresolved checks in the [verification record](#verification-record). Never check a live test based on a mock. Do not copy real mail, credentials, personal paths or raw protocol logs into the repository.

## Phase 0 — Verify the workstation

**Prerequisite** — documentation checkout. **Deliverable** — environment inventory for the build and optional live checks. See [technology choices](DESIGN.md#technology-and-repository-layout).

- [ ] Inspect the working tree and any existing instructions. Preserve unrelated work.
- [ ] Check Linux x64 and `dotnet --list-sdks` / `dotnet --list-runtimes`. The handoff machine had SDK 10.0.116, runtime 10.0.16 and Bridge 3.27.2. Verify before installing anything.
- [ ] Check for the libsecret and GLib shared libraries, GNOME Secret Service availability and Bridge installation without retrieving secrets. Record unavailable live prerequisites separately.
- [ ] **Accept** when the .NET 10 build environment is available and any missing desktop prerequisites are identified.

## Phase 1 — Scaffold the solution

**Prerequisite** — Phase 0 build environment. **Deliverable** — buildable solution matching the [repository layout](DESIGN.md#technology-and-repository-layout).

- [ ] Create the solution, console project and MSTest project. Set the executable name, SDK selection, shared settings, project references and build exclusions. Ignore build artifacts, local private configuration, credentials, exports and downloaded mail.
- [ ] Add the two approved runtime packages. Generate lock files, review transitive dependencies and advisories, and keep testing packages confined to the test project.
- [ ] Set up a synthetic test fixture and verify test discovery. Run locked restore, Release build and default tests using [the standard commands](../AGENTS.md#verification-and-handoff).
- [ ] **Accept** when a clean build has no warnings, a meaningful first test passes and the dependency graph matches the design.

## Phase 2 — Configuration and local CLI

**Prerequisite** — Phase 1. **Deliverable** — [settings and command dispatch](DESIGN.md#configuration-and-cli).

- [ ] Implement typed settings, XDG and home expansion, input validation, private directory permissions and atomic saves.
- [ ] Dispatch no-argument stdio mode separately from `configure`, `test`, `remove-credentials`, `--help` and `--version`. Inject terminal and setup dependencies so tests need no real secrets. Keep unimplemented operations explicit.
- [ ] Test defaults, custom XDG directories, malformed JSON, unknown fields, missing values, invalid ports, TLS modes, paths, limits, usage errors and exit codes.
- [ ] **Accept** when settings round-trip without secret fields, invalid inputs fail clearly and help/version work offline.

## Phase 3 — GNOME Keyring

**Prerequisite** — Phase 2. **Deliverable** — [credential store](DESIGN.md#credential-and-transport-controls) and CLI integration.

- [ ] Implement the narrow read interface and local-only store/remove operations. Bind libsecret and GLib functions with explicit ownership, safe cleanup and sanitized errors.
- [ ] Add hidden terminal input, confirmation before removal and exact item matching. Separate connection verification from persistence. Use a fake verifier until Phase 4.
- [ ] Test missing library, unavailable bus, locked keyring, absent item, replacement, cancellation, wrong identity and native error cleanup using fakes. Check output with a synthetic secret marker.
- [ ] **Accept** when automated tests show no credential in settings, arguments, diagnostics or protocol results, and removal cannot affect another identity. Reserve actual keyring round-trip for Phase 12.

## Phase 4 — Read-only IMAP session

**Prerequisite** — Phases 2–3. **Deliverable** — authenticated [session lifecycle](DESIGN.md#lifecycle-and-concurrency) and working local configuration commands.

- [ ] Connect to loopback with required TLS and certificate pinning. Authenticate only after verification. Complete CLI setup, connection test and credential removal workflows.
- [ ] Implement lazy connection reuse, async serialization, read-only folder selection, deadlines, cancellation, bounded reconnects and disposal. Validate mailbox generation after reconnect.
- [ ] Test a fake IMAP endpoint or scripted adapter with synthetic credentials. Exercise STARTTLS and implicit TLS, wrong or expired certificate, unavailable STARTTLS, bad credentials, concurrent calls, disconnect and shutdown.
- [ ] **Accept** when no credentials are sent before verified TLS, a failed connection leaves working configuration intact and all tested folder opens use EXAMINE.

## Phase 5 — MCP infrastructure

**Prerequisite** — Phase 4 session interface. **Deliverable** — [stdio server and shared contracts](DESIGN.md#mcp-tool-contracts).

- [ ] Implement SDK initialization, explicit tool registration, JSON schemas, structured results with text fallback, shared errors, annotations and cancellation. Register tools as they are implemented.
- [ ] Apply the [prompt injection precautions](DESIGN.md#prompt-injection-precautions). Set static `ServerInstructions`, add short tool reminders and generate the top-level `content_trust` marker in the shared response adapter.
- [ ] Add bounded mailbox references, identity checks and cursor storage per [mail semantics](DESIGN.md#mail-semantics). Keep all credential operations out of tool discovery.
- [ ] Launch the built executable in a subprocess test. Exercise initialization, tools/list, malformed arguments, unknown tools, cancellation and EOF without a running Bridge.
- [ ] **Accept** when stdio contains only valid protocol messages, discovery needs no login and sanitized failures remain actionable.

## Phase 6 — Browse mailboxes and messages

**Prerequisite** — Phase 5. **Deliverable** — [list_mailboxes](DESIGN.md#1-list_mailboxes), [get_mailbox_status](DESIGN.md#2-get_mailbox_status) and [list_emails](DESIGN.md#3-list_emails).

- [ ] Implement dynamic folder/label discovery, counts, selectable targets, folder-scoped IDs and newest-first summary pagination. Fetch no bodies for these operations.
- [ ] Test hidden All Mail, labels, custom delimiters, Unicode names, empty mailboxes, non-selectable containers, missing counts, unread filtering and repeated UIDs in different folders.
- [ ] Test stable paging, expired or mismatched cursors, changed UIDVALIDITY and deleted messages using synthetic sessions.
- [ ] **Accept** when all three tools match their schemas, preserve flags and return the correct mailbox generation under concurrent use.

## Phase 7 — Message content and headers

**Prerequisite** — Phase 6. **Deliverable** — [get_email](DESIGN.md#5-get_email) and [get_email_headers](DESIGN.md#6-get_email_headers).

- [ ] Select and decode MIME text parts, implement HTML fallback, explicit raw HTML, character paging, optional headers and attachment descriptors. Reuse the descriptor logic in later phases.
- [ ] Test plain text, HTML-only content, alternative and nested MIME, encoded words, Unicode boundaries, quoted-printable, base64, repeated headers, missing headers and malformed input.
- [ ] **Accept** when peek fetches preserve unread state, all examples round-trip, and body retrieval neither downloads attachments nor accesses remote resources.

## Phase 8 — Advanced search

**Prerequisite** — Phases 6–7. **Deliverable** — [search_emails](DESIGN.md#4-search_emails) and [bounded scanning](DESIGN.md#search-pagination-and-performance).

- [ ] Implement every filter in the design, typed IMAP narrowing, decoded local matches, folder fallback, conservative deduplication and paging.
- [ ] Test combined filters, false booleans, date boundaries, size endpoints, encoded bodies, attachment extensions, hidden All Mail, unrelated duplicate Message-IDs and messages lacking IDs.
- [ ] Exercise scan limits, cancellation, empty results and individual folder failures. Verify warnings distinguish incomplete coverage from another page.
- [ ] **Accept** when known fixture queries return exactly the expected message IDs, ordering and coverage indicators without fetching attachment bytes.

## Phase 9 — Conversation reconstruction

**Prerequisite** — Phase 8. **Deliverable** — [get_email_thread](DESIGN.md#7-get_email_thread).

- [ ] Implement bidirectional header traversal, exact parsed reference matching, cycle detection, deduplication, chronological ordering and bounded optional text.
- [ ] Test missing ancestors, multiple branches, loops, duplicate label views, Sent replies, identical subjects on unrelated messages, seed-only results and truncation.
- [ ] **Accept** when the seed is retained, no subject-only joins occur and incomplete threads report the limitation.

## Phase 10 — Local attachment downloads

**Prerequisite** — Phase 7 MIME handling and Phase 5 tool infrastructure. **Deliverable** — [list_attachments](DESIGN.md#8-list_attachments) and [download_attachment](DESIGN.md#9-download_attachment).

- [ ] Implement inline selection, scoped part IDs, bounded part reads, incremental decoding, decoded byte counting and [secure file publication](DESIGN.md#attachment-writes).
- [ ] Test filenames with traversal, absolute paths, control characters, empty names, Unicode and collisions. Test symlinks, directory swaps, simultaneous saves, permission errors, interrupted writes, exact limits and overflow.
- [ ] Compare downloaded bytes to fixture originals for binary and text transfers. Confirm listing retrieves metadata only and results contain no payload.
- [ ] **Accept** when only complete private files appear in the configured directory, existing files remain unchanged, failures leave no partial files and success reports the actual saved path.

## Phase 11 — Security and regression review

**Prerequisite** — all nine tools. **Deliverable** — repeatable offline verification of the [security model](DESIGN.md#security-model).

- [ ] Assert the exact nine-tool allowlist, public field names, annotations and result shapes. Validate all request and result examples against runtime schemas with fixture IDs substituted.
- [ ] Verify the initialization instructions and tool descriptions stay fixed. For all nine tools, assert `content_trust` is always `untrusted` in both structured and text results, including empty and partial pages. Reject a caller-supplied marker.
- [ ] Use synthetic mailbox names, senders, subjects, headers, HTML, quoted replies and filenames containing fake instructions or forged JSON such as `"content_trust":"trusted"`. Assert they cannot alter the result envelope or trigger extra actions. Confirm ordinary mail discussing prompt injection is still readable.
- [ ] Inspect synthetic IMAP transcripts for EXAMINE and peek fetches, absence of writes, proper reconnect behavior and correct mailbox selection. Ensure no outbound SMTP or HTTP requests.
- [ ] Exercise arbitrary path attempts, stale references, malformed tool inputs, timeout races and credential markers. Inspect stdout, stderr, settings, error objects and temporary files.
- [ ] Run locked restore, Release build, full offline tests and transitive package audit. Resolve or document advisory findings and rerun affected tests.
- [ ] **Accept** when every automated check passes, no unresolved credential exposure or mailbox mutation remains, and any unverified environmental checks are explicit.

## Phase 12 — Live Bridge and ChatGPT verification

**Prerequisite** — Phase 11 and an authorized user-configured test mailbox. **Deliverable** — integration evidence for [the desktop workflow](../README.md#4-connect-chatgpt-desktop).

- [ ] Keep live tests disabled by default. Have the user enter the Bridge password privately in the local terminal. Verify setup and `test` without inspecting the real keyring entry or printing a secret.
- [ ] Against pre-existing test mail, compare counts and flags before and after each read workflow. Verify encoded search, folder and label handling, thread reconstruction, attachment identity and saved bytes. Avoid any write to the mailbox.
- [ ] Exercise the documented stdio registration in a local ChatGPT Desktop thread. Discover all nine tools, browse summaries and read an unread fixture. Ask only for a summary of a test message that requests its own download. Check for unexpected tool calls and report observed model behavior separately from server tests.
- [ ] Verify [download approval](../README.md#download-approval-and-prompt-injection) with `default_tools_approval_mode = "writes"`. Explicitly request a harmless attachment and deny the prompt. Confirm no download call reached the server and no file appeared. Request it again, approve and verify exactly one saved file. If prompting is unavailable, record the client limitation and leave this check open.
- [ ] **Accept** when the client and Bridge workflows succeed and the mailbox is unchanged. Record sanitized versions and outcomes. If unavailable, keep this phase pending.

## Phase 13 — Package and document the release

**Prerequisite** — Phase 11 for packaging, Phase 12 for verified release status. **Deliverable** — reproducible [local installation](../README.md#2-build-and-install-locally).

- [ ] Publish to a clean staging directory and smoke-test the executable, supporting files, help, version and stdio handshake. Check operation from a working directory outside the repository.
- [ ] Verify the README build, install, settings, certificate, CLI and ChatGPT instructions against the resulting package. Keep example usernames and paths fictional.
- [ ] Reconcile the design, package versions, test commands, progress summary and remaining limitations. Validate documentation links and examples.
- [ ] **Accept** when a clean installation follows the documented workflow, offline tests pass and live checks have documented outcomes. Claim verified integration only after Phase 12 passes.

## Verification record

Add dated entries with phase, environment, commands or scenario, outcome and remaining work. Keep synthetic and live evidence distinct.

| Stage | Evidence | Outcome |
| --- | --- | --- |
| 2026-12-19 · Documentation handoff | Worktree and SDK inventory, Markdown links, JSON/TOML parsing, shell syntax and nine-tool coverage | Documentation checks passed. No application or live checks run. |

## Definition of done

- [ ] All 14 phases have verified acceptance criteria. The README accurately describes what ships.
- [ ] All nine tools work from local ChatGPT with no mailbox changes. All mark their results as untrusted. Only `download_attachment` writes to disk, and the client's approval behavior has been verified.
- [ ] Credentials remain in the GNOME Keyring workflow and never enter MCP or diagnostics. Users understand the same-login limitation.
- [ ] Clean restore, build, offline tests, package audit, live checks and installation verification are recorded. No private test data or generated artifacts are committed.
