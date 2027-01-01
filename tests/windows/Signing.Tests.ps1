# Real tests of the three signing modes. Needs scripts\build.ps1 to have run. Changes no trust store:
# the only store written is CurrentUser\My (private keys, grants no trust), and it is restored afterwards.
param([string]$TimestampUrl = 'http://timestamp.digicert.com', [string]$ResultFile)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$package = Join-Path $root 'scripts\package.ps1'
Import-Module (Join-Path $root 'scripts\signing\Signing.psm1') -Force
$work = Join-Path $env:TEMP "tf-signing-$([guid]::NewGuid().ToString('N').Substring(0,8))"
New-Item -ItemType Directory -Force $work | Out-Null
$results = New-Object System.Collections.ArrayList

function Test-Case([string]$Name, [scriptblock]$Body) {
    try { & $Body; [void]$results.Add([ordered]@{ name = $Name; status = 'Passed'; detail = '' }); Write-Host "PASS  $Name" }
    catch { [void]$results.Add([ordered]@{ name = $Name; status = 'Failed'; detail = "$_" }); Write-Host "FAIL  $Name`n      $_" }
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Package([hashtable]$Arguments, [string]$Out) {
    try { & $package @Arguments -OutputDirectory $Out | Out-Host; return $null } catch { return "$_" }
}
function Snapshot-Stores { 'My', 'Root', 'TrustedPublisher', 'CA' | ForEach-Object { $s = $_; Get-ChildItem "Cert:\CurrentUser\$s" | ForEach-Object { "$s/$($_.Thumbprint)" } } | Sort-Object }
$before = Snapshot-Stores

$password = ConvertTo-SecureString ([guid]::NewGuid().ToString('N')) -AsPlainText -Force
$certs = Join-Path $work 'cert'
& (Join-Path $root 'scripts\signing\new-test-certificate.ps1') -OutputDirectory $certs -Password $password | Out-Null
$pfx = Join-Path $certs 'testforge-internal.pfx'

Test-Case 'Development build is produced, unsigned and labelled as such' {
    $out = Join-Path $work 'dev'
    $problem = Invoke-Package @{ SigningMode = 'Development' } $out
    Assert (-not $problem) $problem
    $setup = Get-ChildItem $out -Filter '*.exe' | Select-Object -First 1
    Assert ((Get-AuthenticodeSignature $setup.FullName).Status -eq 'NotSigned') 'setup should be unsigned'
    $info = Get-Content (Get-ChildItem $out -Filter '*BUILD-INFO.json').FullName -Raw | ConvertFrom-Json
    Assert ($info.label -eq 'Unsigned / Development Build') "label was $($info.label)"
    Assert ($setup.VersionInfo.FileDescription -like '*Unsigned / Development Build*') $setup.VersionInfo.FileDescription
}

Test-Case 'Internal build signs application and installer with an RFC 3161 timestamp' {
    $out = Join-Path $work 'internal'
    $problem = Invoke-Package @{ SigningMode = 'Internal'; CertificatePath = $pfx; CertificatePassword = $password; TimestampUrl = $TimestampUrl } $out
    Assert (-not $problem) $problem
    $expected = (New-Object Security.Cryptography.X509Certificates.X509Certificate2($pfx, $password)).Thumbprint
    $setup = (Get-ChildItem $out -Filter '*.exe').FullName
    $app = Join-Path $work 'unzipped'
    Expand-Archive (Get-ChildItem $out -Filter '*.zip').FullName $app
    foreach ($file in $setup, (Join-Path $app 'testforge.exe'), (Join-Path $app 'TestForge.Api.dll')) {
        $s = Get-AuthenticodeSignature $file
        Assert ($s.Status -ne 'NotSigned' -and $s.Status -ne 'HashMismatch') "$file is $($s.Status)"
        Assert ($s.SignerCertificate.Thumbprint -eq $expected) "$file has another signer"
        Assert ($null -ne $s.TimeStamperCertificate) "$file has no timestamp"
        # The certificate was never trusted here, so Windows must not call the file valid.
        Assert ($s.Status -ne 'Valid') "$file must not verify as trusted"
    }
    $info = Get-Content (Get-ChildItem $out -Filter '*BUILD-INFO.json').FullName -Raw | ConvertFrom-Json
    Assert ($info.label -eq 'Internal / Self-Signed Build') "label was $($info.label)"
}

Test-Case 'A modified signed file is detected' {
    $copy = Join-Path $work 'tampered.exe'
    Copy-Item (Join-Path $work 'unzipped\testforge.exe') $copy
    $bytes = [IO.File]::ReadAllBytes($copy); $bytes[4096] = $bytes[4096] -bxor 0xFF; [IO.File]::WriteAllBytes($copy, $bytes)
    Assert ((Get-AuthenticodeSignature $copy).Status -eq 'HashMismatch') 'tampering was not detected'
}

Test-Case 'Production refuses a self-signed certificate and produces nothing' {
    $out = Join-Path $work 'prod-selfsigned'
    $problem = Invoke-Package @{ SigningMode = 'Production'; CertificatePath = $pfx; CertificatePassword = $password; TimestampUrl = $TimestampUrl } $out
    Assert ($problem -like '*self-signed*') "unexpected: $problem"
    Assert (-not (Test-Path (Join-Path $out '*'))) 'artifacts were produced'
}

Test-Case 'Production refuses to build without a certificate or a timestamp server' {
    $out = Join-Path $work 'prod-nocert'
    $problem = Invoke-Package @{ SigningMode = 'Production'; CertificatePath = (Join-Path $work 'missing.pfx'); CertificatePassword = $password; TimestampUrl = $TimestampUrl } $out
    Assert ($problem -like '*needs a PFX*') "unexpected: $problem"
    $problem = Invoke-Package @{ SigningMode = 'Production'; CertificatePath = $pfx; CertificatePassword = $password } $out
    Assert ($problem -like '*timestamp*') "unexpected: $problem"
    Assert (-not (Test-Path (Join-Path $out '*'))) 'artifacts were produced'
}

Test-Case 'A wrong password and an unusable certificate are refused' {
    $wrong = ConvertTo-SecureString 'not-the-password' -AsPlainText -Force
    $problem = Invoke-Package @{ SigningMode = 'Internal'; CertificatePath = $pfx; CertificatePassword = $wrong } (Join-Path $work 'wrong')
    Assert ([bool]$problem) 'a wrong password was accepted'
    $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Join-Path $certs 'testforge-internal.cer'))
    Assert ([bool](@(Test-SigningCertificate $cert Internal) -match 'private key')) 'public-only certificate accepted'
    & (Join-Path $root 'scripts\signing\new-test-certificate.ps1') -OutputDirectory (Join-Path $work 'expired') -Password $password -ValidDays 0 | Out-Null
    Start-Sleep -Seconds 1
    $expired = New-Object Security.Cryptography.X509Certificates.X509Certificate2((Join-Path $work 'expired\testforge-internal.pfx'), $password)
    Assert ([bool](@(Test-SigningCertificate $expired Internal) -match 'not valid today')) 'expired certificate accepted'
}

Test-Case 'Existing artifacts are not overwritten without -Force' {
    $problem = Invoke-Package @{ SigningMode = 'Development' } (Join-Path $work 'dev')
    Assert ($problem -like '*already exists*') "unexpected: $problem"
}

Test-Case 'Changing trust needs the explicit acknowledgement' {
    $problem = $null
    try { & (Join-Path $root 'scripts\signing\trust-certificate.ps1') -CertificatePath (Join-Path $certs 'testforge-internal.cer') 3>$null } catch { $problem = "$_" }
    Assert ($problem -like 'Nothing was changed*') "unexpected: $problem"
}

Test-Case 'No certificate store was left changed' {
    $difference = Compare-Object $before (Snapshot-Stores)
    Assert (-not $difference) ($difference | Out-String)
}

Remove-Item $work -Recurse -Force
if ($ResultFile) { ConvertTo-Json @($results) | Set-Content $ResultFile -Encoding utf8 }
$failed = @($results | Where-Object { $_.status -ne 'Passed' }).Count
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit [int]($failed -gt 0)
