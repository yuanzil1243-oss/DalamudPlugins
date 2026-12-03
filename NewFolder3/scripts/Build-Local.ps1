param([switch]$Package, [string]$NativeAuditExe)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$previousAuditExe = $env:SPEED_START_AUDIT_EXE
$previousAuditJson = $env:SPEED_START_AUDIT_JSON
Push-Location -LiteralPath $projectRoot
try {
    $version = & python scripts/local_version.py
    if ($LASTEXITCODE -ne 0) { throw 'Version validation failed.' }
    New-Item -ItemType Directory -Path artifacts -Force | Out-Null
    if ($NativeAuditExe) {
        & python scripts/audit_client_native.py --exe $NativeAuditExe --output artifacts/native-client-audit.json
        if ($LASTEXITCODE -ne 0) { throw 'Client native compatibility audit failed.' }
        $env:SPEED_START_AUDIT_EXE = [System.IO.Path]::GetFullPath($NativeAuditExe)
        $env:SPEED_START_AUDIT_JSON = Join-Path $projectRoot 'artifacts/native-client-audit.json'
    }
    & dotnet build NewFolder3.csproj -c Release -p:Platform=x64 -t:Rebuild -v:minimal *> "artifacts/final-build-$version.log"
    if ($LASTEXITCODE -ne 0) { Get-Content "artifacts/final-build-$version.log" -Tail 35; throw 'Plugin build failed.' }
    & dotnet run --project tests/NewFolder3.ContractTests -c Release -p:Platform=x64 *> "artifacts/contract-tests-$version.log"
    if ($LASTEXITCODE -ne 0) { Get-Content "artifacts/contract-tests-$version.log" -Tail 35; throw 'Contract tests failed.' }
    & dotnet run --project tests/NewFolder3.SpeedChecks -c Release *> "artifacts/speed-tests-$version.log"
    if ($LASTEXITCODE -ne 0) { Get-Content "artifacts/speed-tests-$version.log" -Tail 35; throw 'Speed tests failed.' }
    & dotnet run --project tests/NewFolder3.ForcedMovementChecks -c Release -- "artifacts/forced-movement-tests-$version.json" "artifacts/bin/NewFolder3/release/NewFolder3.dll" *> "artifacts/forced-movement-tests-$version.log"
    if ($LASTEXITCODE -ne 0) { Get-Content "artifacts/forced-movement-tests-$version.log" -Tail 35; throw 'Forced movement tests failed.' }
    & powershell -NoProfile -ExecutionPolicy Bypass -File tests/Test-VersionSwitch.ps1 *> "artifacts/version-switch-tests-$version.log"
    if ($LASTEXITCODE -ne 0) { Get-Content "artifacts/version-switch-tests-$version.log" -Tail 35; throw 'Version switch tests failed.' }
    & python scripts/verify_local.py
    if ($LASTEXITCODE -ne 0) { throw 'Source/payload audit failed.' }
    if ($Package) {
        & python scripts/package_local.py
        if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
    }
    Write-Output "Local $version passed. No installation, game operation, publishing or feed changes."
} finally {
    $env:SPEED_START_AUDIT_EXE = $previousAuditExe
    $env:SPEED_START_AUDIT_JSON = $previousAuditJson
    Pop-Location
}
