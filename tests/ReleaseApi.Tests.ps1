# Offline GitHub release rehearsal. No network, credentials or signing keys.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\release\GitHub.ps1')
$fixture = Join-Path $root ('out\release-' + [guid]::NewGuid().ToString('N'))
$files = @('ModLink-Setup.exe','ModLink-portable.zip','ModLink-update.json')
$sourceCommit = 'a' * 40
$otherCommit = 'b' * 40
$checks = 0

# Exercise the upload allowlist before replacing the API helper with a fake.
function Invoke-RestMethod {
    param($Uri, $Method, $InFile, $ContentType)
    if ($Uri -cne 'https://uploads.github.com/repos/ryan-reshadi/ModLink/releases/123/assets?name=ModLink-Setup.exe' -or
        $Method -cne 'POST' -or $InFile -cne 'ModLink-Setup.exe' -or $ContentType -cne 'application/octet-stream') {
        throw 'Unexpected setup upload request'
    }
    return 'accepted'
}
if ((Invoke-ModLinkApi '/releases/123' POST -File 'ModLink-Setup.exe') -cne 'accepted') { throw 'Setup upload rejected' }
$checks++
foreach ($unexpected in 'ModLink.exe','modlink-setup.exe') {
    try {
        Invoke-ModLinkApi '/releases/123' POST -File $unexpected
        throw 'Unexpected file allowed'
    } catch {
        if ($_.Exception.Message -cne 'Unexpected asset upload.') { throw }
    }
    $checks++
}

function Reset-Fixture([string]$Fault='') {
    $script:fake = @{
        Fault=$Fault; HeadReads=0; Created=0; Uploaded=@(); Patches=0; Reviewed=$false
        Draft=$null; Latest='v0.3.9'; Tag=$null
    }
}

function Invoke-ModLinkApi {
    param([string]$Path, [string]$Method='GET', [hashtable]$Body, [string]$File, [switch]$AllowMissing)
    switch -Exact ("$Method $Path") {
        'GET /commits/main' {
            $fake.HeadReads++
            if ($fake.Fault -eq 'moved' -and $fake.HeadReads -gt 1) { return @{sha=$otherCommit} }
            return @{sha=$sourceCommit}
        }
        'GET /releases/latest' { return @{tag_name=$fake.Latest; draft=$false; prerelease=$false} }
        'GET /git/ref/tags/v0.3.10' {
            if ($fake.Tag) { return @{object=@{sha=$fake.Tag}} }
            if (!$AllowMissing) { throw 'Missing tag' }
            return
        }
        'GET /releases?per_page=100' { return $fake.Draft }
        'POST /releases' {
            if (!$Body.draft -or $Body.prerelease -or $Body.target_commitish -cne $sourceCommit -or
                $Body.tag_name -cne 'v0.3.10' -or $fake.Draft) { throw 'Unexpected draft request' }
            $fake.Created++
            $fake.Draft = [pscustomobject]($Body + @{
                id=123; assets=@()
                upload_url='https://uploads.github.com/repos/ryan-reshadi/ModLink/releases/123/assets{?name,label}'
            })
            return $fake.Draft
        }
        'POST /releases/123' {
            $assetName = [IO.Path]::GetFileName($File)
            if ($assetName -cnotin $files -or $assetName -cin $fake.Uploaded) { throw 'Unexpected upload' }
            if ($fake.Fault -eq 'interrupt' -and $fake.Uploaded.Count) { throw 'Interrupted upload' }
            $receipt = [pscustomobject]@{
                name=$assetName; state='uploaded'; size=(Get-Item -LiteralPath $File).Length
                digest=('sha256:'+(Get-FileHash -LiteralPath $File).Hash.ToLowerInvariant())
            }
            if ($fake.Fault -eq 'digest') { $receipt.digest='sha256:invalid' }
            $fake.Draft.assets += $receipt
            $fake.Uploaded += $assetName
            return $receipt
        }
        'GET /releases/123' {
            $fake.Reviewed=$true
            switch ($fake.Fault) {
                'extra' { $fake.Draft.assets += [pscustomobject]@{name='extra.txt'} }
                'missing' { $fake.Draft.assets = @($fake.Draft.assets | Where-Object name -cne 'ModLink-Setup.exe') }
                'changed' { ($fake.Draft.assets | Where-Object name -ceq 'ModLink-Setup.exe').digest='sha256:changed' }
            }
            return $fake.Draft
        }
        'PATCH /releases/123' {
            $fake.Patches++
            if (!$fake.Reviewed -or $fake.HeadReads -lt 2 -or $fake.Draft.assets.Count -ne $files.Count -or
                $Body.draft -ne $false -or $Body.prerelease -ne $false -or $Body.make_latest -cne 'true') {
                throw 'Early or incorrect publish request'
            }
            $fake.Latest=$fake.Draft.tag_name
            $fake.Tag=$sourceCommit
            $fake.Draft.draft=$false
            return $fake.Draft
        }
        default { throw "Unexpected test request $Method $Path" }
    }
}

