# Managing a pack with ModLink

The same [Windows app](PLAYER.md#install-modlink-for-windows) has two roles. The publisher prepares releases from an editable launcher profile. Players apply them to a profile they choose. Each person keeps their launcher and Minecraft account.

## What lives where

| Location | Contents | Who needs it |
| --- | --- | --- |
| ModLink code repository | App source, tests, build script and documentation | App maintainers |
| Publisher’s Minecraft profile | Working mods, scripts and configurations | The pack creator |
| Local release folder or separate public GitHub repository per pack | Signed `pack.json`, selected bundled assets, version and mod references | Players |
| `%LOCALAPPDATA%\Programs\ModLink` | Installed app and uninstaller | Windows users who run setup |
| `%LOCALAPPDATA%\ModLink` | Selected profiles, trusted publisher keys, release selections and protected publisher credentials | Only that Windows user |

A code push updates the application source. A **pack release** changes the files that players can review and install. A **signed app release** updates the program itself. All three have separate workflows.

## First release

![Selecting files in Publish](images/selection.png)

1. Work in an editable profile in CurseForge, Prism Launcher or Modrinth. Close Minecraft and finish any script compilation before scanning. Close Modrinth while reading its local database.
2. In **Publish → Add profile**, select the game folder. Check the profile name, game version and exact loader version. Use **Scan profile**.
3. Choose a permanent pack ID, for example `game-night`. Use a different editable source profile and ID for each independent pack. Enter a publisher name that friends will recognize.
4. The left checkbox puts an item in the release. The right **Bundle** checkbox includes a copy of its contents. Active mods are suggested automatically. Keep third-party JARs unbundled unless their permissions allow redistribution.
5. To select a group, enter a precise prefix such as `kubejs/server_scripts/`, inspect the filtered list, then click **Select visible**. Repeat for shared assets, data and separate configuration files. Clear the filter before final review. Check scripts and configs for credentials, server details, local paths and personal settings. A filename check cannot establish that sharing a file is safe.
6. Choose whether to [look up exact matches](#how-modlink-chooses-a-source). Automatic lookup for eligible CurseForge mods starts enabled. Clear **Find exact Modrinth downloads on review** to keep all hashes local during review.
7. Click **Review release**. Check the additions, removals, download sources, manual files and script changes. For a private first trial, choose **Save local release** outside the profile. Zip the entire resulting folder and send it through a private channel. Players extract it before opening `pack.json`. The publisher fingerprint should be verified through a trusted channel.
8. For a stable online invite, use a dedicated pack repository and follow [GitHub setup](GITHUB.md). **Publish publicly** makes the pack contents and metadata visible to everyone. Public GitHub invites work without a GitHub account on the player side. Do not upload private packs or restricted mod files.

## How ModLink chooses a source

ModLink checks the selected files when you review a release. Existing players reuse exact matches from their profile, so a file counted as manual on the publisher side may already be ready for a player.

- **Bundle** includes the installed JAR in the release. Your custom mod rules and [exact JAR approvals](#approve-an-exact-jar-for-redistribution) can select this automatically.
- **Modrinth** supplies exact downloads for unbundled mods. ModLink can reuse a verified link from an unchanged file in the previous release. By default, **Review release** looks up selected, unbundled JARs that have verified public CurseForge references and still need a download link. The request sends SHA-512 hashes to Modrinth. JAR contents and local paths stay on your computer.
- **Match on Modrinth** lets you explicitly check all selected unbundled mods, including those outside the automatic lookup. Review the selection before confirming the request, especially if it includes private mods.
- **CurseForge** can install mods by project and file ID. A mod with both sources counts under Modrinth in the publisher review and under CurseForge in the first-install preview. Each screen counts it once. An existing profile uses the Modrinth download when available. For missing mods with only CurseForge IDs, players can use a [temporary CurseForge import](PLAYER.md#restricted-or-manual-mods).
- **Manual files** still require an exact original when no other method can supply it. ModLink offers the author’s page when available.

If the automatic lookup times out or encounters a network error, ModLink keeps the original sources and shows a warning. Use **Edit selection → Review release** to retry. Players receive new sources when you publish a new pack release. Updating the ModLink app alone leaves previously signed releases unchanged.

## Approve an exact JAR for redistribution

Use this option only after you verify permission to redistribute the specific build and check the license requirements. ModLink checks the file contents against your approval. It cannot determine permission from a mod name or license label.

1. Find the source profile’s record under `%LOCALAPPDATA%\ModLink\published` after an export. The JSON filename without `.json` is the profile key. Create `%LOCALAPPDATA%\ModLink\publish-rules\<profile-key>\approved-bundles\` if needed. This folder works on its own without `rules.json` or a helper mod.
2. Get the lowercase SHA-256 of the installed JAR. For example, in PowerShell run `(Get-FileHash -LiteralPath 'D:\Minecraft\Instances\Example\mods\example.jar' -Algorithm SHA256).Hash.ToLowerInvariant()`.
3. Save the full verified license text, including required notices, as `<sha256>.txt` in `approved-bundles`. Use plain UTF-8 text up to 64 KiB. The text goes to players, so leave out private notes.
4. Scan again. **Bundle** starts checked for that exact JAR. Clear it to use another source or deselect the mod to omit it. Review the JAR and generated `config/modlink/licenses/<sha256>.txt` together before exporting. ModLink adds the JAR filename above the license in the release copy.

A different build needs a new approval even if the filename stays the same. If either file changes during review, rescan. A license installed in a game profile never grants approval to publish that JAR.

## Profiles with local publishing rules

On a configured source profile, **Scan profile** shows a notice and locks the required entries. The helper and the filtered script are always bundled, including after **Clear visible**. Their dependency stays selected and can still use a launcher download. The confirmation on **Review release** applies to both local and public exports.

The publisher reads `rules.json` and `helper.jar` from `%LOCALAPPDATA%\ModLink\publish-rules\<profile key>\`. The directory name matches the profile’s file in `published` without the extension. Back up these files privately with your publishing setup. The signed manifest contains only the release copies and their hashes.

Set `"AutoIncludeKubeJsScripts": true` in an existing profile's rules to select and bundle new `.js` files anywhere under `kubejs/client_scripts/`, `kubejs/server_scripts/` and `kubejs/startup_scripts/`. If you use TypeScript, compile it before scanning. Only the generated scripts in those game folders are eligible. Use **Show only new files since the last release** to inspect additions. Uncheck a script to leave it out. ModLink remembers that choice after a successful release. Configs, data and assets still need separate selection.

ModLink filters the configured private blocks from the release copy. It checks selected scripts for configured private phrases before showing the review and again before exporting. If a match remains, ModLink names the file and stops. Deselect that file or remove the private content and rescan. Review new commands for anything private the existing rules don't cover.

For your own mods, the profile rules can also turn on **Bundle** automatically. The selection page counts these mods and the review lists their filenames. Clear the left checkbox to leave a mod out. The publisher always uses the copy installed in `mods`. Three optional settings identify custom JARs.

- `CustomBuildRoot` names a single directory in the instance, such as `projects`. Use a folder you control. For mods without a launcher source, ModLink checks for an identical filename and SHA-256 under `projects/<project>/build/libs/`. A new version qualifies when you install the matching build. ModLink remembers the deployed build’s hash across releases so rebuilding the project alone leaves the published selection intact.
- `ApprovedJarHashes` lists SHA-256 digests for exact custom builds you already approved.
- `OwnedCurseForgeProjects` lists numeric IDs of projects you own. ModLink checks the installed file against the launcher's file hashes before using the project ID.

Other JARs follow the [source selection rules](#how-modlink-chooses-a-source). A filename alone never authorizes a copy. A change to a matched file between scan and review requires another scan.

The rules identify whole blocks of script lines by their contents, so editing other lines can move the blocks safely. ModLink stops if a reviewed block changes or repeats, or the helper or its dependency changes. Inspect the affected files before updating the local rules.

## First install for friends

**Already have the pack?** Add your existing editable game folder in **Play / Update**. Browse to the extracted `pack.json` or paste the public invite, then click **Check for updates**. Check the paths and fingerprint. Approving **Adopt** lets future releases replace or remove that exact file. **Install and link** and **Apply update** [fetch eligible CurseForge mods automatically](PLAYER.md#restricted-or-manual-mods). Extra personal mods remain and may conflict with a different version of the same mod.

**Starting fresh with CurseForge?** Preview the invite first. With another profile selected, use **Add profile → Enter an invite**. Where available, choose **Save CurseForge ZIP**. This optional ZIP lists verified project and file IDs. Import it once in CurseForge to create a new profile. Before pressing Play, select that profile in ModLink, check the same invite and complete **Install and link**. The ZIP omits configs and scripts. ModLink supplies those and verifies the installed JARs. See [CurseForge’s import instructions](https://support.curseforge.com/support/solutions/articles/9000197912).

**Starting fresh with another launcher?** Create an empty editable profile matching the Minecraft version, loader and loader version in the preview. Select its folder in ModLink and check the invite. The launcher still installs Minecraft and the loader. If a mod requires a manual download, use the official page when available. **Locate files…** can match several downloaded originals at once.

## Every subsequent release

1. Edit and test the same source profile. Finish all writes, return to **Publish**, then scan again. Existing selections carry forward. Use **Show only new files since the last release** when available. Review new mods and scripts. Select any new shared files outside your automatic rules and recheck **Bundle** for manually bundled JAR or ZIP files.
2. Review changes and add short release notes. Use the same pack ID and publisher key. The app advances the number after each successful export, including local exports.
3. Publish to the same GitHub repository, or send a fresh local folder. Public players keep the same invite. Local players browse to each new `pack.json`.
4. Players close Minecraft, select their profile, then use **Check for updates → Apply update**. A repeat check should show **All files match**. Open the launcher to play. There is no background polling or automatic installation for other packs.
5. For a mistake, restore the desired files in the source and publish a **higher** version. The updater rejects older versions and replacement of a previously accepted version.

## Troubleshooting

| Symptom | Next action |
| --- | --- |
| File conflict | Select **Overwrite conflicts…** to [review replacements and back up the originals](PLAYER.md#keep-an-existing-profile-with-conflicts). Duplicate mods and edited files marked for removal need manual review. |
| Missing managed file | Check the same release again to repair that file. |
| Interrupted update | Close the game and choose **Recover interrupted update**. Keep temporary files until recovery completes. |
| Publisher key changed | Pause and confirm the identity with the creator. Check whether they switched Windows accounts or lost their key. |
| Locked profile or incompatible loader | Select a compatible editable profile. The app leaves launcher locks and loader installations alone. |
| Unwanted subscription | Use **Unlink**. It forgets the link and pinned key while preserving the installed files. |
| CraftedCore already fails on startup | ModLink excludes its cache from releases. It leaves existing cache problems for separate diagnosis. |

## Maintaining the application

Keep the original Windows account and its protected publisher key. Copying the executable to a new computer does not migrate the publisher identity. Avoid deleting the local data directory during an upgrade.

Set up [NSIS 3.13 and the build tools](../README.md#build-and-test). From the project root, run `.\build.ps1 -Test -Package` for a development build with app updates disabled. Use `-Official` only to build a client that follows the official ModLink releases. Keep the test runner, signing keys, local reports, account data and live profile folders private.

### Publishing an app update

On the configured Windows release checkout, commit your reviewed app changes. **Before the first release with setup**, run `.\scripts\AppReleases.ps1 -Enable` on `main` to refresh the private worker so it uploads the installer. When you're ready to ship, run this from the project root on `main`.

```powershell
.\scripts\Set-AppVersion.ps1 patch
git add -- src/AssemblyInfo.cs README.md docs/PLAYER.md
git commit -m "Bump ModLink patch version"
git push origin main
```

The version command updates all three version fields and the portable ZIP links in the README and player guide. Commit all three files together. The links go directly to the tagged asset to avoid cached redirects and become available when the release is published. The command also accepts `minor`, `major` or an explicit higher version like `0.4.0`. Add `-WhatIf` to preview the change.

The checkout's pre-push hook starts a short-lived Windows worker when the outgoing version increases. It waits for Git to record a successful push and checks the exact main commit on GitHub. It exports that commit to a temporary directory, builds it, runs the tests and signs the update. It creates a draft, verifies the hashes of all three uploads and rechecks main before making the release **Latest**. It then tests the anonymous download against the build. New users get the [Windows installer](https://github.com/ryan-reshadi/ModLink/releases/latest/download/ModLink-Setup.exe). Installed and portable clients both use the update metadata and portable ZIP.

**The push can finish before the release.** Keep this machine awake and stay on the pushed main commit until the status says “Published and verified”. You can keep editing locally. Check with `.\scripts\AppReleases.ps1` or read `.git\modlink-release\last.log`. An ordinary code push, a branch or tag push, a fetch and a modpack release do not trigger an app release.

### Release machine setup and recovery

This automation runs on the original Windows release machine under the user who holds the signing key. It uses Git for Windows, Windows PowerShell 5.1, the normal build prerequisites and the Git Credential Manager account with write access to the app repository. Keep the standard origin tracking refs, reflog and HTTPS remote. Only use the hook for trusted code you have reviewed. The pushed source and tests run with the release user's permissions.

| Command | Effect |
| --- | --- |
| `.\scripts\AppReleases.ps1 -Enable` | Install or refresh this checkout's private hook and worker copies on main. Run once per checkout and after changing the release scripts. A conflicting hook is preserved. |
| `.\scripts\AppReleases.ps1 -Check` | Confirm the GitHub repository, access, main commit and current version without publishing. |
| `.\scripts\AppReleases.ps1 -Retry` | Release the current local main commit if it matches GitHub main and has a higher version. Reuse matching draft uploads. |
| `.\scripts\AppReleases.ps1 -Disable` | Stop queueing future app releases in this checkout. |

Pushes made on GitHub, on other machines, or by clients that skip Git hooks need a manual retry on the configured machine. Review and fast-forward local main first. If an upload failed, retry the same commit. An unrelated draft, changed asset, occupied tag or moved main stops publication. Inspect the [releases page](https://github.com/ryan-reshadi/ModLink/releases) before resolving conflicts. If publication succeeded but verification failed, check the public download before attempting a fix. Use a new higher version for a corrected public release.

To test the automation without publishing, run `.\tests\Set-AppVersion.Tests.ps1`, `.\tests\ReleaseApi.Tests.ps1` and `.\tests\ReleaseHook.Tests.ps1`. The last test uses disposable local Git repositories, an ephemeral key and a simulated GitHub API.

### Manual fallback

From the reviewed release commit, run `.\build.ps1 -SignUpdate`. Create a draft for the exact commit with tag `vX.Y.Z` matching the product version. Attach `out\ModLink-Setup.exe`, `out\ModLink-portable.zip` and `out\ModLink-update.json` unchanged as separate assets. Link to setup first in the release notes. Publish as **Latest** and run `.\out\Tests.exe --verify-published-update`. GitHub excludes prereleases from the [latest release link](https://docs.github.com/en/repositories/releasing-projects-on-github/linking-to-releases).

### App signing and recovery

Only the release maintainer needs the Windows user key `ModLink.AppUpdates.v1`. It lives in the Windows software key store and is non-exportable. The repository contains its public verification key in `src/UpdateKey.txt`. The GitHub App and pack signing keys cannot authorize app updates. Losing the release account or its key would require a new trusted download for players. The initialization script is for first setup only and refuses to silently replace an existing public key.

Official builds check GitHub anonymously once per launch. A newer signed version triggers a download from its specific tag. ModLink checks the archive and executable hashes and the app identity before replacing its own file. It keeps a temporary sibling backup and receipt until the new version opens successfully. If Windows blocks a replacement, close other copies, check the folder permissions and retry from **Settings**. To recover manually, run the latest setup again or extract the latest portable ZIP into a fresh writable folder. Keep the local app data and update the shortcut path if needed.

### Testing a profile locally

An optional offline rehearsal can exercise an editable launcher profile without changing it. Supply the exact path and the optional relative shared file or folder names to include. Without shared paths, only suggested active mods are considered. Choose paths that exist in that profile.

```powershell
.\build.ps1 -RehearseProfile 'D:\Minecraft\Instances\Example' -SharedPaths 'kubejs','defaultconfigs'
```

The runner takes a verified temporary snapshot, signs two local test releases, supplies external mods from the snapshot and applies both to a disposable profile. It checks final hashes, repeat updates and protected files. The report and optional reference ZIP stay under `out\rehearsal`. The test key and profiles are removed. A live launcher import, real service authorization, gameplay and distribution permissions require separate verification.

For each code change, inspect `git status -sb`, stage only the intended source paths, review `git diff --cached` and `git diff --cached --check`, then commit and push after tests pass. Never commit a real profile, test output, signing key or pack export. See the [polish backlog](../polishing.md) for independent UI and documentation work.
