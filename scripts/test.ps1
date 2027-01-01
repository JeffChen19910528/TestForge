# Runs every automated test. The end-to-end tests need scripts/build.ps1 to have run.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    foreach ($dir in 'examples\js-vitest', 'examples\ts-jest', 'examples\playwright-web', 'frontend') {
        if (-not (Test-Path "$dir\node_modules")) { npm ci --prefix $dir --no-audit --no-fund; if ($LASTEXITCODE) { throw "npm ci failed in $dir" } }
    }
    dotnet test TestForge.slnx; if ($LASTEXITCODE) { throw '.NET tests failed' }
    npm test --prefix frontend; if ($LASTEXITCODE) { throw 'frontend tests failed' }
    npm run e2e --prefix frontend; if ($LASTEXITCODE) { throw 'end-to-end tests failed' }
    powershell -ExecutionPolicy Bypass -File tests\windows\Signing.Tests.ps1; if ($LASTEXITCODE) { throw 'signing tests failed' }
} finally { Pop-Location }
