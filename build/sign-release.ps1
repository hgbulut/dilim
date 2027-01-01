#requires -Version 7.2
# Signs the checksum file of a draft release on this PC and publishes the release. See docs/DILIM-RELEASE.md.
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$KeyFile = (Join-Path $HOME '.dilim-update-key.pem'),
    [string]$Repository = 'hgbulut/dilim'
)
$ErrorActionPreference = 'Stop'
$public = [string]([xml](Get-Content (Join-Path $PSScriptRoot '../Directory.Build.props') -Raw)).Project.PropertyGroup.DilimUpdateKey
if (-not $public) { throw 'Directory.Build.props has no DilimUpdateKey. Run build/new-update-key.ps1 first.' }
$work = Join-Path ([IO.Path]::GetTempPath()) "dilim-sign-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    gh release download "v$Version" -R $Repository -D $work
    if ($LASTEXITCODE -ne 0) { throw 'The release could not be downloaded.' }
    # Only what the checksum file says about files that are really there gets signed.
    $sums = Get-Item (Join-Path $work '*-SHA256SUMS.txt')
    foreach ($line in Get-Content $sums) {
        if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') { continue }
        if ((Get-FileHash (Join-Path $work $Matches[2].Trim()) -Algorithm SHA256).Hash -ne $Matches[1]) { throw "$($Matches[2]) does not match its checksum." }
    }
    $key = [Security.Cryptography.ECDsa]::Create()
    $key.ImportFromEncryptedPem([IO.File]::ReadAllText($KeyFile), (Read-Host 'Passphrase' -MaskInput))
    if ([Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -ne $public) { throw 'This key is not the one in Directory.Build.props.' }
    $signature = $key.SignData([IO.File]::ReadAllBytes($sums), [Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllText("$sums.sig", [Convert]::ToBase64String($signature))
    gh release upload "v$Version" "$sums.sig" -R $Repository --clobber
    if ($LASTEXITCODE -ne 0) { throw 'The signature could not be uploaded.' }
    gh release edit "v$Version" -R $Repository --draft=false --latest
    if ($LASTEXITCODE -ne 0) { throw 'The release could not be published.' }
}
finally { Remove-Item $work -Recurse -Force }
