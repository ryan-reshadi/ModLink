# Managing a pack with ModLink

The same portable Windows application has two roles. The publisher prepares releases from an editable launcher profile. Players apply them to a profile they choose. Each person keeps their launcher and Minecraft account.

## What lives where

| Location | Contents | Who needs it |
| --- | --- | --- |
| ModLink code repository | App source, tests, build script and documentation | App maintainers |
| Publisher’s Minecraft profile | Working mods, scripts and configurations | The pack creator |
| Local release folder or separate public GitHub repository per pack | Signed `pack.json`, selected bundled assets, version and mod references | Players |
| `%LOCALAPPDATA%\ModLink` | Selected profiles, trusted publisher keys, release selections and protected publisher credentials | Only that Windows user |

A code push updates the application source. A **pack release** changes the files that players can review and install. A **signed app release** updates the program itself. All three have separate workflows.

## First release

![Selecting files in Publish](images/selection.png)

1. Work in an editable profile in CurseForge, Prism Launcher or Modrinth. Close Minecraft and finish any script compilation before scanning. Close Modrinth while reading its local database.
2. In **Publish → Add profile**, select the game folder. Check the profile name, game version and exact loader version. Use **Scan profile**.
3. Choose a permanent pack ID, for example `game-night`. Use a different editable source profile and ID for each independent pack. Enter a publisher name that friends will recognize.
4. The left checkbox puts an item in the release. The right **Bundle** checkbox includes a copy of its contents. Active mods are suggested automatically. Keep third-party JARs unbundled unless their permissions allow redistribution.
5. To select a group, enter a precise prefix such as `kubejs/server_scripts/`, inspect the filtered list, then click **Select visible**. Repeat for shared assets, data and separate configuration files. Clear the filter before final review. Check scripts and configs for credentials, server details, local paths and personal settings. A filename check cannot establish that sharing a file is safe.
6. **Match on Modrinth** is optional. It sends the selected unbundled mod hashes to Modrinth to look up exact downloadable matches. Other mods can use the launcher's import references, existing installations or manual files.
7. Click **Review release**. Check the additions, removals, unbundled files and script changes. For a private first trial, choose **Save local release** outside the profile. Zip the entire resulting folder and send it through a private channel. Players extract it before opening `pack.json`. The publisher fingerprint should be verified through a trusted channel.
8. For a stable online invite, use a dedicated pack repository and follow [GitHub setup](GITHUB.md). **Publish publicly** makes the pack contents and metadata visible to everyone. Public GitHub invites work without a GitHub account on the player side. Do not upload private packs or restricted mod files.

## First install for friends

**Already have the pack?** Add your existing editable game folder in **Play / Update**. Browse to the extracted `pack.json` or paste the public invite, then click **Check for updates**. Check the paths and fingerprint. Approving **Adopt** lets future releases replace or remove that exact file. Extra personal mods remain and may conflict with a different version of the same mod.

