# Publishing with GitHub

Local publishing and installation work without a GitHub App. The GitHub option gives each creator a dedicated **public** personal repository per pack. Its name, release notes, manifest and bundled files are visible to anyone, including people who never received the invite. Use local sharing when that audience would be inappropriate.

The Windows build includes [ModLink Publisher](https://github.com/apps/modlink-publisher). For your own pack, start at [First publish](#first-publish). Each creator installs that app on their own account. Players skip GitHub setup.

## Optional setup for maintainers of a separate GitHub App

1. [Register a GitHub App](https://docs.github.com/en/apps/creating-github-apps/registering-a-github-app/registering-a-github-app). Set its homepage to the project's public URL, enable **Device Flow** and turn off webhooks. Choose **Any account** if other creators should be able to install it.
2. Request **Repository creation** and **Contents** with write access. Leave unrelated permissions off. Repository creation allows the app to access repositories it creates. Contents allows uploading release assets. [Permission guide](https://docs.github.com/en/apps/creating-github-apps/registering-a-github-app/choosing-permissions-for-a-github-app) · [Release API](https://docs.github.com/en/rest/releases/releases#create-a-release)
3. Use the build's default public values for the ModLink app, or supply your own **public client ID** and app slug using the packaging command below. Keep private keys, tokens and client secrets out of the executable, public repository, release files and player instructions.
4. Test the authorization and publishing process on a disposable account before announcing support for the integration. No backend, webhook, Git checkout, Actions workflow or client secret is required by ModLink's [device authorization](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-user-access-token-for-a-github-app).

### Package once for all creators

Run this from the ModLink project root with the two public values from your registration. The slug is the name after `github.com/apps/` in the app’s public URL. The default build uses the public values of the registered ModLink app; these arguments override them.

```powershell
.\build.ps1 -Test -Package -GitHubClientId '<public-client-id>' -GitHubAppSlug '<app-slug>'
```

Packaging requires [NSIS 3.13](../README.md#build-and-test) and produces the Windows installer `out\ModLink-Setup.exe` and the optional portable copy `out\ModLink-portable.zip`. Publishers can use **Settings → Install GitHub App** and **Sign in** without copying credentials into the app. Each publisher authorizes the app for their own GitHub account. Players reading public releases skip this entirely.

For development, use the two fields in **Settings** or the environment variables `MODLINK_GITHUB_CLIENT_ID` and `MODLINK_GITHUB_APP_SLUG`. Saved fields take precedence over environment variables and packaged defaults. To omit the packaged registration, run `.\build.ps1 -Test -Package -GitHubClientId '' -GitHubAppSlug ''`.

## First publish

1. Choose **Settings → Install GitHub App**, then your personal account and **Only select repositories**. If GitHub requires an existing repository, [create a public repository](https://github.com/new) with a README and the description `ModLink pack game-night`, replacing `game-night` with the exact pack ID. Return to the installation and select only that pack repository. The app requests read access to metadata and write access to contents and repository creation.
2. Start sign-in from the publisher. Enter the **displayed code** at [github.com/login/device](https://github.com/login/device). Check the app name and GitHub account before approving. Only enter a code from the session you started.
3. Review the complete file selection. Keep third-party mods at approved sources and include only assets you have permission to distribute. Scripts and configuration files may contain private data, so review their contents too.
4. Enter a repository name such as `game-night`. ModLink checks the signed release and creates the public repository when it is missing. The repository description `ModLink pack <pack-id>` identifies its purpose. Keep the description intact. Existing repositories must have this exact marker, belong to the active personal account and be public and writable.
5. Publish and send the resulting `owner/game-night` to friends. They can fetch the current signed release without GitHub accounts. Compare the signing fingerprint over a trusted channel before the first installation.

## Manual uploads without publisher sign-in

You can upload an approved local release yourself to try the player workflow. Only use this option for content intended for public distribution.

1. Create a dedicated public GitHub repository for this pack. Initialize it with a README and set its description to `ModLink pack <pack-id>` with the exact ID if you plan to enable in-app publishing later.
2. In ModLink, choose **Save local release**. Find the resulting folder, such as `game-night-v1`.
3. [Draft a GitHub release](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository?tool=webui) with the matching tag, such as `v1`. Upload the individual `pack.json` and **all** accompanying `.bin` files with their original names. The updater fetches them directly by name.
4. Check the uploaded files and publish the release as the latest stable release. Test the `owner/repository` invite in **Preview invite**. Keep that same repository and use the matching new tag for every subsequent version.

The ModLink source repository and the repository for a pack have different purposes. Keep pack files, local credentials and player profiles out of the app source repository.

## Later releases

Keep the same pack ID, repository and Windows publisher signing key. ModLink increments the version after a successful release and checks the previous signed manifest against the current key, pack ID and version. Republishing the same signed payload simply returns its invite. A replacement of an existing version with different content is refused.

For a release containing only mod references, confirm that every selection is a mod, **0 B bundled** is shown and the CurseForge count matches the expected mods. A signature, file hashes, mod filenames, provider IDs and release metadata go into `pack.json`. Any missing scripts, overrides, maps or configs stay outside the install. A CurseForge ZIP helps with the initial import. Later updates can still require exact original files for manual entries.

Each release uses a tag like `v3`. ModLink uploads the bundled assets and then the signed `pack.json`, checking upload receipts before publishing. The client reads the [latest manifest](https://docs.github.com/en/repositories/releasing-projects-on-github/linking-to-releases) and downloads assets for that specific version. An update published during a review cannot change which version the player installs.

For 24 or more distinct small assets, the publisher compresses groups of up to 256 files and 16 MiB of uncompressed data. Each group contains only file bytes. The signed manifest describes the file positions, sizes and hashes. The player downloads the groups needed for the approved changes, verifies each group and each member, and writes only the changed files. This may transfer some unchanged bytes within a group. Older releases with individual assets still work. Use the updated app on both sides for grouped releases.

- The [GitHub release asset limit](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases#storage-and-bandwidth-quotas) leaves room for 999 uploads beside the manifest. Each group uses one slot. ModLink limits each file to 512 MiB, the pack to 8,000 files and 4 GiB, and the signed manifest to 4 MiB. Manual and Modrinth references consume no release asset slots.
- Public repository hosting can run on GitHub Free under normal use. GitHub's [service policies](https://docs.github.com/en/site-policy/acceptable-use-policies/github-acceptable-use-policies#9-excessive-service-use) still apply. Uploads are sequential and paced. If GitHub throttles your account, wait and check the repository before retrying.
- On an interrupted upload, inspect the unreleased draft on GitHub. Discard an incomplete draft before retrying the same version. If the final publish request timed out, verify whether it already went live. ModLink deliberately leaves draft cleanup to its owner.
- The GitHub session is stored in `github-session.bin` using Windows user encryption, separately from the publisher signing key. Sign-out clears the local session. Revoke the app on GitHub to withdraw its account access. If the app asks for a new sign-in, reauthorize in the browser.

## Verification

The test suite uses an in-memory HTTP handler and synthetic credentials. It checks device polling, renewal, repository handling, upload ordering, failure behavior, anonymity of downloads and file integrity. A passing simulated suite cannot prove GitHub has granted an actual installation the needed permissions. A live acceptance test should publish two harmless releases from a dedicated test account, install the first on a clean test profile and apply the second with a signed-out player.
