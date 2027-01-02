<#
.SYNOPSIS
    Launches the local CodeBac AI microservice stack and the unified AI Gateway adapter (:8200)
    in separate PowerShell windows without modifying any upstream AI folders or reading .env files.

.EXAMPLE
    .\scripts\run-ai-stack.ps1
    .\scripts\run-ai-stack.ps1 -DryRun
    .\scripts\run-ai-stack.ps1 -SkipSummary -QgenServiceUrl https://example.ngrok.io
    .\scripts\run-ai-stack.ps1 -NoReuseTutorLlm
#>
[CmdletBinding()]
param(
    [string]$AiNewwwDir = '',
    [string]$SummaryAiDir = '',
    [string]$QgenServiceUrl = '',
    [string]$InternalKey = '',
    [string]$PythonExe = 'python',
    [switch]$NoReuseTutorLlm,
    [switch]$SkipSummary,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$gatewayDir = Join-Path $repoRoot 'ai-gateway'

if ([string]::IsNullOrWhiteSpace($AiNewwwDir)) {
    $AiNewwwDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot '..\codebac-ai-newwww'))
}
if ([string]::IsNullOrWhiteSpace($SummaryAiDir)) {
    $SummaryAiDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot '..\summary_AI\summary_AI'))
}

if (-not (Test-Path -Path $gatewayDir -PathType Container)) {
    throw "AI Gateway directory not found: $gatewayDir"
}
if (-not (Test-Path -Path $AiNewwwDir -PathType Container)) {
    throw "codebac-ai-newwww directory not found: $AiNewwwDir"
}
if (-not $SkipSummary -and -not (Test-Path -Path $SummaryAiDir -PathType Container)) {
    throw "summary_AI directory not found: $SummaryAiDir (use -SkipSummary to launch without it)"
}

$summaryUpstream = ''
if (-not $SkipSummary) {
    $summaryUpstream = 'http://127.0.0.1:8002'
}

$qgenEnvFileFallback = ''
$tutorEnvPath = Join-Path $AiNewwwDir '.env'
if ([string]::IsNullOrWhiteSpace($QgenServiceUrl) -and -not $NoReuseTutorLlm -and (Test-Path -Path $tutorEnvPath -PathType Leaf)) {
    # Pass only the file path; never read or print its contents.
    $qgenEnvFileFallback = $tutorEnvPath
}

$services = @(
    @{ Name = 'Tutor Service (:8000)';       Dir = $AiNewwwDir; Args = @('-m', 'uvicorn', 'tutor_service:app',  '--host', '127.0.0.1', '--port', '8000') },
    @{ Name = 'Code Review Service (:8001)'; Dir = $AiNewwwDir; Args = @('-m', 'uvicorn', 'review_service:app', '--host', '127.0.0.1', '--port', '8001') }
)

if (-not $SkipSummary) {
    $services += @{ Name = 'Summary AI (:8002)'; Dir = $SummaryAiDir; Args = @('-m', 'uvicorn', 'main:app', '--host', '127.0.0.1', '--port', '8002') }
}

$services += @{ Name = 'AI Gateway (:8200)'; Dir = $gatewayDir; Args = @('-m', 'uvicorn', 'main:app', '--host', '127.0.0.1', '--port', '8200') }

$qgenDisplay = if ($QgenServiceUrl) {
    $QgenServiceUrl
} elseif ($qgenEnvFileFallback) {
    'external-llm (fallback via QGEN_LLM_ENV_FILE; env and ai-gateway/.env take precedence)'
} else {
    'external-llm (env / ai-gateway/.env only)'
}

Write-Host '=== CodeBac Local AI Stack ==='
foreach ($svc in $services) {
    Write-Host ("  - {0} | cwd={1} | cmd={2} {3}" -f $svc.Name, $svc.Dir, $PythonExe, ($svc.Args -join ' '))
}
Write-Host ("  Gateway upstreams: TUTOR=http://127.0.0.1:8000, REVIEW=http://127.0.0.1:8001, SUMMARY={0}, QGEN={1}" -f `
    $(if ($summaryUpstream) { $summaryUpstream } else { '<disabled>' }), `
    $qgenDisplay)

if ($InternalKey) {
    Write-Host '  Gateway auth: AI_GATEWAY_INTERNAL_KEY=<set via process env, hidden>'
} else {
    Write-Host '  Gateway auth: AI_GATEWAY_INTERNAL_KEY=<empty (local dev only)>'
}

if ($DryRun) {
    Write-Host 'DryRun complete; no processes were started.'
    return
}

$prevTutor = $env:TUTOR_SERVICE_URL
$prevReview = $env:REVIEW_SERVICE_URL
$prevSummary = $env:SUMMARY_SERVICE_URL
$prevQgen = $env:QGEN_SERVICE_URL
$prevQgenEnvFile = $env:QGEN_LLM_ENV_FILE
$prevKey = $env:AI_GATEWAY_INTERNAL_KEY
$prevAllowNoAuth = $env:ALLOW_INSECURE_NO_AUTH

try {
    foreach ($svc in $services) {
        if ($svc.Name -like 'AI Gateway*') {
            # Pass gateway config via inherited process env so secrets never appear in command-line args.
            $env:TUTOR_SERVICE_URL = 'http://127.0.0.1:8000'
            $env:REVIEW_SERVICE_URL = 'http://127.0.0.1:8001'
            $env:SUMMARY_SERVICE_URL = $summaryUpstream
            $env:QGEN_SERVICE_URL = $QgenServiceUrl
            if ($qgenEnvFileFallback) {
                $env:QGEN_LLM_ENV_FILE = $qgenEnvFileFallback
            } else {
                $env:QGEN_LLM_ENV_FILE = $prevQgenEnvFile
            }
            $env:AI_GATEWAY_INTERNAL_KEY = $InternalKey
            $env:ALLOW_INSECURE_NO_AUTH = if ([string]::IsNullOrWhiteSpace($InternalKey)) { '1' } else { '0' }
        } else {
            # Do not leak gateway secrets or fallback env path into upstream AI processes.
            $env:AI_GATEWAY_INTERNAL_KEY = $null
            $env:ALLOW_INSECURE_NO_AUTH = $null
            $env:QGEN_LLM_ENV_FILE = $null
        }

        $safeArgs = ($svc.Args | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ' '
        $title = $svc.Name.Replace("'", "''")
        $cmdText = "`$Host.UI.RawUI.WindowTitle = '$title'; & '$($PythonExe.Replace("'", "''"))' $safeArgs"

        Start-Process -FilePath 'powershell.exe' `
            -WorkingDirectory $svc.Dir `
            -ArgumentList @('-NoExit', '-Command', $cmdText) | Out-Null
    }
}
finally {
    $env:TUTOR_SERVICE_URL = $prevTutor
    $env:REVIEW_SERVICE_URL = $prevReview
    $env:SUMMARY_SERVICE_URL = $prevSummary
    $env:QGEN_SERVICE_URL = $prevQgen
    $env:QGEN_LLM_ENV_FILE = $prevQgenEnvFile
    $env:AI_GATEWAY_INTERNAL_KEY = $prevKey
    $env:ALLOW_INSECURE_NO_AUTH = $prevAllowNoAuth
}

Write-Host ''
Write-Host 'Launched local AI stack. Configure CodeBac.Backend locally (appsettings.Local.json / user-secrets):'
Write-Host '  AiService:BaseUrl = http://127.0.0.1:8200'
if ($InternalKey) {
    Write-Host '  AiService:InternalKey = <matching shared secret>'
}
Write-Host 'Then verify with: .\scripts\smoke-test-ai.ps1'
