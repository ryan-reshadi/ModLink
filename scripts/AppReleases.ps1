# Repository-local setup and recovery for ModLink releases on Windows.
[CmdletBinding(DefaultParameterSetName='Status')]
param(
    [Parameter(Mandatory,ParameterSetName='Enable')][switch]$Enable,
    [Parameter(Mandatory,ParameterSetName='Disable')][switch]$Disable,
    [Parameter(Mandatory,ParameterSetName='Retry')][switch]$Retry,
    [Parameter(Mandatory,ParameterSetName='Check')][switch]$Check,
    [Parameter(ParameterSetName='Status')][switch]$Status
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $git=Join-Path $root '.git'
    if (!(Test-Path -LiteralPath $git -PathType Container)) { throw 'Use the primary ModLink checkout.' }
    $folder=Join-Path $git 'modlink-release'
    $hook=Join-Path $git 'hooks\pre-push'
    $source=Join-Path $PSScriptRoot 'release'
    $runner=Join-Path $folder 'Run.ps1'
    $log=Join-Path $folder 'last.log'
    $installed=Test-Path -LiteralPath $hook
    $managed=$installed -and (Test-Path -LiteralPath "$folder\hook.sha256") -and
        (Get-FileHash -LiteralPath $hook).Hash -ceq (Get-Content -LiteralPath "$folder\hook.sha256" -Raw).Trim()

    if ($Enable -or $Disable) {
        if (git config --get core.hooksPath) { throw 'A custom Git hooks directory is configured. Existing hooks left untouched.' }
        foreach ($path in @($git,(Join-Path $git 'hooks'),$folder,$hook)) {
            if ((Test-Path -LiteralPath $path) -and ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Refusing to change a linked Git hook path.'
            }
        }
        if ($installed -and !$managed) { throw 'This checkout has a different pre-push hook. Kept it intact.' }
        if ($Disable) {
            if ($managed) { Remove-Item -LiteralPath $hook }
            Write-Host 'ModLink automatic releases disabled in this checkout.'
            return
        }
        if ((git remote get-url --push origin) -cne 'https://github.com/ryan-reshadi/ModLink.git' -or
            (git remote get-url origin) -cne 'https://github.com/ryan-reshadi/ModLink.git' -or
            (git symbolic-ref --quiet HEAD) -cne 'refs/heads/main') { throw 'Use the official ModLink checkout on main.' }
        if ((git config --get core.logAllRefUpdates) -eq 'false' -or
            (git config --get-all remote.origin.fetch) -notcontains '+refs/heads/*:refs/remotes/origin/*') {
            throw 'The worker requires Git tracking refs and reflogs.'
        }
        $pin=Join-Path $root 'src\UpdateKey.txt'
        if (!(Test-Path -LiteralPath $pin -PathType Leaf)) { throw 'Missing public app update key.' }
        & (Join-Path $PSScriptRoot 'Sign-AppUpdate.ps1') -Initialize
        # Install a private snapshot. Checking out a branch cannot change this hook.
        $null=[IO.Directory]::CreateDirectory($folder)
        $null=[IO.Directory]::CreateDirectory((Join-Path $git 'hooks'))
        foreach ($name in 'GitHub.ps1','Run.ps1') {
            Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $folder $name) -Force
        }
        [IO.File]::WriteAllText("$folder\key.sha256",(Get-FileHash -LiteralPath $pin).Hash)
        $contents=[IO.File]::ReadAllText((Join-Path $source 'pre-push')).Replace([string][char]13,'')
        [IO.File]::WriteAllText($hook,$contents,[Text.Encoding]::ASCII)
        [IO.File]::WriteAllText("$folder\hook.sha256",(Get-FileHash -LiteralPath $hook).Hash)
        Write-Host 'Automatic releases enabled for version bumps pushed from this checkout to origin/main.'
        return
    }
    if ($Check -or $Retry) {
        if (!$managed) { throw 'Enable automatic releases in this checkout first.' }
        $mode=if ($Check) { '-Check' } else { '-Retry' }
        & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File $runner $mode
        if ($LASTEXITCODE -ne 0) { throw 'Release command failed.' }
        return
    }
    Write-Host "ModLink release hook enabled: $managed"
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 18 }
} finally { Pop-Location }
