<#
.SYNOPSIS
    Live end-to-end smoke test for CodeBac.WebApi -> ai-gateway -> upstream AI services (AI-6).
    Verifies: gateway liveness/readiness, API health, in-scope & out-of-scope RAG Tutor,
    optional structured code review polling, optional Socratic hint, and optional admin PDF summary.

.EXAMPLE
    .\scripts\smoke-test-ai.ps1 `
      -StudentEmail student@codebac.test `
      -StudentPassword 'YourPassword1!' `
      -ExerciseId '00000000-0000-0000-0000-000000000000' `
      -ExerciseCode 'print(int(input()) + int(input()))' `
      -AdminEmail admin@codebac.test `
      -AdminPassword 'YourAdminPassword1!'
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://127.0.0.1:5118',
    [string]$GatewayUrl = 'http://127.0.0.1:8200',
    [string]$InternalKey = '',
    [string]$StudentEmail = '',
    [string]$StudentPassword = '',
    [string]$StudentToken = '',
    [string]$ExerciseId = '',
    [string]$ExerciseCode = '',
    [string]$AdminEmail = '',
    [string]$AdminPassword = '',
    [string]$AdminToken = '',
    [switch]$SkipCodeReview,
    [switch]$SkipHint,
    [switch]$SkipSummary,
    [switch]$SkipQuestionGen
)

$ErrorActionPreference = 'Stop'
$base = $BaseUrl.TrimEnd('/')
$gw = $GatewayUrl.TrimEnd('/')
$skippedChecks = @()

