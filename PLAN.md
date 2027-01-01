# ModLink build plan

ModLink is a small Windows companion for sharing Minecraft Java packs between friends. A creator publishes from an existing instance. A player chooses a compatible instance in their preferred launcher and updates it in place. Each launcher keeps its own accounts, installation and Play button.

**Preview 0.3** implements the pack publisher, pack updater and signed application updates. See the [quick start](README.md), [management guide](docs/MANAGING.md) and [GitHub setup](docs/GITHUB.md).

## Product decisions

- Ship one app with **Play** and **Publish** views. Default to a per-user Windows installer with desktop and Start menu shortcuts. Keep a portable ZIP available. Target a download under 5 MB with .NET Framework 4.8 and WPF. Run at normal user privileges. No service, startup task, global pack catalogue or scheduled downloads.
- Keep source, documentation, test profiles, build outputs and development state in this repository. Use generated profiles for tests. Never run a test against a live game or publish real data as a test.
- Keep hosting at $0 for normal friend groups. Each publisher owns a GitHub repository per pack. Build releases locally and upload them directly to GitHub Releases. Also support signing, sharing and applying a local release folder with no account or internet connection.
- Public GitHub releases are discoverable. Label the audience before upload. A short invite like `owner/pack-name` identifies the repository directly. Players need no GitHub account for public packs. Defer genuinely private hosted packs until read-only access is available. Never give players a publisher credential.
- Support existing editable CurseForge, Modrinth and Prism profiles. Keep launcher details separate from the shared file format. Allow manual folder selection for custom installations. Avoid modifying launcher databases, changing profile locks or moving game directories.

## Player workflow

1. Paste an invite or open a local `pack.json`. Show the publisher, signing key fingerprint, Minecraft version, loader, release notes and file changes before touching the profile.
2. Select an existing compatible profile. For a first install, use the optional CurseForge ZIP of exact mod references or create an empty custom profile with the matching game and loader in the launcher. Verify and populate that profile from the same signed release.
3. Match files by content. Reuse matching mods even when filenames differ. Review additions, replacements, removals, missing downloads and conflicts. Require consent before adopting an existing file. Leave unknown files alone. Offer guided manual downloads when an author restricts access.
4. Update only the selected, installed profile with Minecraft closed. Verify downloads in staging, keep a journal and temporary backups of changed files, then commit the new local record. Recover from a failed or interrupted commit. Clean temporary data and avoid retaining full copies of packs.
5. Offer launch through supported launcher commands or open the launcher for the player to press Play. Check for pack updates only on request. Repair missing managed files, flag local edits, and let players unlink without removing installed files.

## App updates

- Official builds check the latest ModLink release once when the window opens. The user can disable this in Settings. Keep checks anonymous, independent of pack credentials, and safe to skip when offline.
- Verify the signed version and hashes with the embedded app key, then request the exact release ZIP. Reject downgrades, invalid signatures, redirects to unrelated hosts and unexpected files. Only the application can update its own executable.
- Replace the executable in its current folder. Let the existing session finish and retire the matching backup after a successful launch. No scheduled task, service, forced restart or administrator access is needed.

## Publisher workflow

1. Select a launcher profile. Read version and loader metadata. Review active mods and explicitly selected shared configs, data, resources and scripts. Never upload the instance wholesale. Show the exact files and their source before publishing.
2. Use official mod references when possible. Never assume a third-party JAR may be mirrored. Allow explicit inclusion only for files the creator owns or may redistribute. Support links for restricted downloads and verify the exact bytes supplied by a player.
3. Compare the selection with the previous release. Keep choices for the next publish. Automatically sign a versioned manifest with a local publisher key. Package only approved assets. Keep personal paths, tokens, caches and key material out of releases.
4. For GitHub publishing, register one public GitHub App with device authorization enabled, repository creation and contents write permissions. Publishers authorize it on GitHub. Create or reuse their designated repository, upload to a draft and make the release visible only when complete. Keep the same invite for subsequent releases. No Git CLI, bundled API secret, custom backend or paid build service.
5. Local publishing works independently of app registration. Share the release folder intact. The recipient can move between releases signed by the same publisher for the same pack.

## Safety and interoperability

