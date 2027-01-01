# Code signing for the three build modes. Nothing here changes what Windows trusts.
$ErrorActionPreference = 'Stop'
$CodeSigningEku = '1.3.6.1.5.5.7.3.3'

function Get-SignTool {
    param([Parameter(Mandatory)][string]$Root)
    $dir = Join-Path $Root 'tools\signtool'
    $found = Get-ChildItem $dir -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object FullName -like '*\x64\*' | Select-Object -First 1
    if (-not $found) {
        New-Item -ItemType Directory -Force $dir | Out-Null
        $zip = Join-Path $dir 'buildtools.zip'
        Invoke-WebRequest 'https://www.nuget.org/api/v2/package/Microsoft.Windows.SDK.BuildTools' -OutFile $zip -UseBasicParsing
        Expand-Archive $zip $dir -Force
        $found = Get-ChildItem $dir -Recurse -Filter signtool.exe | Where-Object FullName -like '*\x64\*' | Select-Object -First 1
    }
    # The Microsoft tool that signs is itself checked before it is trusted with a key.
    $signature = Get-AuthenticodeSignature $found.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*O=Microsoft Corporation*') { throw "signtool.exe at $($found.FullName) is not signed by Microsoft." }
    $found.FullName
}

function Test-SelfSigned {
    param([Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    $Certificate.Subject -eq $Certificate.Issuer
}

# Returns the reasons why a certificate may not be used in the given mode (empty when it may).
function Test-SigningCertificate {
    param(
        [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [Parameter(Mandatory)][ValidateSet('Internal', 'Production')][string]$Mode
    )
    $problems = @()
    if (-not $Certificate.HasPrivateKey) { $problems += 'The certificate has no private key.' }
    $now = Get-Date
    if ($now -lt $Certificate.NotBefore -or $now -gt $Certificate.NotAfter) { $problems += "The certificate is not valid today (valid $($Certificate.NotBefore.ToString('u')) to $($Certificate.NotAfter.ToString('u')))." }
    $eku = $Certificate.Extensions | Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] }
    if (-not $eku -or $CodeSigningEku -notin @($eku.EnhancedKeyUsages | ForEach-Object Value)) { $problems += 'The certificate lacks the Code Signing enhanced key usage.' }
    if ($Mode -eq 'Production') {
        if (Test-SelfSigned $Certificate) { $problems += 'A self-signed certificate cannot be used for a Production build.' }
        else {
            $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
            $chain.ChainPolicy.RevocationMode = 'Online'
            $chain.ChainPolicy.ApplicationPolicy.Add((New-Object Security.Cryptography.Oid $CodeSigningEku)) | Out-Null
            if (-not $chain.Build($Certificate)) {
                $problems += "The certificate chain is not trusted: $(($chain.ChainStatus | ForEach-Object { $_.StatusInformation.Trim() }) -join ' ')"
            } else {
                # A private CA can be trusted on one machine only; a release certificate must chain to a public root.
                $rootCert = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate
                $public = (Test-Path "Cert:\LocalMachine\AuthRoot\$($rootCert.Thumbprint)") -or ($rootCert.Subject -like '*O=Microsoft Corporation*')
                if (-not $public) { $problems += "The chain ends in '$($rootCert.Subject)', which is not a public root distributed by Windows." }
            }
        }
    }
    $problems
}

function Invoke-Sign {
    param([Parameter(Mandatory)]$Context, [Parameter(Mandatory)][string[]]$Files)
    $arguments = @('sign', '/fd', 'SHA256', '/sha1', $Context.Thumbprint, '/s', 'My')
    if ($Context.TimestampUrl) { $arguments += @('/tr', $Context.TimestampUrl, '/td', 'SHA256') }
    & $Context.SignTool @arguments @Files | Out-Host
    if ($LASTEXITCODE) { throw "signtool sign failed with exit code $LASTEXITCODE." }
}

# Checks a signed file; throws on anything the mode does not accept.
function Assert-Signature {
    param([Parameter(Mandatory)]$Context, [Parameter(Mandatory)][string]$File)
    $signature = Get-AuthenticodeSignature $File
    $name = Split-Path $File -Leaf
    if ($signature.Status -in 'NotSigned', 'HashMismatch', 'NotSupportedFileFormat', 'Incompatible') { throw "${name}: signature is $($signature.Status)." }
    if ($signature.SignerCertificate.Thumbprint -ne $Context.Thumbprint) { throw "${name}: signed by an unexpected certificate." }
    if ($Context.TimestampUrl -and -not $signature.TimeStamperCertificate) { throw "${name}: the RFC 3161 timestamp is missing." }
    if ($Context.Mode -eq 'Production') {
        if ($signature.Status -ne 'Valid') { throw "${name}: $($signature.Status) - $($signature.StatusMessage)" }
        & $Context.SignTool verify /pa /all /tw /q $File | Out-Host
        if ($LASTEXITCODE) { throw "${name}: signtool verify failed." }
    }
}

<#
Resolves what to sign with. Parameters win over environment variables:
TESTFORGE_SIGNING_MODE, TESTFORGE_CERT_PATH, TESTFORGE_CERT_PASSWORD, TESTFORGE_TIMESTAMP_URL.
#>
function New-SigningContext {
    param(
        [Parameter(Mandatory)][string]$Root,
        [string]$Mode, [string]$CertificatePath, [securestring]$CertificatePassword, [string]$TimestampUrl
    )
    if (-not $Mode) { $Mode = $env:TESTFORGE_SIGNING_MODE }
    if (-not $Mode) { $Mode = 'Development' }
    if ($Mode -notin 'Development', 'Internal', 'Production') { throw "Unknown SigningMode '$Mode'. Use Development, Internal or Production." }
    $Mode = (Get-Culture).TextInfo.ToTitleCase($Mode.ToLowerInvariant())
    $context = [pscustomobject]@{ Mode = $Mode; Thumbprint = $null; Subject = $null; TimestampUrl = $null; SignTool = $null; Imported = $false
        Label = @{ Development = 'Unsigned / Development Build'; Internal = 'Internal / Self-Signed Build'; Production = 'Production Signed' }[$Mode] }
    if ($Mode -eq 'Development') { return $context }

    if (-not $CertificatePath) { $CertificatePath = $env:TESTFORGE_CERT_PATH }
    if (-not $CertificatePath -or -not (Test-Path $CertificatePath)) { throw "$Mode signing needs a PFX certificate (-CertificatePath or TESTFORGE_CERT_PATH)." }
    if (-not $CertificatePassword) {
        if (-not $env:TESTFORGE_CERT_PASSWORD) { throw "$Mode signing needs the certificate password (-CertificatePassword or TESTFORGE_CERT_PASSWORD)." }
        $CertificatePassword = ConvertTo-SecureString $env:TESTFORGE_CERT_PASSWORD -AsPlainText -Force
    }
    if (-not $TimestampUrl) { $TimestampUrl = $env:TESTFORGE_TIMESTAMP_URL }
    if ($Mode -eq 'Production' -and -not $TimestampUrl) { throw 'Production signing needs an RFC 3161 timestamp server (-TimestampUrl or TESTFORGE_TIMESTAMP_URL).' }

    $pfx = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Resolve-Path $CertificatePath).Path, $CertificatePassword)
    $problems = @(Test-SigningCertificate -Certificate $pfx -Mode $Mode)
    if ($problems) { throw "$Mode signing refused: $($problems -join ' ')" }
    $context.Thumbprint = $pfx.Thumbprint
    $context.Subject = $pfx.Subject
    $context.TimestampUrl = $TimestampUrl
    $context.SignTool = Get-SignTool $Root
    # The key is placed in the user's personal store while signing, so the password never appears on a command line.
    # The personal store grants no trust.
    if (-not (Test-Path "Cert:\CurrentUser\My\$($pfx.Thumbprint)")) {
        Import-PfxCertificate -FilePath $CertificatePath -Password $CertificatePassword -CertStoreLocation Cert:\CurrentUser\My | Out-Null
        $context.Imported = $true
    }
    $context
}

function Remove-SigningContext {
    param($Context)
    if ($Context -and $Context.Imported) { Remove-Item "Cert:\CurrentUser\My\$($Context.Thumbprint)" -DeleteKey -Force }
}

Export-ModuleMember -Function Get-SignTool, Test-SelfSigned, Test-SigningCertificate, Invoke-Sign, Assert-Signature, New-SigningContext, Remove-SigningContext
