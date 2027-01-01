# GitHub access for the maintainer's checkout. No pack or app session is used.
$script:releaseFiles=[ordered]@{
    'ModLink-Setup.exe'='application/octet-stream'
    'ModLink-portable.zip'='application/zip'
    'ModLink-update.json'='application/json'
}

function Invoke-ModLinkApi {
    param([string]$Path, [string]$Method='GET', [hashtable]$Body, [string]$File, [switch]$AllowMissing)
    if ($Path -cnotmatch '^(/commits/main|/releases(/latest|/[1-9][0-9]*|\?per_page=100)?|/git/ref/tags/v[0-9]+\.[0-9]+\.[0-9]+)?$') {
        throw 'Unexpected release API path.'
    }
    $repository='ryan-reshadi/ModLink'
    $uri="https://api.github.com/repos/$repository$Path"
    if ($File) {
        $name=[IO.Path]::GetFileName($File)
        if ($Method -cne 'POST' -or $Path -cnotmatch '^/releases/[1-9][0-9]*$' -or
            $name -cnotin $script:releaseFiles.Keys) { throw 'Unexpected asset upload.' }
        $uri="https://uploads.github.com/repos/$repository$Path/assets?name=$name"
    }
    $request=@{Uri=$uri; Method=$Method; MaximumRedirection=0; TimeoutSec=90; ErrorAction='Stop'
               Headers=$script:releaseHeaders; UseBasicParsing=$true}
    if ($Body) {
        $request.ContentType='application/json'
        $request.Body=[Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Compress))
    }
    if ($File) {
        $request.ContentType=$script:releaseFiles[$name]
        $request.InFile=$File
    }
    try { Invoke-RestMethod @request }
    catch {
        $code=[int]$_.Exception.Response.StatusCode
        if ($code -eq 404 -and $AllowMissing) { return }
        throw "GitHub $Method $Path failed (HTTP $code). Check network access and Git Credential Manager."
    }
}

function Connect-ModLinkRelease {
    $env:GCM_INTERACTIVE='never'
    $env:GIT_TERMINAL_PROMPT='0'
    $fields=@('protocol=https','host=github.com','path=ryan-reshadi/ModLink.git','username=ryan-reshadi','')
    $result=$fields | git -c credential.interactive=never credential fill
    $auth=$result | Where-Object { $_.StartsWith('password=') } | Select-Object -First 1
    if ($LASTEXITCODE -ne 0 -or !$auth) { throw 'Sign in to the ModLink remote with Git Credential Manager first.' }
    $script:releaseHeaders=@{Authorization=('Bearer '+$auth.Substring(9)); 'User-Agent'='ModLink-Release'
        Accept='application/vnd.github+json'; 'X-GitHub-Api-Version'='2026-03-10'}
    $repo=Invoke-ModLinkApi ''
    if ($repo.full_name -cne 'ryan-reshadi/ModLink' -or $repo.private -ne $false -or !$repo.permissions.push -or $repo.archived) {
        throw 'Unexpected GitHub repository, visibility or permissions.'
    }
}

function Test-ModLinkTarget([string]$Commit, [version]$Version) {
    if ((Invoke-ModLinkApi '/commits/main').sha -cne $Commit) { throw 'GitHub main moved. Stopping this release.' }
    $latest=Invoke-ModLinkApi '/releases/latest'
    if ($latest.draft -ne $false -or $latest.prerelease -ne $false -or
        $latest.tag_name -cnotmatch '^v([0-9]+\.[0-9]+\.[0-9]+)$') { throw 'Cannot establish the current public version.' }
    $current=[version]$Matches[1]
    if ($current -gt $Version) { throw 'Refusing a downgrade.' }
    $ref=Invoke-ModLinkApi "/git/ref/tags/v$Version" -AllowMissing
    if ($current -eq $Version -and $ref.object.sha -ceq $Commit) { return $false }
    if ($current -eq $Version -or $ref) { throw "Version v$Version already exists. Tags cannot be reused." }
    return $true
}

function Assert-ModLinkAsset($Asset, [string]$Name, $Expected) {
    if ($Asset.name -cne $Name -or $Asset.state -cne 'uploaded' -or $Asset.size -ne $Expected.Size -or
        $Asset.digest -cne ('sha256:'+$Expected.Hash)) {
        throw "GitHub asset $Name differs from the local build. Review the unpublished draft manually."
    }
}

