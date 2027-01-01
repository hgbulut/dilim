#requires -Version 7.2
# Makes the key pair that signs Dilim's updates. Run once. The private key is written encrypted with a passphrase, outside
# the repository; the public key goes into Directory.Build.props. Keep a copy of the private key file and the passphrase
# somewhere safe: without them installed copies can never be updated from inside Dilim again.
param([string]$KeyFile = (Join-Path $HOME '.dilim-update-key.pem'))
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $KeyFile) { throw "$KeyFile exists already. It is not overwritten." }
$folder = Split-Path -Parent ([IO.Path]::GetFullPath($KeyFile))
for ($f = $folder; $f; $f = Split-Path -Parent $f) { if (Test-Path -LiteralPath (Join-Path $f '.git')) { throw 'Choose a place outside every Git repository.' } }
$first = Read-Host 'Passphrase' -MaskInput
if ($first.Length -lt 12) { throw 'Use at least 12 characters.' }
if ($first -cne (Read-Host 'Once more' -MaskInput)) { throw 'The two are not the same.' }
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
$how = [Security.Cryptography.PbeParameters]::new('Aes256Cbc', [Security.Cryptography.HashAlgorithmName]::SHA256, 600000)
[IO.File]::WriteAllText($KeyFile, $key.ExportEncryptedPkcs8PrivateKeyPem($first.ToCharArray(), $how))
$props = Join-Path $PSScriptRoot '../Directory.Build.props'
$text = [IO.File]::ReadAllText($props)
$public = [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
[IO.File]::WriteAllText($props, ($text -replace '<DilimUpdateKey>[^<]*</DilimUpdateKey>', "<DilimUpdateKey>$public</DilimUpdateKey>"))
"Private key: $KeyFile (make a backup now)"
'Public key written to Directory.Build.props.'
