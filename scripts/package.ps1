# Produces the Windows installer and portable zip from artifacts/publish (run build.ps1 first).
# Files reach artifacts/installer only after every step, including signature verification, has succeeded.
param(
    [string]$Version,
    [ValidateSet('', 'Development', 'Internal', 'Production')][string]$SigningMode = '',
    [string]$CertificatePath,
    [securestring]$CertificatePassword,
    [string]$TimestampUrl,
    [string]$OutputDirectory,
    # Replace artifacts of the same version that already exist in the output directory.
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Import-Module (Join-Path $PSScriptRoot 'signing\Signing.psm1') -Force
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\installer' }
$publish = Join-Path $root 'artifacts\publish\win-x64'
if (-not (Test-Path (Join-Path $publish 'testforge.exe'))) { throw 'Run scripts\build.ps1 first.' }
$names = "TestForge-Setup-$Version.exe", "TestForge-$Version-win-x64-portable.zip"
foreach ($name in $names) {
    if ((Test-Path (Join-Path $OutputDirectory $name)) -and -not $Force) { throw "$name already exists. Use -Force to replace it, or change the version." }
}

# The Inno Setup compiler is taken from its NuGet package into tools\, not installed on the system.
$inno = Join-Path $root 'tools\innosetup'
$iscc = Join-Path $inno 'tools\ISCC.exe'
if (-not (Test-Path $iscc)) {
    New-Item -ItemType Directory -Force $inno | Out-Null
    $zip = Join-Path $inno 'innosetup.zip'
    Invoke-WebRequest 'https://www.nuget.org/api/v2/package/Tools.InnoSetup' -OutFile $zip -UseBasicParsing
    Expand-Archive $zip $inno -Force
}

# Certificate problems must stop the build before anything is produced.
$signing = New-SigningContext -Root $root -Mode $SigningMode -CertificatePath $CertificatePath -CertificatePassword $CertificatePassword -TimestampUrl $TimestampUrl
$stage = Join-Path $root 'artifacts\staging'
try {
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    $app = Join-Path $stage 'app'
    $out = Join-Path $stage 'out'
    New-Item -ItemType Directory -Force $app, $out | Out-Null
    Copy-Item "$publish\*" $app -Recurse
    $status = [ordered]@{ version = $Version; signingMode = $signing.Mode; label = $signing.Label; signer = $signing.Subject
        thumbprint = $signing.Thumbprint; timestampServer = $signing.TimestampUrl; builtAt = (Get-Date).ToUniversalTime().ToString('o') }
    $status | ConvertTo-Json | Set-Content (Join-Path $app 'build-info.json') -Encoding utf8

    $isccArguments = @("/DVersion=$Version", "/DPublishDir=$app", "/DOutputDir=$out", "/DSigningLabel=$($signing.Label)", '/Qp')
    if ($signing.Mode -ne 'Development') {
        # Only TestForge's own binaries are signed; third-party files keep their publishers' signatures.
        $own = @(Get-ChildItem $app -File | Where-Object { $_.Name -eq 'testforge.exe' -or $_.Name -like 'TestForge.*.dll' -or $_.Name -eq 'testforge.dll' } | ForEach-Object FullName)
        Invoke-Sign $signing $own
        foreach ($file in $own) { Assert-Signature $signing $file }
        $command = "`$q$($signing.SignTool)`$q sign /fd SHA256 /sha1 $($signing.Thumbprint) /s My"
        if ($signing.TimestampUrl) { $command += " /tr $($signing.TimestampUrl) /td SHA256" }
        $isccArguments += '/DSign', "/Stestforge=$command `$f"
    }
    & $iscc @isccArguments (Join-Path $root 'installer\testforge.iss')
    if ($LASTEXITCODE) { throw 'Inno Setup failed' }
    $setup = Join-Path $out $names[0]
    if ($signing.Mode -ne 'Development') { Assert-Signature $signing $setup }
    Compress-Archive -Path "$app\*" -DestinationPath (Join-Path $out $names[1])

    New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
    $files = foreach ($name in $names) {
        Move-Item (Join-Path $out $name) (Join-Path $OutputDirectory $name) -Force
        $item = Get-Item (Join-Path $OutputDirectory $name)
        [ordered]@{ name = $name; bytes = $item.Length; sha256 = (Get-FileHash $item.FullName).Hash }
    }
    $status.files = @($files)
    $status | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $OutputDirectory "TestForge-$Version-BUILD-INFO.json") -Encoding utf8
    Write-Host "Signing: $($signing.Label)"
    $files | ForEach-Object { '{0}  {1:N1} MB  SHA256 {2}' -f $_.name, ($_.bytes / 1MB), $_.sha256 }
} finally {
    Remove-SigningContext $signing
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
}
