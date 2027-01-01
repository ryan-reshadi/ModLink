# Exercise the real setup sections with compile-time redirection. Never run
# the shipping installer or launch ModLink against a developer's account.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Compiler, [Parameter(Mandatory)][version]$Version)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root 'out'
$id=[guid]::NewGuid().ToString('N')
$fixture=Join-Path $out "setup $id"
$reg="HKCU:\Software\ModLinkSetupTest-$id"
$setup=Join-Path $fixture 'ModLink-Setup.exe'
$folder=Join-Path $fixture 'Programs\ModLink'
$app=Join-Path $folder 'ModLink.exe'
$uninstall=Join-Path $folder 'Uninstall.exe'
$desktop=Join-Path $fixture 'Desktop\ModLink.lnk'
$menu=Join-Path $fixture 'Start Menu\ModLink.lnk'
$expected=(Get-FileHash -LiteralPath (Join-Path $out 'ModLink.exe')).Hash
$checks=0
function Assert-Setup([bool]$Condition,[string]$Label) {
    if (!$Condition) { throw "ModLink Setup check failed: $Label" }
    $script:checks++
}
function Invoke-TestSetup([string]$File,[switch]$Reject) {
    $process=Start-Process -FilePath $File -ArgumentList '/S' -WorkingDirectory $fixture -WindowStyle Hidden -PassThru -Wait
    Assert-Setup (($process.ExitCode -eq 0) -ne $Reject.IsPresent) "unexpected exit code $($process.ExitCode) from $File"
}
function Assert-Shortcut([string]$File) {
    Assert-Setup (Test-Path -LiteralPath $File -PathType Leaf) "missing $File"
    $link=$shell.CreateShortcut($File)
    Assert-Setup ($link.TargetPath -eq $app -and !$link.Arguments -and $link.WorkingDirectory -eq $folder) 'shortcut target or working directory'
    Assert-Setup ($link.IconLocation -replace ',\s*0$','' -eq $app) 'shortcut icon'
}
if ($fixture.Contains('$') -or (Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $fixture) -or
    ((Get-Item -LiteralPath $out).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid setup test location.' }
$null=New-Item -Path $fixture -ItemType Directory
try {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $desktop))
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $menu))
    $shell=New-Object -ComObject WScript.Shell
    & $Compiler /NOCONFIG /V2 /WX "/DAPP_VERSION=$Version" "/DFIXTURE=$fixture" "/DTEST_ID=$id" (Join-Path $root 'src\Setup.nsi')
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Fixture setup build failed.' }

    [void][IO.Directory]::CreateDirectory($folder)
    [IO.File]::WriteAllText($uninstall,'unrelated')
    Invoke-TestSetup $setup -Reject
    Assert-Setup ([IO.File]::ReadAllText($uninstall) -ceq 'unrelated' -and !(Test-Path -LiteralPath $app)) 'foreign file protected'
    [IO.File]::Delete($uninstall)
    Invoke-TestSetup $setup
    Assert-Setup ((Get-FileHash -LiteralPath $app).Hash -ceq $expected) 'installed bytes'
    Assert-Shortcut $desktop
    Assert-Shortcut $menu
    $entry=Get-ItemProperty -LiteralPath $reg
    Assert-Setup ($entry.DisplayName -ceq 'ModLink' -and $entry.DisplayVersion -ceq $Version.ToString()) 'installed app name and version'
    Assert-Setup ($entry.InstallLocation -eq $folder -and $entry.UninstallString -eq ('"'+$uninstall+'"') -and
        $entry.QuietUninstallString -eq ('"'+$uninstall+'" /S')) 'uninstall registration'

    # Rerunning setup repairs deleted shortcuts and does not duplicate others.
    [IO.File]::Delete($desktop)
    Invoke-TestSetup $setup
    Assert-Shortcut $desktop
    Assert-Setup (@(Get-ChildItem -LiteralPath $fixture -Filter '*.lnk' -Recurse).Count -eq 2) 'duplicate shortcuts'
    $hold=[IO.File]::OpenRead($app)
    try { Invoke-TestSetup $setup -Reject } finally { $hold.Dispose() }
    Assert-Setup ((Get-FileHash -LiteralPath $app).Hash -ceq $expected) 'locked app preserved'
    [IO.File]::WriteAllText("$app.modlink-update",'pending')
    Invoke-TestSetup $setup -Reject
    Assert-Setup ([IO.File]::ReadAllText("$app.modlink-update") -ceq 'pending') 'pending update preserved'
    [IO.File]::Delete("$app.modlink-update")

    $other=Join-Path $folder 'keep.txt'
    [IO.File]::WriteAllText($other,'keep')
    $link=$shell.CreateShortcut($desktop)
    $link.TargetPath=$other
    $link.Save()
    Invoke-TestSetup $setup
    $alternate=Join-Path $fixture 'Desktop\ModLink (installed).lnk'
    Assert-Shortcut $alternate
    Invoke-TestSetup $uninstall
    foreach ($file in @($app,$uninstall,$menu,$alternate,$reg)) {
        Assert-Setup (!(Test-Path -LiteralPath $file)) "uninstall left $file"
    }
    Assert-Setup ($shell.CreateShortcut($desktop).TargetPath -eq $other -and [IO.File]::ReadAllText($other) -ceq 'keep') 'unrelated files and links'
    [IO.File]::Delete($desktop)
    [IO.File]::Delete($other)
    Invoke-TestSetup $setup
    Invoke-TestSetup $uninstall
    Assert-Setup (!(Test-Path -LiteralPath $folder) -and !(Test-Path -LiteralPath $desktop) -and
        !(Test-Path -LiteralPath $menu) -and !(Test-Path -LiteralPath $reg)) 'clean uninstall'
    Write-Host "Windows setup checks passed: $checks"
} finally {
    if (Test-Path -LiteralPath $reg) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey("Software\ModLinkSetupTest-$id") }
    if ([IO.Path]::GetDirectoryName($fixture) -ceq $out -and [IO.Path]::GetFileName($fixture) -cmatch '^setup [0-9a-f]{32}$' -and
        !((Get-Item -LiteralPath $fixture -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Get-ChildItem -LiteralPath $fixture -Recurse -Force -Attributes ReparsePoint)) {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
