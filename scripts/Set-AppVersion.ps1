# Usage: .\scripts\Set-AppVersion.ps1 patch   (or minor, major, 0.4.1)
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory,Position=0)][string]$Version)
$ErrorActionPreference = 'Stop'
$file = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\AssemblyInfo.cs'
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
if (!$PSCmdlet.ShouldProcess($file, "Change ModLink from $old to $next")) { return }

# Edit from the end so changing a component's width keeps earlier offsets valid.
$updated = $source
foreach ($field in $fields.Values | Sort-Object Index -Descending) {
    $value = if ($field.Value -ceq $old.ToString()) { "$next" } else { "$next.0" }
    $updated = $updated.Remove($field.Index, $field.Length).Insert($field.Index, $value)
}
$temp = "$file.$([guid]::NewGuid().ToString('N')).tmp"
try {
    [IO.File]::WriteAllBytes($temp, $utf8.GetBytes($updated))
    if ($utf8.GetString([IO.File]::ReadAllBytes($file)) -cne $source) { throw 'AssemblyInfo.cs changed during the update.' }
    # PowerShell binds $null to an empty path for string parameters.
    [IO.File]::Replace($temp, $file, [System.Management.Automation.Language.NullString]::Value)
} finally {
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
Write-Output "ModLink $old -> $next"