**Starting fresh with CurseForge?** Preview the invite first. With another profile selected, use **Add profile → Enter an invite**. Where available, choose **Save CurseForge ZIP**. This optional ZIP lists verified project and file IDs. Import it once in CurseForge to create a new profile. Before pressing Play, select that profile in ModLink, check the same invite and complete **Install and link**. The ZIP omits configs and scripts. ModLink supplies those and verifies the installed JARs. See [CurseForge’s import instructions](https://support.curseforge.com/support/solutions/articles/9000197912).

**Starting fresh with another launcher?** Create an empty editable profile matching the Minecraft version, loader and loader version in the preview. Select its folder in ModLink and check the invite. The launcher still installs Minecraft and the loader. If a mod requires a manual download, use the official page when available. **Locate files…** can match several downloaded originals at once.

## Every subsequent release

1. Edit and test the same source profile. Finish all writes, return to **Publish**, then scan again. Existing selections carry forward. Use **Show only new files since the last release** when available. Review new mods and explicitly select new shared config, script or data files. Reconfirm permission before bundling JAR or ZIP files.
2. Review changes and add short release notes. Use the same pack ID and publisher key. The app advances the number after each successful export, including local exports.
3. Publish to the same GitHub repository, or send a fresh local folder. Public players keep the same invite. Local players browse to each new `pack.json`.
4. Players close Minecraft, select their profile, then use **Check for updates → Apply update**. A repeat check should show **All files match**. Open the launcher to play. There is no background polling or automatic installation for other packs.
5. For a mistake, restore the desired files in the source and publish a **higher** version. The updater rejects older versions and replacement of a previously accepted version.

## Troubleshooting

| Symptom | Next action |
| --- | --- |
| File conflict | Back up the affected file. Compare it with the expected version. Resolve it in the launcher or move the conflicting file outside the instance, then check again. |
| Missing managed file | Check the same release again to repair that file. |
| Interrupted update | Close the game and choose **Recover interrupted update**. Keep temporary files until recovery completes. |
| Publisher key changed | Pause and confirm the identity with the creator. Check whether they switched Windows accounts or lost their key. |
| Locked profile or incompatible loader | Select a compatible editable profile. The app leaves launcher locks and loader installations alone. |
| Unwanted subscription | Use **Unlink**. It forgets the link and pinned key while preserving the installed files. |
| CraftedCore already fails on startup | ModLink excludes its cache from releases. It leaves existing cache problems for separate diagnosis. |

## Maintaining the application

Keep the original Windows account and its protected publisher key. Copying the executable to a new computer does not migrate the publisher identity. Avoid deleting the local data directory during an upgrade.

From the project root, run `.\build.ps1 -Test -Package` for a development build with app updates disabled. Use `-Official` only to build a client that follows the official ModLink releases. Keep the test runner, signing keys, local reports, account data and live profile folders private.

### Keeping the app download link working

1. Bump the three versions in `src/AssemblyInfo.cs` together. For example, use `0.3.1.0` for the assembly and file versions and `0.3.1` for the product version. The visible label follows the assembly version.
2. On the original Windows release account and machine, run `.\build.ps1 -SignUpdate` from the source you plan to tag. It builds, tests, packages, signs the version and both file hashes, then verifies the signed download locally. Publish only if all steps succeed. Preserve the exact ZIP bytes.
3. Create a draft in the **ModLink** repository at the tested commit. Use the exact corresponding tag, e.g. `v0.3.1`. Upload both `out\ModLink-portable.zip` and `out\ModLink-update.json` as separate assets. Keep the ZIP filename unchanged for the [permanent download](https://github.com/ryan-reshadi/ModLink/releases/latest/download/ModLink-portable.zip). Keep the signature file outside the ZIP.
4. Publish as **Latest**. GitHub excludes prereleases from the [latest release link](https://docs.github.com/en/repositories/releasing-projects-on-github/linking-to-releases). Run `.\out\Tests.exe --verify-published-update` to fetch the public assets anonymously and verify them against your build. If a fix is needed, publish a higher version.

### App signing and recovery

Only the release maintainer needs the Windows user key `ModLink.AppUpdates.v1`. It lives in the Windows software key store and is non-exportable. The repository contains its public verification key in `src/UpdateKey.txt`. The GitHub App and pack signing keys cannot authorize app updates. Losing the release account or its key would require a new trusted download for players. The initialization script is for first setup only and refuses to silently replace an existing public key.

Official builds check GitHub anonymously once per launch. A newer signed version triggers a download from its specific tag. ModLink checks the archive and executable hashes and the app identity before replacing its own file. It keeps a temporary sibling backup and receipt until the new version opens successfully. If Windows blocks a replacement, close other copies, check the folder permissions and retry from **Settings**. To recover manually, extract the latest official ZIP into a fresh writable folder. Keep the local app data and update the shortcut path if needed.

### Testing a profile locally

An optional offline rehearsal can exercise an editable launcher profile without changing it. Supply the exact path and the optional relative shared file or folder names to include. Without shared paths, only suggested active mods are considered. Choose paths that exist in that profile.

```powershell
.\build.ps1 -RehearseProfile 'D:\Minecraft\Instances\Example' -SharedPaths 'kubejs','defaultconfigs'
```

The runner takes a verified temporary snapshot, signs two local test releases, supplies external mods from the snapshot and applies both to a disposable profile. It checks final hashes, repeat updates and protected files. The report and optional reference ZIP stay under `out\rehearsal`. The test key and profiles are removed. A live launcher import, real service authorization, gameplay and distribution permissions require separate verification.

For each code change, inspect `git status -sb`, stage only the intended source paths, review `git diff --cached` and `git diff --cached --check`, then commit and push after tests pass. Never commit a real profile, test output, signing key or pack export. See the [polish backlog](../polishing.md) for independent UI and documentation work.
