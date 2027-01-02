# Playing a pack with ModLink

ModLink updates one Minecraft Java profile that you choose. Your launcher keeps your account, installed game, loader and Play button. ModLink checks for pack updates only when you ask. It has no background service and does not install other packs.

## Install ModLink for Windows

1. Close any open copies of ModLink. Download and run [ModLink-Setup.exe](https://github.com/ryan-reshadi/ModLink/releases/latest/download/ModLink-Setup.exe).
2. Select **Install**, then **Finish** to open ModLink. Next time, use the **ModLink** desktop icon or search for ModLink in the Start menu. You can delete the installer.

If you already have a ModLink shortcut to a different copy, setup keeps it and names the new shortcut **ModLink (installed)**.

For a portable copy, download the [portable ZIP](https://github.com/ryan-reshadi/ModLink/releases/download/v0.3.3/ModLink-portable.zip), choose **Extract All** and open `ModLink.exe` in a writable local folder. You can switch to setup later under the same Windows account. After checking your profile links in the installed app, you can delete the old portable copy.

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
4. Review additions, updates, removals, repairs, adoptions and conflicts. **Adopt** means a matching local file will join the managed set. Extra local files stay where they are and can still affect the pack.
5. Read the trust confirmation. Tick **Minecraft is closed. I trust this publisher’s mods and scripts and approve the listed changes, including future management of adopted files.** Then choose **Install and link**. On later releases the button says **Apply update**. Tick **Open my launcher after the update** if you want ModLink to open it.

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
2. Create an empty custom profile in your launcher with those exact versions. Close the launcher if it locks the profile. Choose **Choose profile**. On the **Add a profile** page, select its game folder with **Choose game folder** or **Find profiles**. Confirm the versions and choose **Use this profile**. ModLink keeps your invite for the next check.
3. Optional for CurseForge: on the preview, choose **Save CurseForge ZIP**, import it once in CurseForge to create a new profile, then select that profile in ModLink. The ZIP lists mod IDs only. ModLink still installs configs, scripts and other files.
4. Choose **Check for updates**, review the changes, tick the trust confirmation and choose **Install and link**. Then choose **Open launcher** or press Play in your launcher.

If a **Supply … original file** box appears, see the next section before you install.

## Restricted or manual mods

Some mods are not bundled. ModLink shows them as **manual download** in the change list. After you choose **Check for updates**, a **Supply … original file** box lists each missing original.

- Select a file in the list. If the author has a download page, choose **Open selected page** and download the exact version from its author. Some files have no page.
- Choose **Locate files…** and select one or more downloaded originals. ModLink uses only exact content matches. If nothing matches, choose **Back** and find the exact version.
- Supply every listed original. The install button appears only when no required file is missing and no conflict remains.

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
