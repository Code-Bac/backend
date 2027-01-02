<#
.SYNOPSIS
    Starts the full local CodeBac development stack (AI microservices, AI Gateway,
    optional sandboxed Python runner, and CodeBac.WebApi) with a single command.

.EXAMPLE
    .\scripts\run-dev.ps1
    .\scripts\run-dev.ps1 -SkipSummary
    .\scripts\run-dev.ps1 -WithRunner
    .\scripts\run-dev.ps1 -SkipAi
    .\scripts\run-dev.ps1 -DryRun -WithRunner -SkipSummary
#>
[CmdletBinding()]
param(
    [string]$AiNewwwDir = '',
    [string]$SummaryAiDir = '',
    [string]$QgenServiceUrl = '',
    [string]$InternalKey = '',
    [string]$PythonExe = 'python',
    [switch]$SkipAi,
    [switch]$SkipSummary,
    [switch]$NoReuseTutorLlm,
    [switch]$WithRunner,
    [switch]$ApiInNewWindow,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Test-PortListening {
    param([Parameter(Mandatory = $true)][int]$Port)
    $conn = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue
    return [bool]$conn
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$aiStackScript = Join-Path $PSScriptRoot 'run-ai-stack.ps1'
$runnerDir = Join-Path $repoRoot 'runner'
$apiProject = Join-Path $repoRoot 'src\CodeBac.WebApi'

if (-not (Test-Path -Path $apiProject -PathType Container)) {
    throw "CodeBac.WebApi directory not found: $apiProject"
}
if (-not $SkipAi -and -not (Test-Path -Path $aiStackScript -PathType Leaf)) {
    throw "AI stack launcher script not found: $aiStackScript"
}
if ($WithRunner -and -not (Test-Path -Path $runnerDir -PathType Container)) {
    throw "Runner directory not found: $runnerDir"
}

# 1. AI stack (Tutor :8000, Code Review :8001, Summary :8002, AI Gateway :8200)
if (-not $SkipAi) {
    $aiParams = @{
        PythonExe = $PythonExe
    }
    if (-not [string]::IsNullOrWhiteSpace($AiNewwwDir)) {
        $aiParams['AiNewwwDir'] = $AiNewwwDir
    }
    if (-not [string]::IsNullOrWhiteSpace($SummaryAiDir)) {
        $aiParams['SummaryAiDir'] = $SummaryAiDir
    }
    if (-not [string]::IsNullOrWhiteSpace($QgenServiceUrl)) {
        $aiParams['QgenServiceUrl'] = $QgenServiceUrl
    }
    if (-not [string]::IsNullOrWhiteSpace($InternalKey)) {
        $aiParams['InternalKey'] = $InternalKey
    }
    if ($SkipSummary) {
        $aiParams['SkipSummary'] = $true
    }
    if ($NoReuseTutorLlm) {
        $aiParams['NoReuseTutorLlm'] = $true
    }
    if ($DryRun) {
        $aiParams['DryRun'] = $true
        & $aiStackScript @aiParams
    } elseif (Test-PortListening -Port 8200) {
        Write-Host 'AI Gateway is already listening on port 8200; skipping AI stack launch.'
    } else {
        & $aiStackScript @aiParams
    }
    Write-Host ''
}

# 2. Optional sandboxed Python runner (:8100)
if ($WithRunner) {
    $runnerArgs = @('-m', 'uvicorn', 'main:app', '--host', '127.0.0.1', '--port', '8100')
    if ($DryRun) {
        Write-Host ("=== Sandboxed Python Runner ===")
        Write-Host ("  - Runner (:8100) | cwd={0} | cmd={1} {2}" -f $runnerDir, $PythonExe, ($runnerArgs -join ' '))
        Write-Host ''
    } elseif (Test-PortListening -Port 8100) {
        Write-Host 'Sandboxed Python Runner is already listening on port 8100; skipping launch.'
        Write-Host ''
    } else {
        $prevRunnerKey = $env:RUNNER_INTERNAL_KEY
        $prevRunnerAllow = $env:RUNNER_ALLOW_UNAUTHENTICATED
        try {
            $env:RUNNER_INTERNAL_KEY = $InternalKey
            $env:RUNNER_ALLOW_UNAUTHENTICATED = if ([string]::IsNullOrWhiteSpace($InternalKey)) { '1' } else { '0' }
            $safeRunnerArgs = ($runnerArgs | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ' '
            $runnerCmd = "`$Host.UI.RawUI.WindowTitle = 'CodeBac Runner (:8100)'; & '$($PythonExe.Replace("'", "''"))' $safeRunnerArgs"
            Start-Process -FilePath 'powershell.exe' `
                -WorkingDirectory $runnerDir `
                -ArgumentList @('-NoExit', '-Command', $runnerCmd) | Out-Null
            Write-Host 'Launched Sandboxed Python Runner on http://127.0.0.1:8100.'
            Write-Host ''
        }
        finally {
            $env:RUNNER_INTERNAL_KEY = $prevRunnerKey
            $env:RUNNER_ALLOW_UNAUTHENTICATED = $prevRunnerAllow
        }
    }
}

# 3. Backend Web API (:5118)
Write-Host '=== CodeBac Local Dev Stack ==='
Write-Host '  API Base URL : http://localhost:5118'
Write-Host '  Swagger UI   : http://localhost:5118/swagger'
Write-Host '  API Health   : http://localhost:5118/health'
if (-not $SkipAi) {
    Write-Host '  AI Gateway   : http://127.0.0.1:8200 (Health: /health, Upstreams: /internal/health)'
} else {
    Write-Host '  AI Gateway   : <skipped>'
}
if ($WithRunner) {
    Write-Host '  Code Runner  : http://127.0.0.1:8100 (wired via Runner__BaseUrl)'
} else {
    Write-Host '  Code Runner  : <in-process Development fallback>'
}
if (-not [string]::IsNullOrWhiteSpace($InternalKey)) {
    Write-Host '  AI Auth      : AiService__InternalKey=<set via process env, hidden>'
}

if ($DryRun) {
    $mode = if ($ApiInNewWindow) { 'new PowerShell window' } else { 'current terminal' }
    Write-Host ''
    Write-Host ("  - CodeBac.WebApi (:5118) | cwd={0} | mode={1} | cmd=dotnet run --project src/CodeBac.WebApi --launch-profile http" -f $repoRoot, $mode)
    Write-Host 'DryRun complete; no processes were started.'
    return
}

if (Test-PortListening -Port 5118) {
    throw 'Port 5118 is already in use (CodeBac.WebApi or another process is already running). Stop it first and retry.'
}

$prevAiKey = $env:AiService__InternalKey
$prevRunnerUrl = $env:Runner__BaseUrl
$prevRunnerApiKey = $env:Runner__InternalKey
$pushed = $false

try {
    if (-not [string]::IsNullOrWhiteSpace($InternalKey)) {
        $env:AiService__InternalKey = $InternalKey
        $env:Runner__InternalKey = $InternalKey
    }
    if ($WithRunner) {
        $env:Runner__BaseUrl = 'http://127.0.0.1:8100'
    }

    if ($ApiInNewWindow) {
        $apiCmd = "`$Host.UI.RawUI.WindowTitle = 'CodeBac WebApi (:5118)'; dotnet run --project src/CodeBac.WebApi --launch-profile http"
        Start-Process -FilePath 'powershell.exe' `
            -WorkingDirectory $repoRoot `
            -ArgumentList @('-NoExit', '-Command', $apiCmd) | Out-Null
        Write-Host ''
        Write-Host 'Launched CodeBac.WebApi in a new PowerShell window.'
    } else {
        Write-Host ''
        Write-Host 'Starting CodeBac.WebApi in the current terminal (Ctrl+C to stop)...'
        Push-Location -Path $repoRoot
        $pushed = $true
        dotnet run --project src/CodeBac.WebApi --launch-profile http
    }
}
finally {
    if ($pushed) {
        Pop-Location
    }
    $env:AiService__InternalKey = $prevAiKey
    $env:Runner__BaseUrl = $prevRunnerUrl
    $env:Runner__InternalKey = $prevRunnerApiKey
}

