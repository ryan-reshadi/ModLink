# ModLink

**Windows preview 0.3** · Publish a Minecraft Java pack from an existing profile, then install or update it in a friend’s preferred launcher.

**[Download ModLink for Windows](https://github.com/ryan-reshadi/ModLink/releases/latest/download/ModLink-Setup.exe)** · [Portable ZIP](https://github.com/ryan-reshadi/ModLink/releases/download/v0.3.6/ModLink-portable.zip) · [Release notes and checksums](https://github.com/ryan-reshadi/ModLink/releases/latest)

Players start with the [player guide](docs/PLAYER.md). The [pack management guide](docs/MANAGING.md) covers creator and player workflows in more detail. The [build plan](PLAN.md) covers release criteria. The [GitHub setup guide](docs/GITHUB.md) explains how one app registration can serve multiple publishers.

![Play / Update with the example invite](docs/images/player.png)

## Start here

Run **ModLink-Setup.exe** once. Setup installs ModLink for your Windows account, adds a desktop icon and a Start menu shortcut, and opens the app when you select **Finish**. You can then delete the downloaded installer. Players can use public invites without signing in to GitHub.

**Portable option.** If setup is unavailable or you prefer a portable copy, choose **Extract All** on `ModLink-portable.zip` and run `ModLink.exe` from a writable folder you want to keep. To switch to the installed app, close the portable copy and run setup under the same Windows account. Your profile links and preferences carry over.

Version 0.2.0 needs a one-time manual upgrade. From 0.3.0 onward, official builds check GitHub on launch, verify signed updates and install them for the next time you open the app. **Settings** lets you turn automatic updates off or choose **Check and install**. Modpacks still update only when requested.

ModLink requires Windows with .NET Framework 4.8. The installer and app have no Windows Authenticode signature. Use a build from someone you trust. ModLink runs with normal user permissions and needs write access to the selected game folder and your local app data.

For a first trial, use disposable profiles. Automated checks cover generated CurseForge, Prism Launcher and Modrinth fixtures. A live test verified GitHub sign-in, publication of a signed mod list and anonymous download. Native launcher imports and handoffs still need validation.

## Publish a pack

1. Close Minecraft. In **Publish**, select **Add profile** and choose the game folder where you edit the pack. **Find profiles** can also search a launcher folder you pick. Confirm the version details.
2. Choose **Scan profile**. Enter a name, a stable pack ID such as `game-night`, your publisher name and optional release notes. Active mods are suggested. Select the specific shared configs, resources and scripts your friends need.
3. Use **Bundle** only for files you own or have permission to distribute. You can [approve an exact JAR and include its license](docs/MANAGING.md#approve-an-exact-jar-for-redistribution) so ModLink bundles it on later scans. Check scripts and configs for private information.
4. By default, **Review release** sends SHA-512 hashes to Modrinth for selected, unbundled mods with verified public CurseForge references and no known automatic download. Clear **Find exact Modrinth downloads on review** to opt out. **Match on Modrinth** lets you check other selected unbundled mods explicitly. Choose **Review release** and check sources, changes, removals and remaining manual files before confirming.
5. Choose **Save local release** and select a folder outside the game instance. Share the **whole resulting release folder**, including `pack.json` and all `.bin` assets. You can zip that folder for transport. Send the displayed publisher fingerprint through a trusted channel.
6. For a permanent invite instead, connect GitHub in **Settings** before preparing a release. **Publish publicly** creates or reuses a dedicated public repository on the publisher’s account. Share the resulting `owner/repository` invite. Anyone can see public releases.

Each successful export advances the release number. Use the same source profile, pack ID and Windows account for the next release. ModLink remembers prior selections and suggests new active JARs. Recheck **Bundle** each time for JARs and ZIPs outside your local approvals and publishing rules.

| File source | What a player needs |
| --- | --- |
| Bundled asset | The local release folder or the published GitHub release |
| Modrinth | An internet connection for missing files, unless an exact copy already exists |
| CurseForge import | For a new profile, create an empty compatible profile or import a ZIP of project and file IDs. When you install or update an editable CurseForge profile, [ModLink reuses local files and asks the English Windows launcher for missing mods](docs/PLAYER.md#get-missing-mods-through-curseforge). |
| Manual | The exact original file from its author. ModLink offers the download page when available. |

An entirely local install works when the required files are already present, bundled or supplied manually. Restricted or unmatched mods may need user input, especially for CurseForge packs.

## Install and update

1. Open **Play / Update**, enter `owner/repository` or browse to the extracted `pack.json`, then select **Preview invite**. With another profile already selected, use **Add profile → Enter an invite**.
2. Use an editable existing profile with the same Minecraft version, loader and exact loader version. For a **first install**, create an empty custom profile with the previewed versions. Where available, **Save CurseForge ZIP** offers another option. Verify the publisher and import this reference-only ZIP once in CurseForge. The launcher handles game installation and supported mods. Finish setup in ModLink before playing.
3. With Minecraft closed, choose the profile, verify its path and select **Check for updates**. Close Modrinth before reading its profile database. Managed profiles are blocked to avoid competing update systems.
4. Review the publisher fingerprint and file list. **Adopt** means a matching local file will be managed by future releases. Resolve any conflicts and supply files listed as manual downloads.
5. Confirm trust and choose **Install and link**. If the review lists automatic CurseForge imports, ModLink handles them as part of the install. The launcher may briefly take focus. ModLink saves verified downloads locally and removes its temporary profile when safe. **Manual options…** is available if the launcher needs help. Use **Open launcher** when ready. Default Prism installations can launch a recognized instance directly. Other installations may need you to choose the profile and press Play.
6. Next time, select the profile and choose **Check for updates → Apply update**. GitHub invites follow the latest published release. For a local release, browse to the new folder’s `pack.json`. New players can start with the latest release.

## What changes on the computer

- Setup puts the app in `%LOCALAPPDATA%\Programs\ModLink`. Uninstalling ModLink through **Windows Settings → Apps** leaves game profiles and `%LOCALAPPDATA%\ModLink` intact.
- Only the selected profile is checked on request. There is no background service, startup task, pack catalogue or automatic download for other profiles.
- The updater stages changes, verifies file sizes and SHA-256 hashes and records a recovery journal. Small shared files travel in compressed groups. Only changed files are written into the profile. The updater removes a file only if a previously accepted release managed it and its contents still match. **Recover interrupted update** handles a pending transaction with Minecraft closed.
- ModLink excludes `options.txt`, saves, screenshots, logs, launcher metadata, `mods/.connector` and `config/craftedcore/cache`. An existing broken cache is left alone. Exclusions cannot detect every mod-specific personal preference, so review shared files carefully.
- ModLink protects conflicting files by default. Choose **Overwrite conflicts…** to [review replacements](docs/PLAYER.md#keep-an-existing-profile-with-conflicts) for this install or update. ModLink backs up the originals under `%LOCALAPPDATA%\ModLink\backups` before replacing them. Extra local mods stay in place and may still affect compatibility.
- **Unlink** removes the player link and its trusted publisher record. Installed game files stay in place. The publisher’s separate release history remains available.
- Normal use stores preferences, profile records, a Windows-protected publisher signing key and any GitHub session in `%LOCALAPPDATA%\ModLink`. Keep this private. Losing access to the key prevents signing updates under the existing identity. Key migration is outside this preview.
- A release signature lets you recognize the same publisher on subsequent updates. Mods and scripts can run code on your PC. Only accept releases from people you trust.

## Build and test

Developers need Windows, PowerShell, a .NET SDK supporting C# 10 and the .NET Framework 4.8 targeting pack. For `-Package` or `-SignUpdate`, also set up [NSIS 3.13](https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip). Extract the ZIP into `.local` so the compiler is at `.local\nsis-3.13\Bin\makensis.exe`. Alternatively, put `makensis.exe` on `PATH` or point `$env:MODLINK_NSIS_DIR` to the NSIS folder containing `Bin\makensis.exe`.

NSIS ZIP SHA-256 `BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8`

Run from the project root.

```powershell
.\build.ps1 -Test -Package
```

The script builds `out\ModLink-Setup.exe`, `out\ModLink.exe`, `out\ModLink-portable.zip`, the test runner and rendered UI previews without downloading dependencies. The ZIP contains only the executable.

With both `-Test` and `-Package`, the build also runs a silent install, repair and uninstall with temporary shortcut folders and a disposable Windows registry entry. The regular installer always targets the current Windows account.

The suites cover policy and signing, launcher metadata, mod sources, simulated CurseForge imports, transactional pack updates, simulated GitHub HTTP, cross-launcher releases, grouped assets, the app update feed, executable replacement and desktop interaction. They use temporary fixtures under `out`, with no real Minecraft instance, personal account or public upload. The desktop tests also load the built executable’s WPF window without displaying it. An opt-in [offline rehearsal](docs/MANAGING.md#testing-a-profile-locally) exercises a real source profile in an isolated copy.

Development builds leave self-updating off so a fork keeps its own changes. Use `-Official` to reproduce the release binary with the pinned update key. On the maintainer's configured Windows checkout, pushing a higher app version to main triggers the build, tests, signing and GitHub publication. See [publishing an app update](docs/MANAGING.md#publishing-an-app-update).

Before a wider release, complete the live checks in [PLAN.md](PLAN.md). The build includes the public registration for the ModLink GitHub App. Pass both public registration values to `build.ps1` to use a different app. Local publishing and reading public invites work independently of publisher sign-in. The player guide is in [docs/PLAYER.md](docs/PLAYER.md).
