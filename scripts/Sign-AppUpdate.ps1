# Maintainer only. Never create a new key automatically during a release.
using namespace System.Security.Cryptography
[CmdletBinding()]
param([switch]$Initialize)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$keyName = 'ModLink.AppUpdates.v1'
$pin = Join-Path $root 'src\UpdateKey.txt'
$provider = [CngProvider]::MicrosoftSoftwareKeyStorageProvider
if (![CngKey]::Exists($keyName, $provider)) {
    if (!$Initialize -or (Test-Path -LiteralPath $pin)) {
        throw 'Use the original Windows release account and machine. The app update signing key is missing.'
    }
    $settings = [CngKeyCreationParameters]::new()
    $settings.Provider = $provider
    $settings.KeyUsage = [CngKeyUsages]::Signing
    $settings.ExportPolicy = [CngExportPolicies]::None
    $settings.Parameters.Add([CngProperty]::new('Length', [BitConverter]::GetBytes([int]3072), [CngPropertyOptions]::None))
    $created = [CngKey]::Create([CngAlgorithm]::Rsa, $keyName, $settings)
    $created.Dispose()
}
$key = [CngKey]::Open($keyName, $provider)
try {
    $rsa = [RSACng]::new($key)
    try {
        $public = $rsa.ExportParameters($false)
        if ($rsa.KeySize -ne 3072 -or [Convert]::ToBase64String($public.Exponent) -cne 'AQAB' -or
            $key.ExportPolicy -ne [CngExportPolicies]::None) { throw 'Unexpected Windows release key.' }
        $modulus = [Convert]::ToBase64String($public.Modulus)
        if ($Initialize -and !(Test-Path -LiteralPath $pin)) {
            [IO.File]::WriteAllText($pin, $modulus, [Text.Encoding]::ASCII)
        }
        if ([IO.File]::ReadAllText($pin).Trim() -cne $modulus) { throw 'This release key differs from the pinned public key.' }
        if ($Initialize) { Write-Host 'Verified Windows signing key and public update key.'; return }

        $exe = Join-Path $root 'out\ModLink.exe'
        $zip = Join-Path $root 'out\ModLink-portable.zip'
        $file = Get-Item -LiteralPath $exe
        $version = $file.VersionInfo.ProductVersion
        if ($version -cnotmatch '\A(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z' -or
            $file.VersionInfo.FileVersion -cne "$version.0" -or $file.VersionInfo.ProductName -cne 'ModLink' -or
            $file.Length -gt 8MB -or (Get-Item -LiteralPath $zip).Length -gt 4MB) { throw 'Unexpected app version or size.' }
        $zipDigest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        $exeDigest = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        $message = [Text.Encoding]::UTF8.GetBytes((@('ModLink Windows update v1', $version, $zipDigest, $exeDigest, '') -join [char]10))
        $sig = $rsa.SignData($message, [HashAlgorithmName]::SHA256, [RSASignaturePadding]::Pkcs1)
        $notice = [ordered]@{
            Version = $version
            ZipSha256 = $zipDigest
            ExeSha256 = $exeDigest
            Signature = [Convert]::ToBase64String($sig)
        }
        [IO.File]::WriteAllText((Join-Path $root 'out\ModLink-update.json'), ($notice | ConvertTo-Json -Compress), [Text.Encoding]::ASCII)
        Write-Host "Signed ModLink $version update. Release ModLink-Setup.exe, ModLink-update.json and ModLink-portable.zip."
    } finally { $rsa.Dispose() }
} finally { $key.Dispose() }
