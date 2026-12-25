<#
.SYNOPSIS
    Post-deployment smoke test for CodeBac API + sandboxed Python runner (H3).
    Verifies: health, runner health (optional), Vercel CORS preflight, optional student
    registration, login, curriculum lesson read, and one sandboxed Python code run.

.EXAMPLE
    .\scripts\smoke-test-deploy.ps1 `
      -BaseUrl https://codebac-api.onrender.com `
      -RunnerUrl https://codebac-runner.onrender.com `
      -Email student@example.com `
      -Password 'YourPassword1!'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BaseUrl,
    [string]$RunnerUrl = '',
    [string]$FrontendOrigin = 'https://codebac.vercel.app',
    [string]$Email = '',
    [string]$Password = '',
    [string]$Token = '',
    [switch]$TestRegister
)

$ErrorActionPreference = 'Stop'
$base = $BaseUrl.TrimEnd('/')

Write-Host "==> 1. API health check: $base/health"
$health = Invoke-RestMethod -Method Get -Uri "$base/health"
if ($health.status -ne 'healthy') { throw "API health check failed: $($health | ConvertTo-Json -Compress)" }
Write-Host "   API healthy: $($health.service)"

if ($RunnerUrl) {
    $runner = $RunnerUrl.TrimEnd('/')
    Write-Host "==> 1b. Runner health check: $runner/health"
    $runnerHealth = Invoke-RestMethod -Method Get -Uri "$runner/health"
    if ($runnerHealth.status -ne 'healthy') { throw "Runner health check failed: $($runnerHealth | ConvertTo-Json -Compress)" }
    Write-Host "   Runner healthy"
}

Write-Host "==> 2. CORS preflight check for $FrontendOrigin"
$corsResp = Invoke-WebRequest -Method Options -Uri "$base/api/v1/subjects" -UseBasicParsing -Headers @{
    'Origin'                         = $FrontendOrigin
    'Access-Control-Request-Method'  = 'GET'
    'Access-Control-Request-Headers' = 'authorization'
}
$acao = ($corsResp.Headers['Access-Control-Allow-Origin'] -join ',')
$acac = ($corsResp.Headers['Access-Control-Allow-Credentials'] -join ',')
if ($acao -ne $FrontendOrigin) { throw "CORS failed: expected Access-Control-Allow-Origin=$FrontendOrigin, got '$acao'" }
if ($acac -ne 'true') { throw "CORS failed: expected Access-Control-Allow-Credentials=true, got '$acac'" }
Write-Host "   CORS preflight OK"

if ($TestRegister) {
    Write-Host "==> 3. Registration check: POST /api/v1/auth/register/student"
    $regEmail = "smoke_$([guid]::NewGuid().ToString('N').Substring(0, 12))@codebac.test"
    $regBody = @{
        fullName        = 'Deploy Smoke'
        email           = $regEmail
        password        = 'SmokePass123!'
        confirmPassword = 'SmokePass123!'
    } | ConvertTo-Json
    $regResp = Invoke-WebRequest -Method Post -Uri "$base/api/v1/auth/register/student" `
        -ContentType 'application/json' -Body $regBody -UseBasicParsing
    if ($regResp.StatusCode -ne 201) { throw "Registration expected 201, got $($regResp.StatusCode)" }
    Write-Host "   Registration OK (201 Created for $regEmail)"
}

if (-not $Token) {
    if (-not $Email -or -not $Password) {
        throw "Provide -Token or both -Email and -Password (confirmed student account)."
    }
    Write-Host "==> 4. Login: POST /api/v1/auth/login"
    $loginBody = @{ email = $Email; password = $Password } | ConvertTo-Json
    $auth = Invoke-RestMethod -Method Post -Uri "$base/api/v1/auth/login" `
        -ContentType 'application/json' -Body $loginBody
    if (-not $auth.accessToken) { throw "Login did not return accessToken." }
    $Token = $auth.accessToken
    Write-Host "   Login OK (JWT issued)"
}

$authHeaders = @{ Authorization = "Bearer $Token"; Accept = 'application/json' }

Write-Host "==> 5. Curriculum & lesson read"
$subjects = Invoke-RestMethod -Method Get -Uri "$base/api/v1/subjects" -Headers $authHeaders
if (-not $subjects -or $subjects.Count -eq 0) { throw "No subjects returned." }
$units = Invoke-RestMethod -Method Get -Uri "$base/api/v1/subjects/$($subjects[0].id)/units" -Headers $authHeaders
$firstLesson = $units | ForEach-Object { $_.lessons } | Select-Object -First 1
if (-not $firstLesson) { throw "No lessons returned." }
$lesson = Invoke-RestMethod -Method Get -Uri "$base/api/v1/lessons/$($firstLesson.id)" -Headers $authHeaders
Write-Host "   Lesson read OK: $($lesson.titleEn)"

Write-Host "==> 6. Sandboxed Python code run: POST /api/v1/code/run"
$runBody = @{ language = 'python'; code = 'print(1 + 1)'; stdin = '' } | ConvertTo-Json
$run = Invoke-RestMethod -Method Post -Uri "$base/api/v1/code/run" `
    -Headers $authHeaders -ContentType 'application/json' -Body $runBody
$stdout = "$($run.stdout)".Trim()
if (-not $run.success -or ($stdout -ne '2')) {
    throw "Code run smoke check failed: $($run | ConvertTo-Json -Compress)"
}
Write-Host "   Code run OK: stdout=2"

Write-Host "ALL DEPLOYMENT SMOKE CHECKS PASSED."

