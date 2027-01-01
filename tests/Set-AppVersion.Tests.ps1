# Exercise the helper in an isolated tree. Never edit the application's version.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $root ('out\version-' + [guid]::NewGuid().ToString('N'))
$scripts = [IO.Directory]::CreateDirectory((Join-Path $fixture 'scripts')).FullName
$src = [IO.Directory]::CreateDirectory((Join-Path $fixture 'src')).FullName
$docs = [IO.Directory]::CreateDirectory((Join-Path $fixture 'docs')).FullName
$helper = Join-Path $scripts 'Set-AppVersion.ps1'
$file = Join-Path $src 'AssemblyInfo.cs'
$readme = Join-Path $fixture 'README.md'
$player = Join-Path $docs 'PLAYER.md'
$guides = @($readme,$player)
function New-TestSource([string]$Value) {
    return (@(
        '// Other text 0.3.9 stays intact.'
        ('[assembly: AssemblyVersion("{0}.0")]' -f $Value)
        ('[assembly: AssemblyFileVersion("{0}.0")]' -f $Value)
        ('[assembly: AssemblyInformationalVersion("{0}")]' -f $Value)
    ) -join [Environment]::NewLine)
}
function New-TestGuide([string]$Path,[string]$Value) {
    $base = 'https://github.com/ryan-reshadi/ModLink/releases'
    $link = "($base/download/v$Value/ModLink-portable.zip)"
    if ($Path -eq $readme) {
        return "**[Download ModLink for Windows]($base/latest/download/ModLink-Setup.exe)** [Portable ZIP]$link`r`n[Previous release]($base/tag/v0.3.9)`r`n"
    }
    return "Keep 0.3.9 in this text.`nExtract the [portable ZIP]$link into a writable folder."
}
function Set-TestVersion([string]$Value) {
    [IO.File]::WriteAllText($file, (New-TestSource $Value))
    foreach ($path in $guides) { [IO.File]::WriteAllText($path, (New-TestGuide $path $Value)) }
}
function Get-FixtureHashes {
    return (Get-FileHash -LiteralPath @($file,$readme,$player)).Hash -join ','
}
function Assert-VersionRejected([string]$Value) {
    $before = Get-FixtureHashes
    try { & $helper $Value | Out-Null }
    catch {
        if ((Get-FixtureHashes) -cne $before) { throw "Failed update wrote to the fixture." }
        return
    }
    throw "Accepted invalid update to $Value"
}
try {
    [IO.File]::Copy((Join-Path $root 'scripts\Set-AppVersion.ps1'), $helper)
    Set-TestVersion '0.3.9'
    $beforePreview = Get-FixtureHashes
    & $helper patch -WhatIf | Out-Null
    if ((Get-FixtureHashes) -cne $beforePreview) { throw 'Preview changed the fixture.' }
    $steps = [ordered]@{patch='0.3.10'; minor='0.4.0'; major='1.0.0'; '2.12.105'='2.12.105'}
    foreach ($step in $steps.Keys) {
        & $helper $step | Out-Null
        if ([IO.File]::ReadAllText($file) -cne (New-TestSource $steps[$step])) { throw "Wrong result for $step" }
        foreach ($path in $guides) {
            if ([IO.File]::ReadAllText($path) -cne (New-TestGuide $path $steps[$step])) { throw "Wrong link or unrelated edit in $path for $step" }
        }
    }
    foreach ($invalid in '1.0.0','2.12.105','3.0','3.0.0.0','03.0.0','3.0.0-beta','65535.0.0') {
        Assert-VersionRejected $invalid
    }
    foreach ($path in $guides) {
        $current = New-TestGuide $path '2.12.105'
        [IO.File]::WriteAllText($path, (New-TestGuide $path '2.12.104'))
        Assert-VersionRejected patch
        [IO.File]::WriteAllText($path, "$current`n$current")
        Assert-VersionRejected patch
        [IO.File]::WriteAllText($path, $current)
    }
    # Simulate a locked final destination after both guide edits have landed.
    $locked = [IO.File]::OpenRead($file)
    try { Assert-VersionRejected patch } finally { $locked.Dispose() }
    Set-TestVersion '1.0.65534'
    Assert-VersionRejected patch
    [IO.File]::AppendAllText($file, [Environment]::NewLine + (New-TestSource '1.2.3'))
    Assert-VersionRejected major
    Write-Output 'App version checks passed: 19'
} finally {
    [IO.File]::Delete($helper)
    [IO.File]::Delete($file)
    foreach ($path in $guides) { [IO.File]::Delete($path) }
    [IO.Directory]::Delete($docs)
    [IO.Directory]::Delete($scripts)
    [IO.Directory]::Delete($src)
    [IO.Directory]::Delete($fixture)
}
