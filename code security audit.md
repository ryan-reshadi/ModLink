# ModLink security audit

## Summary

This audit reviewed the ModLink source, build script, docs and tests published in `bd88684` (the same file tree as the original local commit `a30b1ae`). No critical, high or medium security problems were found. The app already validates pack paths, rejects links and traversal, verifies every download by size and SHA-256, signs and verifies manifests, pins publisher identity, protects the publisher key and GitHub session with Windows DPAPI (`CurrentUser`), keeps tokens out of logs, errors and the UI, and limits network requests to an explicit host list with bounded downloads and redirects.

One low-severity hardening fix was made: all links opened through the Windows shell now pass a central https-only check. Four low-severity or informational items are documented as recommendations because changing them would alter user-visible text or the accepted manifest URL format.

For current test counts and the subsequent live GitHub checks, see [Preview verification](PLAN.md#preview-verification). The first live sign-in exposed a missing .NET target declaration. Commit `76f222c` fixed it and added regression checks.

## Findings

| ID | Severity | Title | Status |
| --- | --- | --- | --- |
| S-1 | Low | Unvalidated URL passed to the Windows shell in `Desktop.OpenUrl` | Fixed |
| S-2 | Low | Raw exception messages shown in status bar and startup dialog can include local paths | Recommended |
| S-3 | Low | Manual pack links accept any path on `modrinth.com` (and broad `curseforge.com/minecraft/` paths) | Recommended |
| S-4 | Low | Public GitHub App client ID and slug are compiled into the app and build script | Informational |
| S-5 | Low | Local preferences file stores profile paths and invites in plaintext | Informational |

## S-1 — Unvalidated URL passed to the Windows shell

- **Location:** `src/Desktop.cs:360-364` (`OpenUrl`), `src/Policy.cs:84-90` (`ValidWebUrl`, added), `tests/CoreTests.cs` (new checks).
- **Risk:** `Process.Start` with `UseShellExecute = true` can launch local files, registered protocol handlers or non-web schemes if a caller passes manifest-controlled or otherwise untrusted text. Today every caller already validates its URL or uses a fixed `https://github.com` address, so no exploit path was found. A single central guard prevents a future caller from reintroducing the risk.
- **Evidence:** Before the fix, `OpenUrl` was `Process.Start(new ProcessStartInfo(url){UseShellExecute=true})` with no check of the scheme, user info, port or control characters. Callers are `src/PlayerPage.cs` (validates with `Policy.ValidUrl("manual", url)`), and `src/PublishPage.cs` (slug validated before building the URL, and the fixed device-flow URL).
- **Fix made:** Added `Policy.ValidWebUrl`. It requires an absolute `https` URL, default port, no user info, no control characters, no backslash and a maximum length of 2048. `OpenUrl` now throws `InvalidDataException("Only https web links can be opened.")` for anything else. All current calls use https, so behavior is unchanged.
- **How to verify:** Run `.\build.ps1 -Test -Package`. The new `CoreTests` checks accept `https://github.com/...`, `https://www.curseforge.com/minecraft/...` and `https://modrinth.com/...`, and reject `file:`, `http:`, `javascript:`, user-info URLs, backslash URLs, newline URLs, empty and null values.

## S-2 — Raw exception messages can leak local paths

- **Location:** `src/Desktop.cs:113` (startup `MessageBox.Show`), `src/Desktop.cs:189` and `src/Desktop.cs:202` (`Status(e.GetBaseException().Message, true)`).
- **Risk:** File and directory errors from .NET include the full local path (for example `UnauthorizedAccessException`, `IOException`). A user who shares a screenshot or error text could disclose their Windows user name and folder layout. This is local-only information disclosure, not remote access.
- **Evidence:** Exceptions are shown without mapping; for example `Policy.RejectLinks` and `File`/`Directory` calls throw messages containing local paths. Network and OAuth errors are already sanitized (`GitHub.HttpFailure` and `GitHub.Decode` return fixed messages without tokens or response bodies).
- **Fix recommended:** Map known exceptions to short fixed messages in the UI layer (keep details in a local debug log if needed). This changes visible error text, so it needs a product decision and was not changed here.
- **How to verify:** Trigger a missing or unreadable profile folder and confirm the status bar shows a short message without the full path.

## S-3 — Manual pack links accept broad paths on trusted domains

- **Location:** `src/Policy.cs:91-100` (`ValidUrl`), used by `Selection`, `PlayerPage.ReviewInvite` ("Open selected page") and `Publisher.Prepare`.
- **Risk:** A signed manifest can store a `manual` URL like `https://modrinth.com/<any path>` or `https://www.curseforge.com/minecraft/<any path>`. The player must click "Open selected page", the browser opens, and the link is limited to `https` on those domains with no query, fragment or user info. A malicious publisher could use this to send a player to an unexpected page on that domain (limited phishing surface), but cannot open arbitrary hosts or local content.
- **Evidence:** `ValidUrl` returns true for `source == "manual"` when `u.Host == "modrinth.com"` (any path), or `u.Host == "www.curseforge.com"` with `AbsolutePath` starting `/minecraft/`. Modrinth CDN URLs are correctly restricted to `cdn.modrinth.com/data/`.
- **Fix recommended:** Restrict manual links to expected page shapes such as `https://modrinth.com/mod/<slug>` / `/project/<slug>` and `https://www.curseforge.com/minecraft/mc-mods/<slug>/files/<id>`. This would reject existing manifests that use other paths, so it changes the public manifest format and was not changed here.
- **How to verify:** Build a test manifest with `https://modrinth.com/some/other/page` and confirm current validation accepts it; after any future change, confirm it is rejected while current valid links still pass.

## S-4 — Public GitHub App client ID and slug are compiled in

- **Location:** `build.ps1:48-49`; embedded resources `ModLink.client` / `ModLink.slug`.
- **Risk:** These are public OAuth device-flow identifiers, not secrets. Anyone can read them from the binary and start a device-flow sign-in that shows the ModLink app name; this is normal for a public GitHub App client. There is no client secret, private key or token in the repository or executable. Build arguments are validated to reject anything that looks like a secret (`build.ps1:50-53`).
- **Evidence:** Default values are assigned in `build.ps1` (`<public client ID redacted>` and app slug `<redacted>`); `docs/GITHUB.md` states they are public and tells maintainers to keep secrets out of the repository. The Git history scan found only synthetic test credentials (`SYNTHETIC_USER_TOKEN`, `SYNTHETIC_REFRESH_TOKEN`) in `tests/GitHubTests.cs`, no real tokens, keys or account values.
- **Fix recommended:** None required. Monitor the GitHub App installation and rate-limit activity, and rebuild with new values if abuse occurs.
- **How to verify:** Inspect `git ls-files` and the built binary strings; confirm no secret pattern is present. Re-run the history scan for `ghp_`, `github_pat_`, `PRIVATE KEY` and `client_secret`.

## S-5 — Local preferences file is plaintext

- **Location:** `src/Desktop.cs:131-132` (`preferences.json`), `src/Contract`/`Files` JSON read/write.
- **Risk:** `preferences.json` contains selected profile roots, launcher names, the last invite, and the local GitHub client ID / app slug. It does not contain tokens, the publisher private key or the GitHub session (those are DPAPI-protected in `publisher.dpapi` and `github-session.bin`). A local reader can learn folder paths and pack invites, but this is already visible in the profile folders and release links.
- **Evidence:** `preferences.json` is written with `Json.Write` without encryption; `Signing.cs:34,40` and `GitHub.cs:52,80` use `ProtectedData.Protect/Unprotect` with `DataProtectionScope.CurrentUser`.
- **Fix recommended:** No change needed for the current preview; the docs already tell users to keep `%LOCALAPPDATA%\ModLink` private. If local profile paths need protection later, encrypt the whole preferences file with DPAPI.
- **How to verify:** Inspect `preferences.json` after linking a profile; confirm it has no token or key fields.

## Checked and found clean

- **Secrets:** No real tokens, keys, client secrets or account values in the working tree or Git history. `out/` and test artifacts are ignored by `.gitignore`.
- **Key and session storage:** Publisher private key (`publisher.dpapi`) and GitHub session (`github-session.bin`) use Windows DPAPI `CurrentUser` with app-specific entropy; files are written with `FileShare.None`/atomic replace and are validated against reparse points. Sign-out deletes the session file.
- **Token handling:** Bearer tokens are sent only to `api.github.com` / `uploads.github.com` over https; redirects are disabled in the HTTP handler; public downloads and OAuth requests never carry the bearer token. Tokens are not logged, shown in the UI or returned in error messages.
- **Path handling:** `Policy.Allowed` enforces an allow-list of pack roots/extensions, rejects traversal, absolute paths, drive/device names, control and format characters, case collisions, hidden files, launcher metadata and local config patterns. `Policy.Destination` confines resolved paths to the profile root and rejects reparse points in the target and all ancestors. Sync uses numbered staging slots, validates the transaction GUID, and re-resolves paths during recovery.
- **Download integrity:** Every download is bounded by declared size, compared to the signed SHA-256, and rejected on size/hash mismatch; partial files are deleted. Redirects are limited to five hops and re-checked against the allowed host list (`github.com`, `release-assets.githubusercontent.com`, `objects.githubusercontent.com` for releases; `cdn.modrinth.com/data/` for Modrinth). Compressed asset blocks verify the block hash, each member hash and trailing data.
- **Manifest and signature:** RSA-3072/SHA-256 signatures over exact manifest bytes; key size, format and signature are validated before the manifest is parsed; `Policy.Validate` enforces limits (4 MiB manifest, 512 MiB file, 4 GiB pack, 8,000 files) and URL/source rules; publisher fingerprint, pack ID and version continuity are pinned on the player side; rollback and replacement of installed versions are refused.
- **GitHub API responses:** Responses are deserialized into fixed data contracts with bounded size; repository identity, description marker, public/writable state, draft/tag, upload receipts and upload host are validated before use. Upload endpoints and redirect hosts are constrained.
- **Modrinth and launcher metadata:** Modrinth receives only SHA-512 hashes; response URLs must be `https://cdn.modrinth.com/data/...` and must match the requested hash. Launcher metadata (JSON and SQLite) is read with size/depth limits, SQL parameters are bound, SQLite is loaded from System32, and URL hints are trusted only after the local file hash matches.
- **External launches:** Launcher executables are fixed relative paths under trusted local/Program Files locations; no executable or arguments come from a pack. Prism instance IDs are character-restricted and quoted. `OpenUrl` now has a central https guard.
- **TLS:** No custom certificate validation callback; `ServicePointManager.SecurityProtocol = SystemDefault` uses OS defaults. Certificate pinning is not implemented (standard for this design; not required for GitHub/Modrinth public endpoints).
- **Deserialization and injection:** Only fixed-type `DataContractJsonSerializer` and bounded `JavaScriptSerializer` parsing of plain objects are used. No `BinaryFormatter`, type-name deserialization or dynamic code loading. No SQL injection, command injection or zip-slip path found (CurseForge ZIP creation contains only fixed entries; asset blocks store bytes only).
- **Dependencies:** No NuGet packages or bundled third-party libraries. Only .NET Framework 4.8 assemblies supplied by Windows and `winsqlite3.dll` loaded with `DefaultDllImportSearchPaths(System32)` are used, so no known package CVEs apply to the project itself.
- **Build script:** Build arguments validate the GitHub client ID and slug format and reject secrets; archive verification confirms the ZIP contains only the built executable with a matching SHA-256; temporary environment changes are restored.

## Could not check

- Live GitHub App behavior with a real account, real installation permissions, device-flow codes, token refresh and real release uploads (tests use a scripted HTTP handler).
- Live GitHub CDN redirect chains and TLS configuration on the current Windows machine.
- Authenticity and behavior of the three documentation screenshots under `docs/images` beyond their documented synthetic origin.
- Windows-specific access-control behavior of DPAPI across different Windows accounts and machines, and behavior under a compromised local user account (same-user malware can read DPAPI `CurrentUser` data).
- Real third-party mod files and live launcher imports; no untrusted external binaries were run during this audit.
