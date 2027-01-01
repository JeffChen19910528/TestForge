# Creates a SELF-SIGNED code signing certificate for Internal builds and tests. It is not trusted by any computer,
# and this script does not add it to any certificate store.
param(
    [string]$OutputDirectory = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'artifacts\signing'),
    [string]$Subject = 'CN=TestForge Internal Test (self-signed)',
    [securestring]$Password,
    [int]$ValidDays = 365
)
$ErrorActionPreference = 'Stop'
if (-not $Password) {
    if ($env:TESTFORGE_CERT_PASSWORD) { $Password = ConvertTo-SecureString $env:TESTFORGE_CERT_PASSWORD -AsPlainText -Force }
    else { $Password = Read-Host 'Password for the new PFX file' -AsSecureString }
}
if ($Password.Length -lt 8) { throw 'Use a password of at least 8 characters.' }

$rsa = [Security.Cryptography.RSA]::Create(3072)
$request = New-Object Security.Cryptography.X509Certificates.CertificateRequest($Subject, $rsa, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
$request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($false, $false, 0, $true)))
$request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509KeyUsageExtension('DigitalSignature', $true)))
$usages = New-Object Security.Cryptography.OidCollection
$usages.Add((New-Object Security.Cryptography.Oid '1.3.6.1.5.5.7.3.3')) | Out-Null
$request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($usages, $true)))
$certificate = $request.CreateSelfSigned([DateTimeOffset]::Now.AddMinutes(-5), [DateTimeOffset]::Now.AddDays($ValidDays))

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$pfx = Join-Path $OutputDirectory 'testforge-internal.pfx'
$cer = Join-Path $OutputDirectory 'testforge-internal.cer'
[IO.File]::WriteAllBytes($pfx, $certificate.Export('Pfx', $Password))
[IO.File]::WriteAllBytes($cer, $certificate.Export('Cert'))
$rsa.Dispose()
Write-Host "Private key (keep secret, never commit): $pfx"
Write-Host "Public certificate (may be given to colleagues): $cer"
Write-Host "Thumbprint: $($certificate.Thumbprint)"