function Publish-ModLinkRelease([string]$Commit, [version]$Version, [string]$OutputPath) {
    $tag="v$Version"
    $expected=[ordered]@{}
    foreach ($name in $script:releaseFiles.Keys) {
        $file=Get-Item -LiteralPath (Join-Path $OutputPath $name)
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected asset link.' }
        if ($file.PSIsContainer -or $file.Length -le 0) { throw "Invalid release file $name." }
        $expected[$name]=@{File=$file.FullName; Size=$file.Length; Hash=(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()}
    }
    $setupHash=$expected['ModLink-Setup.exe'].Hash
    $zipHash=$expected['ModLink-portable.zip'].Hash
    $download="https://github.com/ryan-reshadi/ModLink/releases/download/$tag"
    $title="ModLink $Version for Windows"
    $notes=@(
        "**[Download ModLink for Windows]($download/ModLink-Setup.exe)**",
        'Run **ModLink-Setup.exe** once. Open ModLink from the desktop icon or the Start menu after installation.',
        "For a portable copy, [download the ZIP]($download/ModLink-portable.zip), extract it to a writable folder and open **ModLink.exe**.",
        'Official builds from 0.3.0 check for signed updates on launch. Reopen the app to use an installed update. Version 0.2.0 needs a one-time manual upgrade.',
        "Requires Windows with .NET Framework 4.8. The installer and app have no Authenticode signature. [Player guide](https://github.com/ryan-reshadi/ModLink/blob/$tag/docs/PLAYER.md)",
        "ModLink-Setup.exe SHA-256 $setupHash",
        "ModLink-portable.zip SHA-256 $zipHash",
        "<!-- ModLink release $Commit -->"
    ) -join ([string][char]10+[char]10)
    if (!(Test-ModLinkTarget $Commit $Version)) { return }
    $matchesByTag=@((Invoke-ModLinkApi '/releases?per_page=100') | Where-Object { $_.tag_name -ceq $tag })
    if ($matchesByTag.Count -gt 1) { throw "Several drafts exist for $tag." }
    $draft=if ($matchesByTag.Count) { $matchesByTag[0] } else {
        Invoke-ModLinkApi '/releases' POST -Body @{tag_name=$tag; target_commitish=$Commit; name=$title; body=$notes; draft=$true; prerelease=$false}
    }
    $id=[long]$draft.id
    function Assert-ReleaseDraft($item) {
        if ($id -le 0 -or $item.id -ne $id -or $item.draft -ne $true -or $item.prerelease -ne $false -or
            $item.tag_name -cne $tag -or $item.name -cne $title -or $item.target_commitish -cne $Commit -or
            ($item.body -replace '\r','') -cne $notes -or
            $item.upload_url.Split('{')[0] -cne "https://uploads.github.com/repos/ryan-reshadi/ModLink/releases/$id/assets") {
            throw "Draft for $tag does not match this build. Review it on GitHub."
        }
        foreach ($asset in $item.assets) {
            if ($asset.name -cnotin $expected.Keys) { throw 'Unexpected asset in draft.' }
            Assert-ModLinkAsset $asset $asset.name $expected[$asset.name]
        }
    }
    Assert-ReleaseDraft $draft
    foreach ($name in $expected.Keys) {
        if ($draft.assets.name -ccontains $name) { continue }
        $asset=Invoke-ModLinkApi "/releases/$id" POST -File $expected[$name].File
        Assert-ModLinkAsset $asset $name $expected[$name]
    }
    $ready=Invoke-ModLinkApi "/releases/$id"
    Assert-ReleaseDraft $ready
    if ($ready.assets.Count -ne $expected.Count -or ($expected.Keys | Where-Object { $ready.assets.name -cnotcontains $_ })) {
        throw 'Release assets are incomplete.'
    }
    if (!(Test-ModLinkTarget $Commit $Version)) { return }
    $result=Invoke-ModLinkApi "/releases/$id" PATCH -Body @{draft=$false; prerelease=$false; make_latest='true'}
    if ($result.id -ne $id -or $result.draft -ne $false -or $result.prerelease -ne $false -or $result.tag_name -cne $tag) {
        throw 'Could not confirm publication. Inspect GitHub before retrying.'
    }
    Write-Host "Published https://github.com/ryan-reshadi/ModLink/releases/tag/$tag"
}