function Get-AccessToken {
    param([string]$Email, [string]$Password, [string]$Label)
    $loginBody = @{ email = $Email; password = $Password } | ConvertTo-Json
    $auth = Invoke-RestMethod -Method Post -Uri "$base/api/v1/auth/login" `
        -ContentType 'application/json' -Body $loginBody
    if (-not $auth.accessToken) {
        throw "$Label login did not return accessToken."
    }
    return $auth.accessToken
}

Write-Host "==> 1. AI Gateway & API health checks"
$gwHealth = Invoke-RestMethod -Method Get -Uri "$gw/health"
if ($gwHealth.status -ne 'healthy') {
    throw "AI Gateway liveness failed: $($gwHealth | ConvertTo-Json -Compress)"
}
Write-Host "   AI Gateway healthy: $($gwHealth.service)"

$gwHeaders = @{}
if ($InternalKey) {
    $gwHeaders['X-Internal-Key'] = $InternalKey
}
$gwInternal = Invoke-RestMethod -Method Get -Uri "$gw/internal/health" -Headers $gwHeaders
Write-Host "   AI Gateway /internal/health: ok=$($gwInternal.ok) services=$($gwInternal.services | ConvertTo-Json -Compress)"

$apiHealth = Invoke-RestMethod -Method Get -Uri "$base/health"
if ($apiHealth.status -ne 'healthy') {
    throw "API health check failed: $($apiHealth | ConvertTo-Json -Compress)"
}
Write-Host "   API healthy: $($apiHealth.service)"

if (-not $StudentToken) {
    if (-not $StudentEmail -or -not $StudentPassword) {
        throw 'Provide -StudentToken or both -StudentEmail and -StudentPassword.'
    }
    Write-Host '==> 2. Student login'
    $StudentToken = Get-AccessToken -Email $StudentEmail -Password $StudentPassword -Label 'Student'
    Write-Host '   Student login OK'
}

$studentHeaders = @{ Authorization = "Bearer $StudentToken"; Accept = 'application/json' }

Write-Host '==> 3. Discovering active lesson'
$subjects = Invoke-RestMethod -Method Get -Uri "$base/api/v1/subjects" -Headers $studentHeaders
if (-not $subjects -or $subjects.Count -eq 0) {
    throw 'No active subjects found.'
}
$units = Invoke-RestMethod -Method Get -Uri "$base/api/v1/subjects/$($subjects[0].id)/units" -Headers $studentHeaders
$firstLesson = $units | ForEach-Object { $_.lessons } | Select-Object -First 1
if (-not $firstLesson) {
    throw 'No active lessons found.'
}
$lessonDetail = Invoke-RestMethod -Method Get -Uri "$base/api/v1/lessons/$($firstLesson.id)" -Headers $studentHeaders
Write-Host "   Using lesson: $($lessonDetail.titleEn) ($($lessonDetail.id), exerciseCount=$($lessonDetail.exerciseCount))"

Write-Host '==> 4. RAG Tutor - in-curriculum query'
# Pure-ASCII JSON unicode escapes keep this script safe under Windows PowerShell 5.1 (no UTF-8 BOM required).
$inScopeJson = '{"query":"\u0645\u0627 \u0627\u0644\u0641\u0631\u0642 \u0628\u064a\u0646 \u0627\u0644\u0628\u064a\u0627\u0646\u0627\u062a \u0648\u0627\u0644\u0645\u0639\u0644\u0648\u0645\u0627\u062a\u061f","language":"ar"}'
$inScope = Invoke-RestMethod -Method Post -Uri "$base/api/v1/ai/tutor" `
    -Headers $studentHeaders -ContentType 'application/json; charset=utf-8' `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($inScopeJson))
if ([string]::IsNullOrWhiteSpace($inScope.answer) -or $inScope.outOfScope -eq $true) {
    throw "In-scope tutor check failed: $($inScope | ConvertTo-Json -Compress)"
}
Write-Host "   In-scope tutor OK (sources=$($inScope.sources.Count))"

Write-Host '==> 5. RAG Tutor - out-of-curriculum query'
$outScopeJson = '{"query":"\u0645\u0627 \u0647\u064a \u0623\u0641\u0636\u0644 \u0648\u0635\u0641\u0629 \u0644\u0639\u0645\u0644 \u0627\u0644\u0628\u064a\u062a\u0632\u0627 \u0627\u0644\u0625\u064a\u0637\u0627\u0644\u064a\u0629 \u0641\u064a \u0627\u0644\u0645\u0646\u0632\u0644\u061f","lessonId":"' + $lessonDetail.id + '","language":"ar"}'
$outScope = Invoke-RestMethod -Method Post -Uri "$base/api/v1/ai/tutor" `
    -Headers $studentHeaders -ContentType 'application/json; charset=utf-8' `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($outScopeJson))
if ($outScope.outOfScope -ne $true) {
    throw "Out-of-scope tutor check failed (expected outOfScope=true): $($outScope | ConvertTo-Json -Compress)"
}
Write-Host '   Out-of-scope tutor OK (outOfScope=true)'

if (-not $SkipCodeReview) {
    if ([string]::IsNullOrWhiteSpace($ExerciseId)) {
        Write-Host '==> 6. Structured code review skipped (pass -ExerciseId and -ExerciseCode to test).'
        $skippedChecks += 'code-review (-ExerciseId not provided)'
    } else {
        Write-Host '==> 6. Structured code review polling'
        $codeToSubmit = if ([string]::IsNullOrWhiteSpace($ExerciseCode)) { 'print(0)' } else { $ExerciseCode }
        $submitBody = @{ code = $codeToSubmit } | ConvertTo-Json
        $sub = Invoke-RestMethod -Method Post -Uri "$base/api/v1/exercises/$ExerciseId/submit" `
            -Headers $studentHeaders -ContentType 'application/json' -Body $submitBody
        Write-Host "   Submitted exercise (submissionId=$($sub.submissionId), isCorrect=$($sub.isCorrect))"

        if ($sub.isCorrect -eq $true) {
            $review = $null
            for ($i = 0; $i -lt 15; $i++) {
                Start-Sleep -Seconds 2
                $review = Invoke-RestMethod -Method Get `
                    -Uri "$base/api/v1/exercises/$ExerciseId/submissions/$($sub.submissionId)/review" `
                    -Headers $studentHeaders
                if ($review.status -ne 'pending') {
                    break
                }
            }
            if (-not $review -or $review.status -ne 'available') {
                throw "Code review polling did not reach 'available' (final status=$($review.status))."
            }
            $suggestionCount = if ($review.suggestions) { $review.suggestions.Count } else { 0 }
            Write-Host "   Code review OK (status=$($review.status), looksCorrect=$($review.looksCorrect), suggestions=$suggestionCount)"
        } else {
            Write-Host '   Submission did not pass all tests; skipping async review poll (pass a passing -ExerciseCode).'
            $skippedChecks += 'code-review (submission did not pass tests)'
        }
    }
}

