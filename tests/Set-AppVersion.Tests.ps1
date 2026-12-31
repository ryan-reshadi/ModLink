# Exercise the helper in an isolated tree. Never edit the application's version.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $root ('out\version-' + [guid]::NewGuid().ToString('N'))
$scripts = [IO.Directory]::CreateDirectory((Join-Path $fixture 'scripts')).FullName
$src = [IO.Directory]::CreateDirectory((Join-Path $fixture 'src')).FullName
$helper = Join-Path $scripts 'Set-AppVersion.ps1'
$file = Join-Path $src 'AssemblyInfo.cs'
function New-TestSource([string]$Value) {
    return (@(
        '// Other text 0.3.9 stays intact.'
        ('[assembly: AssemblyVersion("{0}.0")]' -f $Value)
        ('[assembly: AssemblyFileVersion("{0}.0")]' -f $Value)
        ('[assembly: AssemblyInformationalVersion("{0}")]' -f $Value)
    ) -join [Environment]::NewLine)
}
function Assert-VersionRejected([string]$Value) {
    $before = [IO.File]::ReadAllText($file)
    try { & $helper $Value | Out-Null }
    catch {
        if ([IO.File]::ReadAllText($file) -cne $before) { throw "Failed update wrote to the fixture." }
        return
    }
    throw "Accepted invalid update to $Value"
}
try {
    [IO.File]::Copy((Join-Path $root 'scripts\Set-AppVersion.ps1'), $helper)
    [IO.File]::WriteAllText($file, (New-TestSource '0.3.9'))
    $steps = [ordered]@{patch='0.3.10'; minor='0.4.0'; major='1.0.0'; '2.12.105'='2.12.105'}
    foreach ($step in $steps.Keys) {
        & $helper $step | Out-Null
        if ([IO.File]::ReadAllText($file) -cne (New-TestSource $steps[$step])) { throw "Wrong result for $step" }
    }
    foreach ($invalid in '1.0.0','2.12.105','3.0','3.0.0.0','03.0.0','3.0.0-beta','65535.0.0') {
        Assert-VersionRejected $invalid
    }
    [IO.File]::WriteAllText($file, (New-TestSource '1.0.65534'))
    Assert-VersionRejected patch
    [IO.File]::AppendAllText($file, [Environment]::NewLine + (New-TestSource '1.2.3'))
    Assert-VersionRejected major
    Write-Output 'App version checks passed: 13'
} finally {
    [IO.File]::Delete($helper)
    [IO.File]::Delete($file)
    [IO.Directory]::Delete($scripts)
    [IO.Directory]::Delete($src)
    [IO.Directory]::Delete($fixture)
}
