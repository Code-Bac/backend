<#
.SYNOPSIS
    Regenerates (or verifies with -Check) artifacts/codebac_final_schema.sql from
    the EF Core migration history with deterministic LF line endings and UTF-8 (no BOM).

.EXAMPLE
    .\scripts\generate-schema-artifact.ps1
    .\scripts\generate-schema-artifact.ps1 -Check
    .\scripts\generate-schema-artifact.ps1 -Check -NoBuild
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$targetPath = Join-Path $repoRoot 'artifacts\codebac_final_schema.sql'
$tmpFile = Join-Path $env:TEMP ("codebac_schema_" + [guid]::NewGuid().ToString('N') + '.sql')

$prevDbProvider = $env:DatabaseProvider
$prevConn = $env:ConnectionStrings__DefaultConnection
$prevJwt = $env:Jwt__Key

try {
    if (-not $env:DatabaseProvider) { $env:DatabaseProvider = 'DefaultConnection' }
    if (-not $env:ConnectionStrings__DefaultConnection) {
        $env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=5432;Database=codebac_schema_gen;Username=postgres;Password=postgres'
    }
    if (-not $env:Jwt__Key) {
        $env:Jwt__Key = 'Schema_Artifact_Generation_Placeholder_Key_Min_32_Bytes!'
    }

    $efArgs = @(
        'ef', 'migrations', 'script', '--idempotent',
        '--project', 'src/CodeBac.Infrastructure',
        '--startup-project', 'src/CodeBac.WebApi',
        '--output', $tmpFile
    )
    if ($NoBuild) {
        $efArgs += @('--no-build', '--configuration', 'Release')
    }

    Push-Location $repoRoot
    try {
        & dotnet @efArgs
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet ef migrations script failed with exit code $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }

    $raw = [System.IO.File]::ReadAllText($tmpFile)
    $normalized = $raw.TrimStart([char]0xFEFF).Replace("`r`n", "`n")
    if (-not $normalized.EndsWith("`n")) {
        $normalized += "`n"
    }

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)

    if ($Check) {
        if (-not (Test-Path $targetPath)) {
            throw "Missing schema artifact: $targetPath"
        }
        $committedBytes = [System.IO.File]::ReadAllBytes($targetPath)
        if ($committedBytes.Length -ge 3 -and $committedBytes[0] -eq 0xEF -and $committedBytes[1] -eq 0xBB -and $committedBytes[2] -eq 0xBF) {
            throw "UTF-8 BOM detected in artifacts/codebac_final_schema.sql (would fail Linux CI diff). Re-run .\scripts\generate-schema-artifact.ps1."
        }
        $committed = [System.Text.Encoding]::UTF8.GetString($committedBytes).Replace("`r`n", "`n")
        if ($committed -cne $normalized) {
            throw "Schema artifact drift detected in artifacts/codebac_final_schema.sql. Re-run .\scripts\generate-schema-artifact.ps1."
        }
        Write-Host "Schema artifact is up to date: artifacts/codebac_final_schema.sql"
    } else {
        $targetDir = Split-Path -Parent $targetPath
        if (-not (Test-Path $targetDir)) { New-Item -ItemType Directory -Path $targetDir | Out-Null }
        [System.IO.File]::WriteAllText($targetPath, $normalized, $utf8NoBom)
        $lineCount = ($normalized -split "`n").Count - 1
        Write-Host "Regenerated artifacts/codebac_final_schema.sql ($lineCount lines)"
    }
} finally {
    Remove-Item -Force -ErrorAction SilentlyContinue $tmpFile
    $env:DatabaseProvider = $prevDbProvider
    $env:ConnectionStrings__DefaultConnection = $prevConn
    $env:Jwt__Key = $prevJwt
}