if (-not $SkipHint) {
    if ([string]::IsNullOrWhiteSpace($ExerciseId)) {
        Write-Host '==> 7. Socratic hint skipped (pass -ExerciseId to test).'
        $skippedChecks += 'hint (-ExerciseId not provided)'
    } else {
        Write-Host '==> 7. Socratic hint request'
        try {
            $hint = Invoke-RestMethod -Method Post -Uri "$base/api/v1/exercises/$ExerciseId/hints" `
                -Headers $studentHeaders
            if ([string]::IsNullOrWhiteSpace($hint.content)) {
                throw "Hint returned empty content: $($hint | ConvertTo-Json -Compress)"
            }
            Write-Host "   Hint OK (hintNumber=$($hint.hintNumber), isFallback=$($hint.isFallback), remaining=$($hint.hintsRemaining))"
        } catch {
            $statusCode = $null
            if ($_.Exception.Response) {
                $statusCode = [int]$_.Exception.Response.StatusCode
            }
            if ($statusCode -eq 409) {
                Write-Host '   Hint quota already exhausted for this student/exercise (409 HINT_LIMIT_REACHED); skipping.'
                $skippedChecks += 'hint (quota exhausted)'
            } else {
                throw
            }
        }
    }
}

if (-not $SkipSummary -and ($AdminToken -or ($AdminEmail -and $AdminPassword))) {
    Write-Host '==> 8. Admin lesson summary AI generation'
    if (-not $AdminToken) {
        $AdminToken = Get-AccessToken -Email $AdminEmail -Password $AdminPassword -Label 'Admin'
    }
    $adminHeaders = @{ Authorization = "Bearer $AdminToken"; Accept = 'application/json' }
    $summaryBody = @{
        lessonId        = $lessonDetail.id
        startPage       = 5
        endPage         = 7
        includeGlossary = $true
    } | ConvertTo-Json
    $summaryResp = Invoke-RestMethod -Method Post -Uri "$base/api/v1/admin/ai/generate-summary" `
        -Headers $adminHeaders -ContentType 'application/json' -Body $summaryBody
    if (-not $summaryResp.summaryRevisionId) {
        throw "Summary generation did not return summaryRevisionId: $($summaryResp | ConvertTo-Json -Compress)"
    }
    Write-Host "   Summary draft OK (summaryRevisionId=$($summaryResp.summaryRevisionId), glossaryRevisions=$($summaryResp.glossaryRevisionIds.Count))"
} else {
    Write-Host '==> 8. Admin lesson summary check skipped (pass -AdminToken or -AdminEmail/-AdminPassword to enable).'
    $skippedChecks += 'summary (admin credentials not provided)'
}

if (-not $SkipQuestionGen -and ($AdminToken -or ($AdminEmail -and $AdminPassword))) {
    Write-Host '==> 9. Admin AI question generation (External LLM / upstream)'
    if (-not $AdminToken) {
        $AdminToken = Get-AccessToken -Email $AdminEmail -Password $AdminPassword -Label 'Admin'
    }
    $adminHeaders = @{ Authorization = "Bearer $AdminToken"; Accept = 'application/json' }
    $qgenBody = @{
        lessonId       = $lessonDetail.id
        mcqCount       = 1
        trueFalseCount = 1
        difficulty     = 'Medium'
    } | ConvertTo-Json
    $qgenResp = Invoke-RestMethod -Method Post -Uri "$base/api/v1/admin/ai/generate-questions" `
        -Headers $adminHeaders -ContentType 'application/json' -Body $qgenBody -TimeoutSec 135
    if (-not $qgenResp.revisionIds -or $qgenResp.revisionsCreated -lt 1) {
        throw "Question generation returned zero revisions: $($qgenResp | ConvertTo-Json -Compress)"
    }
    Write-Host "   Question generation OK (requested=$($qgenResp.requestedCount), revisionsCreated=$($qgenResp.revisionsCreated))"
} else {
    Write-Host '==> 9. Admin AI question generation skipped (pass -AdminToken or -AdminEmail/-AdminPassword to enable).'
    $skippedChecks += 'question-gen (admin credentials not provided or skipped)'
}

if ($skippedChecks.Count -gt 0) {
    Write-Host ("AI SMOKE CHECKS PASSED WITH SKIPPED CHECKS: {0}" -f ($skippedChecks -join '; '))
} else {
    Write-Host 'ALL AI SMOKE CHECKS PASSED.'
}