function Invoke-Rehearsal { Publish-ModLinkRelease $sourceCommit ([version]'0.3.10') $fixture 6>$null }
function Assert-Blocked([string]$Reason) {
    $passed=$false
    try { Invoke-Rehearsal }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        $passed=$true
    }
    if (!$passed -or $fake.Patches) { throw "Release was not blocked before PATCH for $Reason" }
    $script:checks++
}
function Assert-Published {
    if ($fake.Patches -ne 1 -or $fake.Created -ne 1 -or $fake.Uploaded.Count -ne $files.Count -or
        $fake.Latest -cne 'v0.3.10' -or $fake.Tag -cne $sourceCommit) { throw 'Incorrect release state' }
    $download='https://github.com/ryan-reshadi/ModLink/releases/download/v0.3.10'
    if (!$fake.Draft.body.StartsWith("**[Download ModLink for Windows]($download/ModLink-Setup.exe)**")) {
        throw 'The installer must be the primary download'
    }
    foreach ($name in 'ModLink-Setup.exe','ModLink-portable.zip') {
        $hash=(Get-FileHash -LiteralPath (Join-Path $fixture $name)).Hash.ToLowerInvariant()
        if (!$fake.Draft.body.Contains("($download/$name)") -or !$fake.Draft.body.Contains("$name SHA-256 $hash")) {
            throw "Missing download or checksum for $name"
        }
    }
    $script:checks++
}

[void][IO.Directory]::CreateDirectory($fixture)
try {
    foreach ($filename in $files) { [IO.File]::WriteAllText((Join-Path $fixture $filename), "fixture $filename") }
    Reset-Fixture
    Invoke-Rehearsal
    Assert-Published
    Invoke-Rehearsal
    Assert-Published
    Reset-Fixture interrupt
    Assert-Blocked 'Interrupted upload'
    $fake.Fault=''
    Invoke-Rehearsal
    Assert-Published
    Reset-Fixture digest
    Assert-Blocked 'differs from the local build'
    Reset-Fixture changed
    Assert-Blocked 'differs from the local build'
    Reset-Fixture extra
    Assert-Blocked 'Unexpected asset'
    Reset-Fixture missing
    Assert-Blocked 'incomplete'
    Reset-Fixture moved
    Assert-Blocked 'main moved'
    Reset-Fixture
    $fake.Tag=$otherCommit
    Assert-Blocked 'already exists'
    Reset-Fixture
    $fake.Latest='v0.4.0'
    Assert-Blocked 'downgrade'
    Reset-Fixture interrupt
    Assert-Blocked 'Interrupted upload'
    $fake.Draft.target_commitish=$otherCommit
    Assert-Blocked 'does not match'
    Write-Output "Offline GitHub release checks passed: $checks"
} finally {
    foreach ($filename in $files) { [IO.File]::Delete((Join-Path $fixture $filename)) }
    [IO.Directory]::Delete($fixture)
}