- Sign exact manifest bytes using platform cryptography. Verify file sizes and SHA-256 hashes. Pin the publisher key and pack ID on first acceptance, reject silent key changes and rollback. A signature establishes continuity with the original publisher. Only install code from people you trust.
- Constrain every path to permitted pack content. Reject traversal, absolute paths, device paths, case collisions, links and launcher metadata. Exclude `options.txt`, personal client settings, saves, screenshots, accounts, logs, generated development files, `mods/.connector` and `config/craftedcore/cache`. Never erase a player's existing cache as part of routine sync.
- Limit removal to files managed by the prior accepted release that still match its hashes. Treat other changes as conflicts. Keep a recoverable prior state through commit. Never terminate a player's game.
- Keep GitHub authorization local to the creator. Treat external manifests, links and files as untrusted. Avoid arbitrary launch commands in packs. Enforce download limits and provider rules.
- Start with matching game, loader family and loader version. Warn about locked profiles and direct the user to their launcher. Preserve their existing update source until they explicitly choose to use ModLink.

## Build order and proof

| Stage | Scope | Evidence required |
| --- | --- | --- |
| 1 | Shared contract, local build, policy, signing | Build without project dependencies from the network. Validate round trips, invalid signatures, identity changes and unsafe paths. |
| 2 | Publisher and profile adapters | Inventory synthetic profiles across launchers. Verify exclusions, manual sources and exact published assets. |
| 3 | Updater and local tracking | Install into an empty test instance, update an existing one, retry, repair and unlink. Prove keybinds, cache, unrelated mods and another profile stay untouched. Test conflicts, failed downloads and rollback. |
| 4 | GitHub provider | Exercise authorization, repository creation, release visibility, failure and anonymous download with simulated HTTP. Document configuration and distinguish live account tests. |
| 5 | Desktop integration | Build the installer and portable ZIP. Check setup, shortcuts and uninstall while preserving local data and game profiles. Test both workflows, responsive layout, keyboard access, first-run guidance, clear errors and release size. |
| 6 | Release readiness | Test sign-in with a registered GitHub App, controlled live releases and actual launcher handoffs on disposable profiles. Record remaining manual checks, provider limitations and signing status before public distribution. |

## Preview verification

The local build passed all nine suites with 790 checks, including assertions repeated for each simulated HTTP request. The cross-launcher scenario published two signed releases from a synthetic CurseForge profile, updated a Prism profile and installed the latest release directly into an unused Modrinth profile. Only two changed files were fetched for the second release. The player's settings, world, extra mod and CraftedCore cache survived. The packaging check also verified the archived executable against the build.

A separate opt-in rehearsal verified an existing launcher profile offline. The app scanned the profile read-only, signed two releases from a temporary snapshot and updated a disposable player folder. Reports, generated import ZIPs and all source content remain outside version control.

### Before public release

- [x] Sign in from the Windows app, publish a signed mod list through the publisher API to a manually created pack repository and verify the anonymous download. The test used one selected repository, 89 CurseForge references and zero bundled files.
- [x] Check all 89 IDs in the generated import ZIP. Link a disposable player profile with 88 existing mods and one exact file supplied locally. Verify a clean second check and intact player options, save and CraftedCore cache markers.
- [ ] Verify automatic repository creation, token refresh, a second live release and bundled asset delivery with an independent publisher on a disposable pack.
- [ ] Try native creation of empty profiles in each launcher, then test in-place updates, restricted downloads, offline behavior and Play on disposable installations.
- [ ] Confirm real Modrinth source matching and current launcher metadata formats. Test recovery after a process interruption on a separate Windows account.
- [x] Verify app release signatures and hashes, reject malformed updates, exercise cancel and opt-out, and replace a running disposable Windows executable while retaining its backup until exit.
- [ ] Check keyboard-only use and display scaling on another machine. Evaluate Windows Authenticode signing. The current release uses separate signatures for pack manifests and app update metadata.

## Integration references

- [GitHub App device authorization](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-user-access-token-for-a-github-app), [permissions](https://docs.github.com/en/apps/creating-github-apps/registering-a-github-app/choosing-permissions-for-a-github-app) and [releases](https://docs.github.com/en/rest/releases/releases)
- [CurseForge managed profiles](https://support.curseforge.com/support/solutions/articles/9000197148) and [distribution controls](https://support.curseforge.com/support/solutions/articles/9000207877)
- [Modrinth instance locks](https://support.modrinth.com/en/articles/8797558-unlinking-an-instance) and [Prism launch commands](https://prismlauncher.org/wiki/getting-started/command-line-interface/)
