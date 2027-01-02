[CmdletBinding()]
param([switch]$Test, [switch]$Package, [switch]$CoreOnly, [switch]$Official, [switch]$SignUpdate,
      [string]$GitHubClientId='', [string]$GitHubAppSlug='',
      [string]$RehearseProfile='', [string[]]$SharedPaths=@())
$ErrorActionPreference = 'Stop'
if ($SignUpdate) { $Official=$true; $Test=$true; $Package=$true }
if ($Official -and ($CoreOnly -or $PSBoundParameters.ContainsKey('GitHubClientId') -or $PSBoundParameters.ContainsKey('GitHubAppSlug'))) {
    throw 'Official builds use the standard ModLink desktop and GitHub registration.'
}
if ($SharedPaths.Count -and !$RehearseProfile) { throw 'SharedPaths requires RehearseProfile.' }
if ($RehearseProfile) {
    if ($CoreOnly) { throw 'A profile rehearsal requires the full application.' }
    $RehearseProfile = (Resolve-Path -LiteralPath $RehearseProfile).ProviderPath
    $profileRoot = $RehearseProfile.TrimEnd('\') + '\'
    $outputRoot = (Join-Path $PSScriptRoot 'out') + '\'
    if ($outputRoot.StartsWith($profileRoot,[StringComparison]::OrdinalIgnoreCase) -or $profileRoot.StartsWith($outputRoot,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The source profile must be separate from the build output.'
    }
}
Push-Location -LiteralPath $PSScriptRoot
$before = @{}
foreach ($name in 'DOTNET_CLI_HOME','DOTNET_NOLOGO','DOTNET_CLI_TELEMETRY_OPTOUT','TMP','TEMP') {
    $before[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
}
try {
$out = Join-Path $PSScriptRoot 'out'
New-Item -Path $out -ItemType Directory -Force | Out-Null
$sdk = Get-ChildItem -Directory 'C:\Program Files\dotnet\sdk' | Where-Object Name -Match '^\d+\.\d+\.\d+$' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk -or [version]$sdk.Name -lt [version]'6.0.100') { throw 'Install the .NET SDK 6 or newer.' }
$compiler = Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll'
$fx = 'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if (!(Test-Path -LiteralPath $fx)) { throw 'Install the .NET Framework 4.8 targeting pack.' }
$libs = 'mscorlib','System','System.Core','System.Security','System.Data','System.Xml','System.Xml.Linq','System.Runtime.Serialization','System.Web.Extensions','System.Net.Http','System.IO.Compression','System.IO.Compression.FileSystem','System.Windows.Forms','System.Drawing','WindowsBase','PresentationCore','PresentationFramework','System.Xaml','System.Configuration','System.Management','Microsoft.CSharp'
$libs += 'UIAutomationClient','UIAutomationTypes'
$refs = $libs | ForEach-Object { '/reference:' + (Join-Path $fx "$_.dll") }
$env:DOTNET_CLI_HOME = $out
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TMP = $out
$env:TEMP = $out
function Invoke-ModLinkCompiler([string[]]$FilesToBuild,[string[]]$Settings) {
    & dotnet $compiler /nologo /nostdlib+ /langversion:10 /deterministic+ /optimize+ /utf8output @refs @Settings @FilesToBuild
    if ($LASTEXITCODE -ne 0) { throw 'ModLink compilation failed.' }
}
$src = @(Get-ChildItem -Path src -Recurse -Filter '*.cs' -File | ForEach-Object FullName)
if ($CoreOnly) {
    $src = @('src/Contracts.cs','src/Policy.cs','src/Signing.cs','src/Publisher.cs','src/PublishRules.cs','src/BundleApprovals.cs','src/AssetBlocks.cs') | Where-Object { Test-Path -LiteralPath $_ }
    Invoke-ModLinkCompiler $src @('/target:library','/out:out/Core.dll')
    return
}
$visuals = @('/resource:src/Main.xaml,ModLink.Main.xaml','/resource:src/ModLink.ico,ModLink.ico')
# A local build or fork must never silently replace itself with our official release.
if ($Official) {
    $visuals += '/resource:src/UpdateKey.txt,ModLink.updateKey'
}
# These identify the public GitHub App. No user credential or client secret ships with ModLink.
if (!$PSBoundParameters.ContainsKey('GitHubClientId') -and !$PSBoundParameters.ContainsKey('GitHubAppSlug')) {
    $GitHubClientId='Iv23liapzIsyle9yAg7h'
    $GitHubAppSlug='modlink-publisher'
}
if ($GitHubClientId -or $GitHubAppSlug) {
    if ($GitHubClientId -cnotmatch '\A(?:Iv1\.[0-9a-fA-F]{16}|Iv23[A-Za-z0-9]{16})\z' -or $GitHubAppSlug -notmatch '\A[a-z0-9-]{1,100}\z') {
        throw 'Supply both the public GitHub App client ID (Iv1. or Iv23) and the app slug. Never supply a secret.'
    }
    Set-Content -LiteralPath (Join-Path $out 'client.txt') -Value $GitHubClientId -Encoding Ascii
    Set-Content -LiteralPath (Join-Path $out 'slug.txt') -Value $GitHubAppSlug -Encoding Ascii
    $visuals += @('/resource:out/client.txt,ModLink.client','/resource:out/slug.txt,ModLink.slug')
}
Invoke-ModLinkCompiler $src (@('/target:winexe','/main:ModLink.Program','/out:out/ModLink.exe','/win32icon:src/ModLink.ico') + $visuals)
$bytes = (Get-Item -LiteralPath out/ModLink.exe).Length
Write-Host "Built out\ModLink.exe ($bytes bytes)"
if ($Test -or $RehearseProfile) {
    $testSources = @(Get-ChildItem -Path tests -Filter '*.cs' -File | ForEach-Object FullName)
    Invoke-ModLinkCompiler ($src+$testSources) (@('/target:exe','/main:ModLink.TestProgram','/out:out/Tests.exe') + $visuals)
    if ($Test) {
        & "$out\Tests.exe"
        if ($LASTEXITCODE -ne 0) { throw 'ModLink tests failed.' }
    }
    if ($RehearseProfile) {
        & "$out\Tests.exe" --rehearse $RehearseProfile @SharedPaths
        if ($LASTEXITCODE -ne 0) { throw 'Offline profile rehearsal failed.' }
    }
}
if ($Package) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = Join-Path $out 'ModLink-portable.zip'
    $binary = Join-Path $out 'ModLink.exe'
    # Fixed ZIP metadata lets a retry reproduce a previously uploaded draft asset.
    $buffer = [IO.MemoryStream]::new()
    try {
        $writer = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            $entry = $writer.CreateEntry('ModLink.exe', [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $output = $entry.Open()
            try {
                $inputFile = [IO.File]::OpenRead($binary)
                try { $inputFile.CopyTo($output) } finally { $inputFile.Dispose() }
            } finally { $output.Dispose() }
        } finally { $writer.Dispose() }
        [IO.File]::WriteAllBytes($archive, $buffer.ToArray())
    } finally { $buffer.Dispose() }
    $zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if ($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne 'ModLink.exe') { throw 'Unexpected archive contents.' }
        $stream = $zip.Entries[0].Open()
        try { $digest = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
        finally { $stream.Dispose() }
        if ($digest -ne (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash) { throw 'Archive verification failed.' }
    } finally { $zip.Dispose() }
    Write-Host "Verified out\ModLink-portable.zip ($((Get-Item -LiteralPath $archive).Length) bytes)"

    $nsis = Join-Path $PSScriptRoot '.local\nsis-3.13'
    if ($env:MODLINK_NSIS_DIR) { $nsis = $env:MODLINK_NSIS_DIR }
    $maker = Join-Path $nsis 'Bin\makensis.exe'
    if (!(Test-Path -LiteralPath $maker -PathType Leaf) -and !$env:MODLINK_NSIS_DIR) {
        $maker = (Get-Command makensis.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    }
    if (!$maker -or !(Test-Path -LiteralPath $maker -PathType Leaf) -or (& $maker /VERSION) -cne 'v3.13') {
        throw 'Packaging requires NSIS 3.13. Set MODLINK_NSIS_DIR to its extracted directory or put makensis.exe on PATH.'
    }

    # Reuse the application artwork on both wizard pages.
    Add-Type -AssemblyName PresentationCore
    $decoder = [Windows.Media.Imaging.IconBitmapDecoder]::new([uri](Join-Path $PSScriptRoot 'src\ModLink.ico'),'None','OnLoad')
    $icon = $decoder.Frames | Where-Object PixelWidth -EQ 128 | Select-Object -First 1
    if (!$icon) { throw 'Missing 128px ModLink icon.' }
    $art = [Windows.Media.Imaging.RenderTargetBitmap]::new(164,314,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $visual = [Windows.Media.DrawingVisual]::new()
    $drawing = $visual.RenderOpen()
    try {
        $drawing.DrawRectangle([Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(23,29,36)),$null,[Windows.Rect]::new(0,0,164,314))
        $drawing.DrawImage($icon,[Windows.Rect]::new(18,93,128,128))
    } finally { $drawing.Close() }
    $art.Render($visual)
    $bmp = [Windows.Media.Imaging.BmpBitmapEncoder]::new()
    $bmp.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($art))
    $stream = [IO.File]::Create((Join-Path $out 'wizard.bmp'))
    try { $bmp.Save($stream) } finally { $stream.Dispose() }
    $version = (Get-Item -LiteralPath $binary).VersionInfo.ProductVersion
    if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Invalid ModLink version.' }
    & $maker /NOCONFIG /V2 /WX "/DAPP_VERSION=$version" src\Setup.nsi
    if ($LASTEXITCODE -ne 0) { throw 'ModLink installer compilation failed.' }
    $setup = Get-Item -LiteralPath (Join-Path $out 'ModLink-Setup.exe')
    if ($setup.VersionInfo.ProductVersion -cne $version -or $setup.Length -gt 5MB) { throw 'Unexpected installer version or size.' }
    Write-Host "Built out\ModLink-Setup.exe ($($setup.Length) bytes)"
    if ($Test) {
        & (Join-Path $PSScriptRoot 'tests\Setup.Tests.ps1') -Compiler $maker -Version $version
    }
    if ($SignUpdate) {
        & (Join-Path $PSScriptRoot 'scripts\Sign-AppUpdate.ps1')
        & "$out\Tests.exe" --verify-update
        if ($LASTEXITCODE -ne 0) { throw 'Update signature verification failed. Do not publish this build.' }
    }
}
} finally {
    foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name,$before[$name],'Process') }
    Pop-Location
}
