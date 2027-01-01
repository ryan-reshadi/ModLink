# Installed under .git/modlink-release. Only a local push can queue the worker.
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Queue')][switch]$Queue,
    [Parameter(Mandatory,ParameterSetName='Worker')][switch]$Worker,
    [Parameter(Mandatory,ParameterSetName='Queue')]
    [Parameter(Mandatory,ParameterSetName='Worker')][ValidatePattern('^[a-f0-9]{40}$')][string]$Previous,
    [Parameter(Mandatory,ParameterSetName='Queue')]
    [Parameter(Mandatory,ParameterSetName='Worker')][ValidatePattern('^[a-f0-9]{40}$')][string]$Commit,
    [Parameter(Mandatory,ParameterSetName='Retry')][switch]$Retry,
    [Parameter(ParameterSetName='Check')][switch]$Check
)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
# Git can forward a PowerShell 7 module path into powershell.exe. Resolve
# Get-FileHash and Expand-Archive from Windows PowerShell for the entire job.
$env:PSModulePath=[IO.Path]::Combine($PSHOME,'Modules')
$env:GIT_NO_REPLACE_OBJECTS='1'
$env:GIT_TERMINAL_PROMPT='0'
$env:GCM_INTERACTIVE='never'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location -LiteralPath $root
if ((git remote get-url --push origin) -cne 'https://github.com/ryan-reshadi/ModLink.git' -or
    (git remote get-url origin) -cne 'https://github.com/ryan-reshadi/ModLink.git') { throw 'Unexpected ModLink remote.' }
$log=Join-Path $root '.git\modlink-release\last.log'

function Get-PushedVersion([string]$Sha) {
    $source=git show "$($Sha):src/AssemblyInfo.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Missing committed version file.' }
    $values=@{}
    foreach ($item in 'AssemblyVersion','AssemblyFileVersion','AssemblyInformationalVersion') {
        $pattern='^\[assembly: '+$item+'\("([0-9.]+)"\)\]$'
        $lines=@($source -cmatch $pattern)
        if ($lines.Count -ne 1 -or $lines[0] -cnotmatch $pattern) { throw "Invalid $item." }
        $values[$item]=$Matches[1]
    }
    $v=[version]$values.AssemblyInformationalVersion
    if ($v.Build -lt 0 -or $v.Revision -ne -1 -or $v.ToString() -cne $values.AssemblyInformationalVersion -or
        $v.Major -gt 65534 -or $v.Minor -gt 65534 -or $v.Build -gt 65534 -or
        $values.AssemblyVersion -cne "$v.0" -or $values.AssemblyFileVersion -cne "$v.0") {
        throw 'Use scripts\Set-AppVersion.ps1 to update all version fields together.'
    }
    return $v
}

function Write-ReleaseStatus([string]$Message) {
    $line="$(Get-Date -Format s) $Message"
    Write-Host $line
    if ($Worker -or $Retry) { Add-Content -LiteralPath $log -Value $line -Encoding UTF8 }
}

function Assert-LocalMain {
    if ((git rev-parse refs/heads/main) -cne $Commit -or (git symbolic-ref --quiet HEAD) -cne 'refs/heads/main') {
        throw 'Local main changed. Refusing to release another checkout.'
    }
}

function Start-ReleaseJob {
    $shell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $argsList="-NoProfile -NonInteractive -File .git\modlink-release\Run.ps1 -Worker -Previous $Previous -Commit $Commit"
    # Do not inherit the push transport. Git needs to finish sending the commit
    # before the worker can confirm its acceptance.
    $job=Start-Process -FilePath $shell -ArgumentList $argsList -WorkingDirectory $root -WindowStyle Hidden -PassThru
    Write-Host "ModLink v$version queued after push (PID $($job.Id)). See .git\modlink-release\last.log."
}

function Wait-ForPush {
    $until=[DateTime]::UtcNow.AddMinutes(3)
    do {
        $last=git reflog show -1 '--format=%H:%gs' refs/remotes/origin/main
        if ($last -ceq "$($Commit):update by push") { return }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $until)
    throw 'No successful push recorded for this commit. No release made.'
}

