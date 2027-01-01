# Adds or removes an Internal signing certificate in the CURRENT USER's trust stores. Never runs as part of a build.
param(
    [Parameter(Mandatory)][string]$CertificatePath,
    [switch]$Remove,
    # Required to change trust: states that the consequences below were read and accepted.
    [switch]$IUnderstandThisChangesTrust
)
$ErrorActionPreference = 'Stop'
$certificate = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Resolve-Path $CertificatePath).Path)
$stores = 'Root', 'TrustedPublisher'

if ($Remove) {
    foreach ($store in $stores) {
        $path = "Cert:\CurrentUser\$store\$($certificate.Thumbprint)"
        if (Test-Path $path) {
            # Removing from Root shows a Windows confirmation window.
            certutil -user -delstore $store $certificate.Thumbprint | Out-Null
            if ($LASTEXITCODE) { throw "Could not remove the certificate from $store (exit code $LASTEXITCODE)." }
            Write-Host "Removed from CurrentUser\$store."
        } else { Write-Host "Not present in CurrentUser\$store." }
    }
    return
}

Write-Warning @"
This CHANGES WHAT THIS COMPUTER TRUSTS for your Windows account.
After it, Windows accepts any program signed with this key as coming from a trusted publisher:
  Subject:    $($certificate.Subject)
  Thumbprint: $($certificate.Thumbprint)
Only continue if you know who holds the private key. Undo with: trust-certificate.ps1 -CertificatePath <file> -Remove
"@
if (-not $IUnderstandThisChangesTrust) { throw 'Nothing was changed. Run again with -IUnderstandThisChangesTrust to proceed.' }
foreach ($store in $stores) {
    # Windows additionally shows its own confirmation window for the Root store.
    Import-Certificate -FilePath $CertificatePath -CertStoreLocation "Cert:\CurrentUser\$store" | Out-Null
    Write-Host "Added to CurrentUser\$store."
}
