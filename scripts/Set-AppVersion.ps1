# Usage: .\scripts\Set-AppVersion.ps1 patch   (or minor, major, 0.4.1)
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory,Position=0)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$file = Join-Path $root 'src\AssemblyInfo.cs'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$source = $utf8.GetString([IO.File]::ReadAllBytes($file))

function ConvertTo-AppVersion([string]$Value) {
    $parsed = [version]::new()
    if (![version]::TryParse($Value, [ref]$parsed) -or $parsed.Build -lt 0 -or
        $parsed.Revision -ne -1 -or $parsed.ToString() -cne $Value -or
        $parsed.Major -gt 65534 -or $parsed.Minor -gt 65534 -or $parsed.Build -gt 65534) {
        throw "Expected patch, minor, major or X.Y.Z with components from 0 to 65534."
    }
    return $parsed
}

$fields = @{}
foreach ($name in 'AssemblyVersion','AssemblyFileVersion','AssemblyInformationalVersion') {
    $found = [regex]::Matches($source, '(?m)^\[assembly: ' + $name + '\("([^"]*)"\)\]\r?$')
    if ($found.Count -ne 1) { throw "Expected exactly one $name in AssemblyInfo.cs." }
    $fields[$name] = $found[0].Groups[1]
}
$old = ConvertTo-AppVersion $fields.AssemblyInformationalVersion.Value
if ($fields.AssemblyVersion.Value -cne "$old.0" -or $fields.AssemblyFileVersion.Value -cne "$old.0") {
    throw 'The three existing version attributes disagree.'
}

$next = switch ($Version) {
    'patch' { '{0}.{1}.{2}' -f $old.Major, $old.Minor, ($old.Build+1) }
    'minor' { '{0}.{1}.0' -f $old.Major, ($old.Minor+1) }
    'major' { '{0}.0.0' -f ($old.Major+1) }
    default { $Version }
}
$next = ConvertTo-AppVersion $next
if ($next -le $old) { throw "Choose a version newer than $old." }
# Edit from the end so changing a component's width keeps earlier offsets valid.
$updated = $source
foreach ($field in $fields.Values | Sort-Object Index -Descending) {
    $value = if ($field.Value -ceq $old.ToString()) { "$next" } else { "$next.0" }
    $updated = $updated.Remove($field.Index, $field.Length).Insert($field.Index, $value)
}
# GitHub's latest redirect can still serve the last ZIP after publication.
# Keep both public links on the same tagged asset as the release notes.
$download = 'https://github.com/ryan-reshadi/ModLink/releases/download'
$oldLink = "($download/v$old/ModLink-portable.zip)"
$newLink = "($download/v$next/ModLink-portable.zip)"
$changes = [ordered]@{}
foreach ($doc in 'README.md','docs\PLAYER.md') {
    $path = Join-Path $root $doc
    $text = $utf8.GetString([IO.File]::ReadAllBytes($path))
    $index = $text.IndexOf($oldLink,[StringComparison]::Ordinal)
    if ($index -lt 0 -or $index -ne $text.LastIndexOf($oldLink,[StringComparison]::Ordinal)) {
        throw "Expected one portable ZIP link for v$old in $doc."
    }
    $changes[$path] = @{Before=$text; After=$text.Replace($oldLink,$newLink)}
}
$changes[$file] = @{Before=$source; After=$updated}
if (!$PSCmdlet.ShouldProcess('README.md, docs/PLAYER.md and src/AssemblyInfo.cs', "Change ModLink from $old to $next")) { return }

# Stage every file before committing any changes. Keep the assembly version
# last so a failed documentation write cannot trigger a new release.
$suffix = [guid]::NewGuid().ToString('N')
$written = @()
try {
    foreach ($path in $changes.Keys) {
        [IO.File]::WriteAllBytes("$path.$suffix.tmp", $utf8.GetBytes($changes[$path].After))
    }
    foreach ($path in $changes.Keys) {
        if ($utf8.GetString([IO.File]::ReadAllBytes($path)) -cne $changes[$path].Before) {
            throw "$path changed during the update."
        }
        [IO.File]::Replace("$path.$suffix.tmp", $path, "$path.$suffix.bak")
        $written += $path
    }
} catch {
    foreach ($path in $written) {
        if ($utf8.GetString([IO.File]::ReadAllBytes($path)) -ceq $changes[$path].After) {
            [IO.File]::Replace("$path.$suffix.bak", $path, [System.Management.Automation.Language.NullString]::Value)
        } else {
            Write-Warning "Concurrent edit preserved. Original saved in $path.$suffix.bak."
        }
    }
    throw
} finally {
    foreach ($path in $changes.Keys) { [IO.File]::Delete("$path.$suffix.tmp") }
}
foreach ($path in $written) { [IO.File]::Delete("$path.$suffix.bak") }
Write-Output "ModLink $old -> $next"