function Build-ModLinkRelease([string]$Work) {
    $snapshot=Join-Path $Work 'source.zip'
    git archive --format=zip "--output=$snapshot" $Commit -- src tests build.ps1 scripts/Sign-AppUpdate.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Could not export the pushed source.' }
    Expand-Archive -LiteralPath $snapshot -DestinationPath $Work
    $pin=(Get-FileHash -LiteralPath (Join-Path $Work 'src\UpdateKey.txt')).Hash
    if ($pin -cne (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'key.sha256') -Raw).Trim()) { throw 'App update key changed.' }
    # The child has no release token. Use the exact pushed files, never the working tree.
    $builder=Join-Path $Work 'build.ps1'
    $nsis=Join-Path $root '.local\nsis-3.13'
    if (!$env:MODLINK_NSIS_DIR -and (Test-Path -LiteralPath "$nsis\Bin\makensis.exe")) {
        $env:MODLINK_NSIS_DIR=$nsis
    }
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File $builder -SignUpdate |
        ForEach-Object { Write-ReleaseStatus $_ }
    if ($LASTEXITCODE -ne 0) { throw 'Build, tests or signature verification failed.' }
    $output=Join-Path $Work 'out'
    $signed=Get-Content -LiteralPath (Join-Path $output 'ModLink-update.json') -Raw | ConvertFrom-Json
    if ($signed.Version -cne $version.ToString()) { throw 'Unexpected signed version.' }
}

. (Join-Path $PSScriptRoot 'GitHub.ps1')
if (!$Commit) { $Commit=git rev-parse refs/heads/main }
$version=Get-PushedVersion $Commit
if ($Queue -or $Worker) {
    $base=Get-PushedVersion $Previous
    if ($version -eq $base) { return }
    if ($version -lt $base) { throw 'A ModLink release must increase the version.' }
    git merge-base --is-ancestor $Previous $Commit
    if ($LASTEXITCODE -ne 0) { throw 'Automatic releases require a fast-forward push.' }
}
if ($Queue) {
    Assert-LocalMain
    Start-ReleaseJob
    return
}

$work=$null
$lock=$null
try {
    if (!$Retry -and !$Worker) {
        Connect-ModLinkRelease
        $head=(Invoke-ModLinkApi '/commits/main').sha
        $latest=(Invoke-ModLinkApi '/releases/latest').tag_name
        if ($head -cne $Commit) { throw 'GitHub main differs from local main.' }
        Write-Host "GitHub main $head, latest $latest, source v$version. Read-only check complete."
        return
    }
    Write-ReleaseStatus "Waiting for main $Commit (v$version)."
    if ($Worker) { Wait-ForPush }
    Assert-LocalMain
    $lockPath=Join-Path $PSScriptRoot 'release.lock'
    $lock=[IO.FileStream]::new($lockPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::DeleteOnClose)
    Connect-ModLinkRelease
    # GitHub's commit API can briefly lag the push. Wait only for this exact
    # transition. A different tip is never a reason to build a different commit.
    if ($Worker) {
        foreach ($seconds in 1,2,4,8) {
            if ((Invoke-ModLinkApi '/commits/main').sha -cne $Previous) { break }
            Start-Sleep -Seconds $seconds
        }
    }
    $needed=Test-ModLinkTarget $Commit $version
    $script:releaseHeaders=$null
    if (!$needed) { Write-ReleaseStatus "v$version is already published at $Commit."; return }
    Write-ReleaseStatus "GitHub accepted $Commit. Building and testing v$version."
    $parent=[IO.Directory]::CreateDirectory((Join-Path $root '.local'))
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked build folder.' }
    $work=(New-Item -ItemType Directory -Path (Join-Path $parent.FullName ('r'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
    Build-ModLinkRelease $work
    Assert-LocalMain
    Connect-ModLinkRelease
    Publish-ModLinkRelease $Commit $version (Join-Path $work 'out')
    $script:releaseHeaders=$null
    Write-ReleaseStatus "Checking anonymous downloads for v$version."
    $verifier=Join-Path $work 'out\Tests.exe'
    for ($attempt=1; $attempt -le 3; $attempt++) {
        & $verifier --verify-published-update
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -eq 3) { throw 'Release published but public verification failed. Inspect GitHub.' }
        Start-Sleep -Seconds 5
    }
    Write-ReleaseStatus "Published and verified https://github.com/ryan-reshadi/ModLink/releases/tag/v$version"
} catch {
    Write-ReleaseStatus ("ERROR: "+$_.Exception.Message)
    throw
} finally {
    $script:releaseHeaders=$null
    if ($lock) { $lock.Dispose() }
    if ($work -and [IO.Path]::GetDirectoryName($work) -ceq (Join-Path $root '.local') -and
        [IO.Path]::GetFileName($work) -cmatch '^r[0-9a-f]{8}$' -and
        !((Get-Item -LiteralPath $work -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Get-ChildItem -LiteralPath $work -Recurse -Force -Attributes ReparsePoint)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
