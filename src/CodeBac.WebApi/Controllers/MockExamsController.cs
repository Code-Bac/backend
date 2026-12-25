using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.Interfaces;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

/// <summary>
/// Timed mock exam engine (Task BE-15). Attempts follow the same durable-expiry and
/// advisory-lock discipline as the quiz engine: one active attempt per (student, exam),
/// deadlines enforced with a 1-minute grace, and expired attempts auto-sealed either on
/// the next request or by <see cref="Infrastructure.BackgroundJobs.AttemptExpirationWorker"/>.
/// </summary>
[ApiController]
[Route("api/v1/mock-exams")]
[Authorize(Roles = "student")]
public class MockExamsController : ControllerBase
{
    private const int PointsPerCorrectAnswer = 5;

    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly IIdempotencyService _idempotency;
    private readonly IPointsService _points;
    private readonly IRecommendationService _recommendations;
    private readonly ILogger<MockExamsController> _logger;

    public MockExamsController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        TimeProvider timeProvider,
        IIdempotencyService idempotency,
        IPointsService points,
        IRecommendationService recommendations,
        ILogger<MockExamsController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _idempotency = idempotency;
        _points = points;
        _recommendations = recommendations;
        _logger = logger;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    // GET /api/v1/mock-exams?subjectId=...
    [HttpGet]
    public async Task<ActionResult<List<MockExamSummaryDto>>> GetExams(
        [FromQuery] Guid? subjectId, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var exams = await _db.MockExams
            .AsNoTracking()
            .WhereActive()
            .Where(e => subjectId == null || e.SubjectId == subjectId)
            .OrderBy(e => e.CreatedAt)
            .Select(e => new
            {
                e.Id,
                e.SubjectId,
                SubjectTitle = e.Subject.TitleEn,
                e.Title,
                e.DurationMinutes,
                e.MaxAttempts,
                QuestionCount = e.Questions.Count(mq => !mq.Question.IsDeleted
                                                        && !mq.Question.Lesson.IsDeleted
                                                        && !mq.Question.Lesson.Unit.IsDeleted
                                                        && !mq.Question.Lesson.Unit.Subject.IsDeleted),
                AttemptsUsed = e.Attempts.Count(a => a.SubmittedAt != null),
                BestScore = e.Attempts
                    .Where(a => a.SubmittedAt != null)
                    .OrderByDescending(a => a.Score)
                    .Select(a => (decimal?)a.Score)
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        var result = exams.Select(e => new MockExamSummaryDto(
            e.Id,
            e.SubjectId,
            e.SubjectTitle,
            e.Title,
            e.DurationMinutes,
            e.MaxAttempts,
            e.QuestionCount,
            e.AttemptsUsed,
            Math.Max(0, e.MaxAttempts - e.AttemptsUsed),
            e.BestScore)).ToList();

        return Ok(result);
    }

    // GET /api/v1/mock-exams/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<MockExamDetailDto>> GetExam(Guid id, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var exam = await _db.MockExams
            .AsNoTracking()
            .WhereActive()
            .Where(e => e.Id == id)
            .Select(e => new
            {
                e.Id,
                e.SubjectId,
                SubjectTitle = e.Subject.TitleEn,
                e.Title,
                e.DurationMinutes,
                e.MaxAttempts,
                e.ScorePolicy,
                AttemptsUsed = e.Attempts.Count(a => a.StudentId == studentId && a.SubmittedAt != null),
                BestScore = e.Attempts
                    .Where(a => a.StudentId == studentId && a.SubmittedAt != null)
                    .OrderByDescending(a => a.Score)
                    .Select(a => (decimal?)a.Score)
                    .FirstOrDefault(),
                Questions = e.Questions
                    .Where(mq => !mq.Question.IsDeleted
                                 && !mq.Question.Lesson.IsDeleted
                                 && !mq.Question.Lesson.Unit.IsDeleted
                                 && !mq.Question.Lesson.Unit.Subject.IsDeleted)
                    .OrderBy(mq => mq.OrderIndex)
                    .ThenBy(mq => mq.QuestionId)
                    .Select(mq => new
                    {
                        mq.QuestionId,
                        mq.Question.QuestionText,
                        mq.Question.Difficulty,
                        mq.Question.TextbookReference,
                        mq.OrderIndex,
                        Options = mq.Question.Options
                            .OrderBy(o => o.Id)
                            .Select(o => new AnswerOptionDto(o.Id, o.OptionText))
                            .ToList()
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        if (exam is null)
        {
            throw new NotFoundException("Mock exam", id);
        }

        var questions = exam.Questions
            .Select(q => new MockExamQuestionDto(
                q.QuestionId,
                q.QuestionText,
                q.OrderIndex,
                q.Options,
                DifficultyNormalizer.NormalizeOptional(q.Difficulty),
                q.TextbookReference))
            .ToList();

        return Ok(new MockExamDetailDto(
            exam.Id,
            exam.SubjectId,
            exam.SubjectTitle,
            exam.Title,
            exam.DurationMinutes,
            exam.MaxAttempts,
            exam.ScorePolicy,
            questions.Count,
            exam.AttemptsUsed,
            Math.Max(0, exam.MaxAttempts - exam.AttemptsUsed),
            exam.BestScore,
            questions));
    }

    // POST /api/v1/mock-exams/{id}/attempts (canonical spec route)
    // POST /api/v1/mock-exams/{id}/start (legacy alias)
    [HttpPost("{id:guid}/attempts")]
    [HttpPost("{id:guid}/start")]
    public async Task<ActionResult<MockExamStartDto>> StartExam(Guid id, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"mockexam-start:{studentId}:{id}",
            requestPayload: null,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteStartExamAsync(id, studentId, token),
            ct);
    }

    private async Task<MockExamStartDto> ExecuteStartExamAsync(Guid id, Guid studentId, CancellationToken ct)
    {
        var exam = await _db.MockExams
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        if (exam is null)
        {
            throw new NotFoundException("Mock exam", id);
        }

        var now = UtcNow;
        MockExamStartDto result;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('exam:' || {studentId} || ':' || {id}));", ct);

            var active = await _db.MockExamAttempts
                .FirstOrDefaultAsync(a => a.StudentId == studentId
                                          && a.ExamId == id
                                          && a.SubmittedAt == null, ct);

            if (active is not null)
            {
                var expiresAt = active.GetExpiresAt(exam.DurationMinutes);

                if (active.IsExpiredAt(now, exam.DurationMinutes))
                {
                    active.MarkExpired(now);
                    await _db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    _logger.LogInformation(
                        "Mock exam attempt {AttemptId} expired at start; sealed with score 0.",
                        active.Id);

                    throw new ConflictException(
                        "The active attempt has expired and was submitted automatically.",
                        ErrorCodes.AttemptExpired,
                        new Dictionary<string, object?> { ["attemptId"] = active.Id });
                }

                throw new ConflictException(
                    "An active attempt already exists for this exam. Resume it instead of starting a new one.",
                    "ACTIVE_ATTEMPT_EXISTS",
                    new Dictionary<string, object?>
                    {
                        ["attemptId"] = active.Id,
                        ["expiresAt"] = expiresAt
                    });
            }

            var consumed = await _db.MockExamAttempts
                .CountAsync(a => a.StudentId == studentId && a.ExamId == id && a.SubmittedAt != null, ct);

            if (consumed >= exam.MaxAttempts)
            {
                throw new ConflictException(
                    $"Maximum of {exam.MaxAttempts} attempts reached for this exam.",
                    "ATTEMPT_LIMIT_REACHED",
                    new Dictionary<string, object?>
                    {
                        ["maxAttempts"] = exam.MaxAttempts,
                        ["consumedAttempts"] = consumed
                    });
            }

            var questions = await _db.MockExamQuestions
                .AsNoTracking()
                .WhereActive()
                .Where(q => q.ExamId == id)
                .OrderBy(q => q.OrderIndex)
                .Select(q => q.QuestionId)
                .ToListAsync(ct);

            if (questions.Count == 0)
            {
                throw new ConflictException("No questions are assigned to this exam.", "EXAM_BANK_EMPTY");
            }

            var attempt = new MockExamAttempt
            {
                StudentId = studentId,
                ExamId = id,
                StartedAt = now,
                CreatedAt = now
            };
            _db.MockExamAttempts.Add(attempt);

            // Pre-allocated placeholders keep the question set stable across the exam
            // (same zero-schema pattern as the quiz engine).
            foreach (var questionId in questions)
            {
                _db.MockExamAnswers.Add(new MockExamAnswer
                {
                    AttemptId = attempt.Id,
                    QuestionId = questionId,
                    SelectedOptionId = null,
                    IsCorrect = false,
                    CreatedAt = now
                });
            }

            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            _logger.LogInformation(
                "Started mock exam attempt {AttemptId} for student {StudentId} on exam {ExamId} ({Count} questions).",
                attempt.Id, studentId, id, questions.Count);

            result = new MockExamStartDto(
                attempt.Id,
                attempt.StartedAt,
                exam.DurationMinutes,
                attempt.GetExpiresAt(exam.DurationMinutes),
                questions.Count,
                consumed + 1,
                Math.Max(0, exam.MaxAttempts - consumed - 1));
        }

        return result;
    }

    // GET /api/v1/mock-exams/{id}/attempts/{attemptId}
    [HttpGet("{id:guid}/attempts/{attemptId:guid}")]
    public async Task<ActionResult<MockExamAttemptDto>> GetAttempt(Guid id, Guid attemptId, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var exam = await _db.MockExams
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        if (exam is null)
        {
            throw new NotFoundException("Mock exam", id);
        }

        var now = UtcNow;
        MockExamAttempt attempt;
        DateTime expiresAt;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('exam:' || {studentId} || ':' || {id}));", ct);

            // Ownership mismatch is reported as 404 so attempts are not enumerable.
            var foundAttempt = await _db.MockExamAttempts
                .FirstOrDefaultAsync(a => a.Id == attemptId && a.ExamId == id && a.StudentId == studentId, ct);

            if (foundAttempt is null)
            {
                throw new NotFoundException("Mock exam attempt", attemptId);
            }

            attempt = foundAttempt;
            expiresAt = attempt.GetExpiresAt(exam.DurationMinutes);

            if (attempt.SubmittedAt == null && attempt.IsExpiredAt(now, exam.DurationMinutes))
            {
                attempt.MarkExpired(now);
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                throw new ConflictException(
                    "The attempt has expired and was submitted automatically.",
                    ErrorCodes.AttemptExpired,
                    new Dictionary<string, object?> { ["attemptId"] = attempt.Id });
            }
        }

        if (attempt.SubmittedAt != null)
        {
            throw new ConflictException(
                "This attempt has already been submitted.",
                ErrorCodes.AttemptAlreadySubmitted,
                new Dictionary<string, object?> { ["attemptId"] = attempt.Id });
        }

        var answers = await _db.MockExamAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == attemptId)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new
            {
                a.QuestionId,
                Text = a.Question.QuestionText,
                a.Question.Difficulty,
                a.Question.TextbookReference,
                Options = a.Question.Options
                    .Select(o => new AnswerOptionDto(o.Id, o.OptionText))
                    .ToList()
            })
            .ToListAsync(ct);

        var questions = answers
            .Select((a, index) => new MockExamQuestionDto(
                a.QuestionId,
                a.Text,
                index,
                a.Options.OrderBy(_ => Random.Shared.Next()).ToList(),
                DifficultyNormalizer.NormalizeOptional(a.Difficulty),
                a.TextbookReference))
            .ToList();

        var remainingSeconds = (int)Math.Max(0, Math.Floor((expiresAt - now).TotalSeconds));

        return Ok(new MockExamAttemptDto(
            attempt.Id,
            attempt.ExamId,
            attempt.StartedAt,
            expiresAt,
            remainingSeconds,
            questions.Count,
            questions));
    }

    // POST /api/v1/mock-exams/{id}/attempts/{attemptId}/submit
    [HttpPost("{id:guid}/attempts/{attemptId:guid}/submit")]
    public async Task<ActionResult<MockExamResultDto>> SubmitExam(
        Guid id, Guid attemptId, [FromBody] MockExamSubmitRequest request, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"mockexam-submit:{studentId}:{id}:{attemptId}",
            requestPayload: request,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteSubmitExamAsync(id, attemptId, studentId, request, token),
            ct);
    }

    private async Task<MockExamResultDto> ExecuteSubmitExamAsync(
        Guid id, Guid attemptId, Guid studentId, MockExamSubmitRequest request, CancellationToken ct)
    {
        var exam = await _db.MockExams
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(e => e.Id == id, ct);

        if (exam is null)
        {
            throw new NotFoundException("Mock exam", id);
        }

        var now = UtcNow;
        MockExamResultDto result;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('exam:' || {studentId} || ':' || {id}));", ct);

            var attempt = await _db.MockExamAttempts
                .FirstOrDefaultAsync(a => a.Id == attemptId && a.ExamId == id && a.StudentId == studentId, ct);

            if (attempt is null)
            {
                throw new NotFoundException("Mock exam attempt", attemptId);
            }

            if (attempt.SubmittedAt != null)
            {
                throw new ConflictException(
                    "This attempt has already been submitted.",
                    "ATTEMPT_ALREADY_SUBMITTED",
                    new Dictionary<string, object?> { ["attemptId"] = attempt.Id });
            }

            var expiresAt = attempt.GetExpiresAt(exam.DurationMinutes);
            if (attempt.IsExpiredAt(now, exam.DurationMinutes))
            {
                // Durable expiry: seal first, commit, then reject.
                attempt.MarkExpired(now);
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                _logger.LogInformation(
                    "Mock exam attempt {AttemptId} expired during submit at {ExpiresAt}.",
                    attempt.Id, expiresAt);

                throw new ConflictException(
                    "The attempt has expired and was submitted automatically.",
                    ErrorCodes.AttemptExpired,
                    new Dictionary<string, object?>
                    {
                        ["attemptId"] = attempt.Id,
                        ["expiredAt"] = expiresAt
                    });
            }

            var allocated = await _db.MockExamAnswers
                .Include(a => a.Question)
                    .ThenInclude(q => q.Options)
                .Where(a => a.AttemptId == attemptId)
                .OrderBy(a => a.CreatedAt)
                .ToListAsync(ct);

            if (allocated.Count == 0)
            {
                throw new ConflictException("No questions were allocated for this attempt.", "EXAM_BANK_EMPTY");
            }

            var submittedByQuestion = new Dictionary<Guid, Guid?>();
            foreach (var answer in request.Answers ?? [])
            {
                if (!submittedByQuestion.TryAdd(answer.QuestionId, answer.SelectedOptionId))
                {
                    throw new AppException(
                        $"Duplicate answer for question '{answer.QuestionId}'.",
                        "DUPLICATE_ANSWER",
                        400);
                }
            }

            foreach (var questionId in submittedByQuestion.Keys)
            {
                if (allocated.All(a => a.QuestionId != questionId))
                {
                    throw new AppException(
                        $"Question '{questionId}' is not part of this attempt.",
                        "QUESTION_NOT_IN_ATTEMPT",
                        400);
                }
            }

            // ── Grading ───────────────────────────────────────────────
            int correctCount = 0;
            var correctlyAnswered = new List<Guid>();

            foreach (var row in allocated)
            {
                submittedByQuestion.TryGetValue(row.QuestionId, out var selectedOptionId);

                if (selectedOptionId.HasValue &&
                    row.Question.Options.All(o => o.Id != selectedOptionId.Value))
                {
                    throw new AppException(
                        $"Selected option does not belong to question '{row.QuestionId}'.",
                        "INVALID_OPTION",
                        400);
                }

                var isCorrect = selectedOptionId.HasValue &&
                                row.Question.Options.Any(o => o.Id == selectedOptionId.Value && o.IsCorrect);

                row.SelectedOptionId = selectedOptionId;
                row.IsCorrect = isCorrect;

                if (isCorrect)
                {
                    correctCount++;
                    correctlyAnswered.Add(row.QuestionId);
                }
            }

            attempt.Score = correctCount;
            attempt.SubmittedAt = now;

            await _db.SaveChangesAsync(ct);

            // Points: 5 per correct answer, once per (student, question) across attempts via unified IPointsService.
            var awards = correctlyAnswered
                .Select(questionId => (PointsPerCorrectAnswer, $"mockexam:{id}:{questionId}"))
                .ToList();
            var pointsAwarded = awards.Count > 0
                ? await _points.AwardBatchOnceAsync(studentId, awards, now, ct)
                : 0;

            // Score policy: Highest keeps the best submitted attempt, Latest keeps this one.
            var finalScore = string.Equals(exam.ScorePolicy, "Highest", StringComparison.OrdinalIgnoreCase)
                ? await _db.MockExamAttempts
                    .Where(a => a.StudentId == studentId && a.ExamId == id && a.SubmittedAt != null)
                    .MaxAsync(a => a.Score, ct)
                : attempt.Score;

            await tx.CommitAsync(ct);

            if (pointsAwarded > 0)
            {
                PointsService.LogAwarded(_logger, studentId, pointsAwarded, "mock_exam_submission");
            }

            var consumedAttempts = await _db.MockExamAttempts
                .AsNoTracking()
                .CountAsync(a => a.StudentId == studentId && a.ExamId == id && a.SubmittedAt != null, ct);

            _logger.LogInformation(
                "Submitted mock exam attempt {AttemptId}: {Correct}/{Total} correct, {PointsAwarded} points, final score {FinalScore} ({Policy}).",
                attempt.Id, correctCount, allocated.Count, pointsAwarded, finalScore, exam.ScorePolicy);

            result = new MockExamResultDto(
                attempt.Id,
                "Submitted",
                attempt.Score,
                correctCount,
                allocated.Count,
                allocated.Count == 0 ? 0 : Math.Round(correctCount * 100.0m / allocated.Count, 1),
                pointsAwarded,
                finalScore,
                Math.Max(0, exam.MaxAttempts - consumedAttempts));
        }

        await _recommendations.RefreshRecommendationsAsync(studentId, ct);

        return result;
    }
}
