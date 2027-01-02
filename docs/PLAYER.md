# Playing a pack with ModLink

ModLink updates one Minecraft Java profile that you choose. Your launcher keeps your account, installed game, loader and Play button. ModLink checks for pack updates only when you ask. It has no background service and does not install other packs.

## Install ModLink for Windows

1. Close any open copies of ModLink. Download and run [ModLink-Setup.exe](https://github.com/ryan-reshadi/ModLink/releases/latest/download/ModLink-Setup.exe).
2. Select **Install**, then **Finish** to open ModLink. Next time, use the **ModLink** desktop icon or search for ModLink in the Start menu. You can delete the installer.

If you already have a ModLink shortcut to a different copy, setup keeps it and names the new shortcut **ModLink (installed)**.

For a portable copy, download the [portable ZIP](https://github.com/ryan-reshadi/ModLink/releases/download/v0.3.6/ModLink-portable.zip), choose **Extract All** and open `ModLink.exe` in a writable local folder. You can switch to setup later under the same Windows account. After checking your profile links in the installed app, you can delete the old portable copy.

To uninstall, find **ModLink** under **Windows Settings → Apps** and choose **Uninstall**. Your Minecraft profiles and ModLink data in `%LOCALAPPDATA%\ModLink` stay on the computer.

## Updating the app

If you have version 0.2.0, upgrade once using setup or replace the portable executable with the latest extracted copy.

From 0.3.0 onward, official builds check for a signed application update whenever you launch ModLink. Keep using the app while it checks. If it installs an update, the new version runs the next time you open it. You can still use local features offline. In **Settings**, turn off **Automatically update ModLink on launch** to opt out or choose **Check and install** to retry. If an update stays paused, close other copies and check that you can write to the folder.

![Play / Update with the example invite](images/player.png)

## Before you accept a pack

A release signature lets you recognize the same publisher on later updates. It does not prove the pack is safe. Mods and scripts can run code on your PC, so only accept releases from people you trust. Compare the **Publisher key** fingerprint with the creator through a trusted channel before your first install. Public packs can be found and downloaded by anyone, including people who never received the invite. The file list, release notes, scripts and configs are visible.

## You already have an editable profile

Use this path when your launcher profile exists with the right Minecraft version, loader and loader version.

1. Close Minecraft. In **Play / Update**, choose **Add profile → Choose game folder** or **Find profiles**, then check the versions on **Confirm profile** and choose **Use this profile**. You can also select an existing profile in the sidebar.
2. Paste the creator's invite, or choose **Browse…** to open `pack.json` in a release folder. The example invite is a placeholder.
3. Choose **Check for updates**. Verify the publisher and fingerprint. If your versions differ, switch to a compatible profile or use **Add profile → Enter an invite** to preview the requirements.
4. Review additions, updates, removals, repairs, adoptions and conflicts. **Adopt** means a matching local file will join the managed set. Extra local files stay where they are and can still affect the pack. If ModLink asks for [missing originals](#restricted-or-manual-mods), supply them before continuing.
5. If you trust the publisher, close Minecraft, tick the confirmation and choose **Install and link**. On later releases the button says **Apply update**. Both actions automatically fetch eligible CurseForge mods when the review says so. Tick **Open my launcher after the update** if you want ModLink to open it afterward.

![Review changes and confirm trust](images/install.png)

## Keep an existing profile with conflicts

1. Close Minecraft and select **Check for updates**. **Conflict** rows appear first. **Adopt** means the file already matches.
2. Choose **Overwrite conflicts…** to review all the local files that the pack would replace. Nothing changes yet. **Cancel overwrites** returns to the protected review. Use **Back** to leave your files as they are.
3. Check the **Overwrite** rows and the publisher key. Supply any missing downloads. If you want every listed replacement, tick the approval box and choose **Install and link** or **Apply update**. Approval applies only to this review. If a file changes, check again.
4. After installation, **Open backup folder** shows the original files in their original folder structure. Backups stay under `%LOCALAPPDATA%\ModLink\backups`. To restore an individual file, close Minecraft and copy it back to the matching path in your profile. ModLink will flag the difference on the next check.

If the button is missing, check for duplicate mods, multiple local matches or a locally edited file the pack would remove. Resolve those separately before checking again. Extra mods with different filenames stay in the profile. Check for older versions of the same mod before launching.

## Your first profile for this pack

Use this path when you do not have a compatible profile yet. The launcher still installs Minecraft, the loader and Java.

1. If another profile is selected, choose **Add profile → Enter an invite**. Paste the invite or open `pack.json`, then choose **Preview invite**. Note the Minecraft version, loader and loader version shown on **Choose a compatible profile**.
2. Create an empty custom profile in your launcher with those exact versions. If you use CurseForge and see **Save CurseForge ZIP**, you can instead import that ZIP once in CurseForge to create your profile. Check the publisher key before importing. The ZIP lists exact project and file IDs for the launcher.
3. Close the launcher if it locks the profile. In ModLink, choose **Choose profile**. On the **Add a profile** page, select the new game folder with **Choose game folder** or **Find profiles**. Confirm the versions and choose **Use this profile**. ModLink keeps your invite for the next check.
4. Choose **Check for updates**, review the changes, tick the trust confirmation and choose **Install and link**. Then choose **Open launcher** or press Play in your launcher.

**Why does the ZIP cover fewer mods than the pack?** The preview counts each mod once. For example, a pack with 93 mods can have 88 via CurseForge and 5 bundled. CurseForge handles the 88 references. ModLink verifies the installed files and supplies the other 5, plus shared configs and scripts. The preview also lists separate Modrinth and manual files when applicable. Finish **Install and link** before playing.

## Restricted or manual mods

ModLink reuses exact copies already in your profile and gets bundled files and Modrinth downloads during installation. Some bundled mods include a license under `config/modlink/licenses/`. After you resolve any conflicts, ModLink lists any originals you still need to supply.

### Get missing mods through CurseForge

For an editable CurseForge profile under `Instances`, **Check for updates** verifies the local ModLink cache and shows which mods ModLink can get automatically. Checking alone never starts a launcher import. New downloads require the standalone English CurseForge app on Windows, set to Minecraft. Close any open dialogs first. You can leave CurseForge minimized.

1. Review and approve the changes, then choose **Apply update** or **Install and link**. ModLink checks the other profiles in that same library and the launcher's Minecraft Downloads folder for exact copies. It checks only top-level JARs by size and SHA-256.
2. If any are missing, ModLink uses the launcher’s Windows accessibility controls to import a temporary profile named `ModLink-…`. The launcher and file picker may briefly take focus. Let ModLink handle the picker. If ModLink opened or restored CurseForge, it tries to minimize it after submission. Downloads continue in the background. Respond to any launcher warnings yourself.
3. ModLink saves the new JARs in `%LOCALAPPDATA%\ModLink\curseforge-files` and verifies each copy against the signed release. It removes only the new, untouched temporary profile after verifying all the requested downloads. It never removes a previous profile or a manual import.
4. ModLink continues installation automatically. Keep any other profiles that supplied files available until installation finishes. Play from your original profile. Future reviews reuse matching cached versions without opening CurseForge. To reclaim disk space, you can clear the cache folder with ModLink closed.

**Cancel** stops ModLink waiting. An import already submitted to CurseForge can continue. ModLink waits up to five minutes. If downloads take longer, let them finish and retry to reuse the files. After a cancellation, timeout, edit or failed verification, the temporary profile may remain. Check it for anything you want to keep before removing it in CurseForge after installation. If launcher controls change, your app is in another language, or you use a different launcher, use the manual option below.

### Import manually

Choose **Manual options…** to supply the mods yourself. If automatic pickup fails, ModLink leaves your game files unchanged and shows these options. You can also fix the launcher issue, approve the review again and retry the same install or update.

1. Leave the original profile selected in ModLink. Choose **Save missing mods ZIP…**. This ZIP lists only the missing manual mods with exact CurseForge IDs.
2. Import the ZIP into CurseForge as a temporary profile. Its name ends in `-missing-mods`. Wait for the downloads to finish. You can leave the temporary profile unplayed.
3. Return to the same review in ModLink. Choose **Use mods folder…** and select the temporary profile’s `mods` folder. ModLink checks the JARs directly in that folder and accepts only matches for the required size and SHA-256 hash. A matching filename alone is insufficient.
4. Supply any remaining files individually. Keep the temporary profile until **Install and link** or **Apply update** finishes. Afterward you can remove that temporary profile from CurseForge. Play from your original profile.

### Supply individual files

- Select a file in the list. If the author has a download page, choose **Open selected page** and download the exact version from its author. Some files have no page.
- Choose **Locate files…** and select one or more downloaded originals. If nothing matches, check the requested version and try again. Keep the originals in place until the update finishes.
- The install button appears once you resolve conflicts and supply all originals that ModLink cannot fetch automatically.

## Keep it updated

Select the profile in **Play / Update**, choose **Check for updates**, review the changes and choose **Apply update**. When nothing changed, the screen says **All files match**. A release can remove a file only if ModLink managed it and its contents still match.

## When something goes wrong

| What you see | What to do |
| --- | --- |
| Conflict lines | [Review replacements](#keep-an-existing-profile-with-conflicts) or keep your local files and resolve differences manually. |
| A managed file is missing | Choose **Check for updates**, review the repair line and choose **Apply update**. |
| An update was interrupted | Close Minecraft, then choose **Recover interrupted update**. |
| The publisher key changed | Stop and confirm the new identity with the creator. |
| A locked or incompatible profile | Select an editable profile with the exact versions. ModLink leaves launcher locks alone. |
| **This game folder is missing.** | Add the profile from its new game folder, or forget the old profile. Installed files stay in place. |
| You want to stop managing the profile | Choose **Unlink**. Installed game files stay in place; the trusted publisher record is removed. |

ModLink leaves `options.txt`, saves, screenshots, logs, launcher metadata and existing caches alone. For more detail, see the [README](../README.md) and the [pack management guide](MANAGING.md).
