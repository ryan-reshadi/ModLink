# Opt-in integration test. Two private, disposable Git repositories, test-only
# signing key, fake GitHub upload target. No real hooks, credentials or network.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$local=[IO.Directory]::CreateDirectory((Join-Path $root '.local'))
if ($local.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked test root' }
$temp=(New-Item -ItemType Directory -Path (Join-Path $local.FullName ('h'+[guid]::NewGuid().ToString('N').Substring(0,5)))).FullName
$repo=Join-Path $temp 'w'
$remote='../fake.git'
function Invoke-TestGit {
    & git.exe @args
    if ($LASTEXITCODE -ne 0) { throw "Fixture Git command failed: $args" }
}
function Save-TestFile([string]$Relative,[string]$Content) {
    $path=Join-Path $repo $Relative
    [IO.File]::WriteAllText($path,$Content,[Text.UTF8Encoding]::new($false))
}
function Edit-TestFile([string]$Relative,[string]$Before,[string]$After) {
    $inputText=[IO.File]::ReadAllText((Join-Path $repo $Relative))
    if (!$inputText.Contains($Before)) { throw "Missing fixture substitution in $Relative." }
    Save-TestFile $Relative ($inputText.Replace($Before,$After))
}

$priorNsis=$env:MODLINK_NSIS_DIR
Push-Location -LiteralPath $temp
try {
    if (!$priorNsis -and (Test-Path -LiteralPath "$root\.local\nsis-3.13\Bin\makensis.exe")) {
        $env:MODLINK_NSIS_DIR=Join-Path $root '.local\nsis-3.13'
    }
    Invoke-TestGit init -q --bare fake.git
    Invoke-TestGit init -q -b main w
    Set-Location -LiteralPath $repo
    Invoke-TestGit config user.email test@example.invalid
    Invoke-TestGit config user.name Fixture
    Invoke-TestGit config commit.gpgsign false
    Invoke-TestGit config core.autocrlf false
    Invoke-TestGit remote add origin $remote
    foreach ($name in @('build.ps1','src','tests','scripts','.gitattributes','README.md')) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $repo -Recurse
    }
    $guides=[IO.Directory]::CreateDirectory((Join-Path $repo 'docs')).FullName
    Copy-Item -LiteralPath (Join-Path $root 'docs\PLAYER.md') -Destination $guides
    foreach ($script in @('scripts\AppReleases.ps1','scripts\release\pre-push','scripts\release\Run.ps1')) {
        Edit-TestFile $script 'https://github.com/ryan-reshadi/ModLink.git' $remote
    }
    Edit-TestFile 'scripts\release\Run.ps1' '--verify-published-update' '--verify-update'
    # Substitute an ephemeral key in this fixture before it is committed. The real
    # sign/verify format and the public client update code run unchanged.
    $rsa=[Security.Cryptography.RSACng]::new(3072)
    try {
        Save-TestFile 'src\UpdateKey.txt' ([Convert]::ToBase64String($rsa.ExportParameters($false).Modulus))
        $key=[Convert]::ToBase64String($rsa.Key.Export([Security.Cryptography.CngKeyBlobFormat]::GenericPrivateBlob))
        [IO.File]::WriteAllText((Join-Path $temp 'fixture.bin'),$key)
    } finally { $rsa.Dispose() }
    $sign=Get-Content -LiteralPath scripts\Sign-AppUpdate.ps1 -Raw
    $idx=$sign.IndexOf('$keyName =')
    $end=$sign.IndexOf('try {'+[char]10+'    $rsa =')
    if ($idx -lt 0 -or $end -lt 0) { throw 'Unexpected signing script' }
    $mockKey=@'
$pin=Join-Path $root 'src\UpdateKey.txt'
$key=[CngKey]::Import([Convert]::FromBase64String([IO.File]::ReadAllText('FIXTURE_KEY')), [CngKeyBlobFormat]::GenericPrivateBlob)
'@
    $sign=$sign.Substring(0,$idx)+$mockKey.Replace('FIXTURE_KEY',(Join-Path $temp 'fixture.bin'))+[char]10+$sign.Substring($end)
    $sign=$sign.Replace('$key.ExportPolicy -ne [CngExportPolicies]::None','$false')
    if ($sign.Contains('Open($keyName') -or $sign.Contains('ModLink.AppUpdates.v1')) { throw 'Live signer in test' }
    Save-TestFile 'scripts\Sign-AppUpdate.ps1' $sign
    Save-TestFile 'scripts\release\GitHub.ps1' @'
function Connect-ModLinkRelease {}
function Invoke-ModLinkApi($Path) {
    if ($env:PSModulePath -cne [IO.Path]::Combine($PSHOME,'Modules')) {
        throw 'The release worker inherited module paths from the pushing shell.'
    }
    if ($Path -cne '/commits/main') { throw 'Unexpected GitHub lookup in test' }
    return @{sha=(git --git-dir=../fake.git rev-parse refs/heads/main)}
}
function Test-ModLinkTarget($Sha,$Version) {
    if ((git --git-dir=../fake.git rev-parse refs/heads/main) -cne $Sha) { throw 'Wrong remote commit' }
    return $true
}
function Publish-ModLinkRelease($Sha,$Version,$Output) {
    if (!(Test-ModLinkTarget $Sha $Version)) { throw 'Wrong target' }
    $link="(https://github.com/ryan-reshadi/ModLink/releases/download/v$Version/ModLink-portable.zip)"
    foreach ($guide in 'README.md','docs/PLAYER.md') {
        $content=(git show "$($Sha):$guide") -join [char]10
        if ($LASTEXITCODE -ne 0 -or [regex]::Matches($content,[regex]::Escape($link)).Count -ne 1) {
            throw "Expected one current portable download link in committed $guide"
        }
    }
    foreach ($file in 'ModLink-Setup.exe','ModLink-portable.zip','ModLink-update.json') {
        if ((Get-Item -LiteralPath (Join-Path $Output $file)).Length -le 0) { throw "Missing release file $file" }
    }
    Set-Content -LiteralPath '.git\fixture.tag' -Value "v$Version $Sha"
}
'@
    Invoke-TestGit add .
    Invoke-TestGit commit -q -m Base
    Invoke-TestGit push -q origin main
    Save-TestFile '.git\hooks\pre-push' '# existing hook'
    $refused=$false
    try { & .\scripts\AppReleases.ps1 -Enable }
    catch { if ($_.Exception.Message -match 'different pre-push hook') { $refused=$true } else { throw } }
    if (!$refused) { throw 'Existing hook was not respected' }
    [IO.File]::Delete((Join-Path $repo '.git\hooks\pre-push'))
    & .\scripts\AppReleases.ps1 -Enable
    Invoke-TestGit commit --allow-empty -q -m Ordinary
    Invoke-TestGit push -q origin main
    $log=Join-Path $repo '.git\modlink-release\last.log'
    if (Test-Path $log) { throw 'An ordinary push started a release.' }
    & .\scripts\Set-AppVersion.ps1 patch
    Invoke-TestGit add -- src/AssemblyInfo.cs README.md docs/PLAYER.md
    Invoke-TestGit commit -q -m Bump
    $sha=Invoke-TestGit rev-parse HEAD
    Invoke-TestGit push -q origin main:refs/heads/other
    if (Test-Path $log) { throw 'A different branch started a release.' }
    # A working-tree edit must not be part of the release.
    Save-TestFile 'src\AssemblyInfo.cs' 'uncommitted and deliberately invalid'
    Invoke-TestGit push -q origin main:main
    $endTime=[DateTime]::UtcNow.AddMinutes(5)
    do {
        Start-Sleep -Seconds 2
        $record=if (Test-Path $log) { Get-Content -LiteralPath $log -Raw } else { '' }
        if ($record -match 'ERROR:') { throw $record }
        if ($record -match 'Published and verified') { break }
    } while ([DateTime]::UtcNow -lt $endTime)
    if ($record -notmatch 'Published and verified' -or (Get-Content '.git\fixture.tag') -notlike "v* $sha") {
        throw "Fixture did not finish: $record"
    }
    & .\scripts\AppReleases.ps1 -Disable
    if (Test-Path .git\hooks\pre-push) { throw 'Disable failed' }
    Write-Output $record
    Write-Output 'Passed offline Git push, isolated build, test-key signing, verification and simulated publication.'
} finally {
    $env:MODLINK_NSIS_DIR=$priorNsis
    Pop-Location
    if ([IO.Path]::GetDirectoryName($temp) -ceq $local.FullName -and [IO.Path]::GetFileName($temp) -cmatch '^h[a-f0-9]{5}$' -and
        !((Get-Item -LiteralPath $temp -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Get-ChildItem -LiteralPath $temp -Recurse -Force -Attributes ReparsePoint)) {
        Remove-Item -LiteralPath $temp -Force -Recurse
    }
}
