# Builds the self-contained application into artifacts/publish.
param([string]$Runtime = 'win-x64')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "artifacts\publish\$Runtime"

Push-Location (Join-Path $root 'frontend')
try {
    npm ci --no-audit --no-fund; if ($LASTEXITCODE) { throw 'npm ci failed' }
    npm run build; if ($LASTEXITCODE) { throw 'frontend build failed' }
} finally { Pop-Location }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish (Join-Path $root 'src\TestForge.Cli') -c Release -r $Runtime --self-contained -o $out -p:DebugType=none
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Copy-Item (Join-Path $root 'frontend\dist') (Join-Path $out 'wwwroot') -Recurse
Write-Host "Published to $out"
