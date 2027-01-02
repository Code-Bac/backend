using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Application.Services;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;
using CodeBac.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/quizzes")]
[Authorize]
public class QuizzesController : ControllerBase
{
    /// <summary>Fixed allocation size per attempt (Sprint 4.1).</summary>
    private const int QuestionsPerAttempt = 5;

    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly AssessmentOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly IPointsService _points;
    private readonly IWeakTopicService _weakTopics;
    private readonly IRecommendationService _recommendations;
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<QuizzesController> _logger;

    public QuizzesController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        IOptions<AssessmentOptions> options,
        TimeProvider timeProvider,
        IPointsService points,
        IWeakTopicService weakTopics,
        IRecommendationService recommendations,
        IIdempotencyService idempotency,
        ILogger<QuizzesController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _options = options.Value;
        _timeProvider = timeProvider;
        _points = points;
        _weakTopics = weakTopics;
        _recommendations = recommendations;
        _idempotency = idempotency;
        _logger = logger;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    // GET /api/v1/quizzes?lessonId=...&unitId=...&page=1&pageSize=20
    [HttpGet]
    public async Task<ActionResult<PagedResult<QuizListItemDto>>> GetQuizzes(
        [FromQuery] Guid? lessonId = null,
        [FromQuery] Guid? unitId = null,
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.Quizzes
            .AsNoTracking()
            .WhereActive();

        if (lessonId.HasValue)
        {
            var targetLessonId = lessonId.Value;
            query = query.Where(q => q.LessonId == targetLessonId);
        }

        if (unitId.HasValue)
        {
            var targetUnitId = unitId.Value;
            query = query.Where(q => q.Lesson.UnitId == targetUnitId);
        }

        var quizPage = await query
            .OrderBy(q => q.Lesson.Unit.OrderIndex)
            .ThenBy(q => q.Lesson.OrderIndex)
            .ThenBy(q => q.CreatedAt)
            .ThenBy(q => q.Id)
            .Select(q => new
            {
                q.Id,
                q.LessonId,
                UnitId = q.Lesson.UnitId,
                q.Title,
                q.MaxAttempts,
                q.ScorePolicy,
                QuestionCount = q.QuizQuestions.Count(qq =>
                    !qq.Question.IsDeleted
                    && !qq.Question.Lesson.IsDeleted
                    && !qq.Question.Lesson.Unit.IsDeleted
                    && !qq.Question.Lesson.Unit.Subject.IsDeleted)
            })
            .ToPagedResultAsync(page, pageSize, ct);

        var studentId = _currentUser.UserId;
        var quizIds = quizPage.Items.Select(q => q.Id).ToList();

        var attemptsByQuiz = quizIds.Count > 0 && studentId != Guid.Empty
            ? (await _db.QuizAttempts
                .AsNoTracking()
                .Where(a => a.StudentId == studentId
                            && quizIds.Contains(a.QuizId)
                            && (a.SubmittedAt != null || a.Status == QuizAttemptStatus.Expired))
                .Select(a => new
                {
                    a.QuizId,
                    a.AttemptNumber,
                    a.Score,
                    a.Status,
                    a.SubmittedAt
                })
                .ToListAsync(ct))
                .GroupBy(a => a.QuizId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : [];

        var items = quizPage.Items.Select(q =>
        {
            var maxAttempts = q.MaxAttempts > 0 ? q.MaxAttempts : _options.Quiz.MaxAttempts;
            var canonicalPolicy = QuizScorePolicyCalculator.NormalizePolicy(q.ScorePolicy);
            attemptsByQuiz.TryGetValue(q.Id, out var attempts);

            var attemptsUsed = attempts?.Count ?? 0;
            var attemptsRemaining = Math.Max(0, maxAttempts - attemptsUsed);

            decimal? bestScore = null;
            decimal? latestScore = null;
            decimal? countedScore = null;

            if (attempts is { Count: > 0 })
            {
                var submitted = attempts
                    .Where(a => a.Status == QuizAttemptStatus.Submitted && a.SubmittedAt != null)
                    .ToList();
                if (submitted.Count > 0)
                {
                    var scores = submitted.Select(a => a.Score).ToList();
                    bestScore = scores.Max();
                    latestScore = submitted
                        .OrderByDescending(a => a.AttemptNumber)
                        .ThenByDescending(a => a.SubmittedAt)
                        .First()
                        .Score;
                    countedScore = QuizScorePolicyCalculator
                        .Evaluate(canonicalPolicy, scores, latestScore.Value)
                        .CountedScore;
                }
            }

            return new QuizListItemDto(
                q.Id,
                q.LessonId,
                q.UnitId,
                q.Title,
                q.QuestionCount,
                maxAttempts,
                attemptsUsed,
                attemptsRemaining,
                canonicalPolicy,
                countedScore,
                bestScore,
                latestScore);
        }).ToList();

        return Ok(new PagedResult<QuizListItemDto>
        {
            Items = items,
            Page = quizPage.Page,
            PageSize = quizPage.PageSize,
            TotalCount = quizPage.TotalCount
        });
    }

    // GET /api/v1/quizzes/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<QuizDto>> GetQuiz(Guid id, CancellationToken ct)
    {
        var quiz = await _db.Quizzes
            .AsNoTracking()
            .WhereActive()
            .Where(q => q.Id == id)
            .Select(q => new QuizDto(
                q.Id,
                q.LessonId,
                q.Title,
                q.MaxAttempts,
                q.ScorePolicy,
                q.QuizQuestions.Count(qq => !qq.Question.IsDeleted
                                            && !qq.Question.Lesson.IsDeleted
                                            && !qq.Question.Lesson.Unit.IsDeleted
                                            && !qq.Question.Lesson.Unit.Subject.IsDeleted)))
            .FirstOrDefaultAsync(ct);

        if (quiz is null)
        {
            throw new NotFoundException("Quiz", id);
        }

        return Ok(quiz);
    }

    // POST /api/v1/quizzes/{id}/attempts (canonical spec route)
    // POST /api/v1/quizzes/{id}/start (legacy alias)
    [HttpPost("{id:guid}/attempts")]
    [HttpPost("{id:guid}/start")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<QuizResultDto>> StartQuiz(Guid id, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"quiz-start:{studentId}:{id}",
            requestPayload: null,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteStartQuizAsync(id, studentId, token),
            ct);
    }

    private async Task<QuizResultDto> ExecuteStartQuizAsync(Guid id, Guid studentId, CancellationToken ct)
    {
        var quiz = await _db.Quizzes
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(q => q.Id == id, ct);

        if (quiz is null)
        {
            throw new NotFoundException("Quiz", id);
        }

        var now = UtcNow;
        var durationMinutes = _options.Quiz.DurationMinutes;
        var graceMinutes = _options.Quiz.GracePeriodMinutes;
        var maxAttempts = quiz.MaxAttempts > 0 ? quiz.MaxAttempts : _options.Quiz.MaxAttempts;

        QuizResultDto result;

        // One advisory-locked transaction per (student, quiz) pair: guarantees a single
        // active attempt and a monotonic attempt number under concurrency.
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('quiz:' || {studentId} || ':' || {id}));", ct);

            var activeAttempt = await _db.QuizAttempts
                .FirstOrDefaultAsync(
                    a => a.StudentId == studentId
                         && a.QuizId == id
                         && a.SubmittedAt == null
                         && a.Status == QuizAttemptStatus.InProgress,
                    ct);

            if (activeAttempt is not null)
            {
                var expiresAt = activeAttempt.GetExpiresAt(durationMinutes, graceMinutes);

                if (activeAttempt.IsExpiredAt(now, durationMinutes, graceMinutes))
                {
                    // Durable expiry: the consumed slot is committed *before* the 409 is written.
                    activeAttempt.MarkExpired(now);
                    await _db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    _logger.LogInformation(
                        "Quiz attempt {AttemptId} for student {StudentId} expired at {ExpiresAt}.",
                        activeAttempt.Id, studentId, expiresAt);

                    throw new ConflictException(
                        "The active attempt has expired and was submitted automatically.",
                        ErrorCodes.AttemptExpired,
                        new Dictionary<string, object?>
                        {
                            ["attemptId"] = activeAttempt.Id,
                            ["attemptNumber"] = activeAttempt.AttemptNumber,
                            ["expiredAt"] = expiresAt
                        });
                }

                throw new ConflictException(
                    "An active attempt already exists for this quiz. Resume it instead of starting a new one.",
                    ErrorCodes.ActiveAttemptExists,
                    new Dictionary<string, object?>
                    {
                        ["attemptId"] = activeAttempt.Id,
                        ["attemptNumber"] = activeAttempt.AttemptNumber,
                        ["expiresAt"] = expiresAt
                    });
            }

            var consumedAttempts = await _db.QuizAttempts
                .CountAsync(
                    a => a.StudentId == studentId
                         && a.QuizId == id
                         && (a.SubmittedAt != null || a.Status == QuizAttemptStatus.Expired),
                    ct);

            if (consumedAttempts >= maxAttempts)
            {
                throw new ConflictException(
                    $"Maximum of {maxAttempts} attempts reached for this quiz.",
                    "ATTEMPT_LIMIT_REACHED",
                    new Dictionary<string, object?>
                    {
                        ["maxAttempts"] = maxAttempts,
                        ["consumedAttempts"] = consumedAttempts
                    });
            }

            var attemptNumber = consumedAttempts + 1;

            var pool = await _db.Questions
                .AsNoTracking()
                .WhereActive()
                .Where(q => q.LessonId == quiz.LessonId)
                .Select(q => q.Id)
                .ToListAsync(ct);

            if (pool.Count == 0)
            {
                throw new ConflictException(
                    "No questions are available for this quiz.",
                    "QUIZ_BANK_EMPTY");
            }

            var alreadyAssigned = await _db.QuizAnswers
                .AsNoTracking()
                .Where(a => a.Attempt.StudentId == studentId && a.Attempt.QuizId == id)
                .Select(a => a.QuestionId)
                .Distinct()
                .ToListAsync(ct);

            var allocated = await AllocateQuestionsAsync(id, pool, alreadyAssigned, ct);

            if (allocated.Count == 0)
            {
                throw new ConflictException(
                    "No questions are available for this quiz.",
                    "QUIZ_BANK_EMPTY");
            }

            var maxScore = allocated.Count * _options.Quiz.GetPoints(null);

            var attempt = new QuizAttempt
            {
                StudentId = studentId,
                QuizId = id,
                Status = QuizAttemptStatus.InProgress,
                AttemptNumber = attemptNumber,
                MaxScore = maxScore,
                StartedAt = now,
                CreatedAt = now
            };

            _db.QuizAttempts.Add(attempt);

            // Zero-schema pre-allocation: placeholders live in QUIZ_ANSWERS with no selection.
            foreach (var questionId in allocated)
            {
                _db.QuizAnswers.Add(new QuizAnswer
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
                "Started quiz attempt {AttemptNumber} ({AttemptId}) for student {StudentId} on quiz {QuizId}. MaxScore={MaxScore}.",
                attemptNumber, attempt.Id, studentId, id, maxScore);

            result = new QuizResultDto(
                attempt.Id,
                attempt.AttemptNumber,
                attempt.StartedAt,
                durationMinutes,
                maxScore,
                Math.Max(0, maxAttempts - attemptNumber),
                allocated.Count);
        }

        return result;
    }

    // GET /api/v1/quizzes/{id}/attempts/{attemptId}
    [HttpGet("{id:guid}/attempts/{attemptId:guid}")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<QuizAttemptDto>> GetAttempt(Guid id, Guid attemptId, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        // Check quiz visibility before inspecting attempt so deleted quizzes are never exposed.
        var quizExists = await _db.Quizzes
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(q => q.Id == id, ct);

        if (!quizExists)
        {
            throw new NotFoundException("Quiz", id);
        }

        var durationMinutes = _options.Quiz.DurationMinutes;
        var graceMinutes = _options.Quiz.GracePeriodMinutes;
        var now = UtcNow;
        QuizAttempt attempt;
        DateTime expiresAt;

        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('quiz:' || {studentId} || ':' || {id}));", ct);

            // Ownership mismatch is reported as 404 so attempts are not enumerable.
            var foundAttempt = await _db.QuizAttempts
                .FirstOrDefaultAsync(
                    a => a.Id == attemptId && a.QuizId == id && a.StudentId == studentId,
                    ct);

            if (foundAttempt is null)
            {
                throw new NotFoundException("Quiz attempt", attemptId);
            }

            attempt = foundAttempt;
            expiresAt = attempt.GetExpiresAt(durationMinutes, graceMinutes);

            if (attempt.Status == QuizAttemptStatus.Submitted)
            {
                throw new ConflictException(
                    "This quiz attempt has already been submitted.",
                    ErrorCodes.AttemptAlreadySubmitted);
            }

            if (attempt.Status == QuizAttemptStatus.Expired ||
                (attempt.Status == QuizAttemptStatus.InProgress && attempt.IsExpiredAt(now, durationMinutes, graceMinutes)))
            {
                if (attempt.Status != QuizAttemptStatus.Expired)
                {
                    attempt.MarkExpired(now);
                    await _db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                }

                throw new ConflictException(
                    "The attempt has expired and was submitted automatically.",
                    ErrorCodes.AttemptExpired,
                    new Dictionary<string, object?>
                    {
                        ["attemptId"] = attempt.Id,
                        ["expiredAt"] = expiresAt
                    });
            }
        }

        var answers = await _db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == attemptId)
            .Select(a => new
            {
                a.QuestionId,
                a.SelectedOptionId,
                Text = a.Question.QuestionText,
                a.Question.Difficulty,
                a.Question.TextbookReference,
                Options = a.Question.Options
                    .Select(o => new AnswerOptionDto(o.Id, o.OptionText))
                    .ToList()
            })
            .ToListAsync(ct);

        var questions = answers
            .OrderBy(a => a.QuestionId)
            .Select((a, index) => new QuizQuestionDto(
                a.QuestionId,
                a.Text,
                DifficultyNormalizer.NormalizeOptional(a.Difficulty),
                index,
                a.Options.OrderBy(_ => Random.Shared.Next()).ToList(),
                a.SelectedOptionId,
                a.TextbookReference))
            .ToList();

        var remainingSeconds = (int)Math.Max(0, Math.Floor((expiresAt - now).TotalSeconds));

        return Ok(new QuizAttemptDto(
            attempt.Id,
            attempt.QuizId,
            attempt.AttemptNumber,
            attempt.Status.ToString(),
            attempt.MaxScore,
            attempt.StartedAt,
            expiresAt,
            remainingSeconds,
            questions));
    }

    // PUT /api/v1/quizzes/{id}/attempts/{attemptId}/answers
    [HttpPut("{id:guid}/attempts/{attemptId:guid}/answers")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<SaveAnswersResponseDto>> SaveAnswers(
        Guid id,
        Guid attemptId,
        [FromBody] SaveAnswersRequest request,
        CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"quiz-save-answers:{studentId}:{id}:{attemptId}",
            requestPayload: request,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteSaveAnswersAsync(id, attemptId, studentId, request, token),
            ct);
    }

    private async Task<SaveAnswersResponseDto> ExecuteSaveAnswersAsync(
        Guid id,
        Guid attemptId,
        Guid studentId,
        SaveAnswersRequest request,
        CancellationToken ct)
    {
        var rawAnswers = request.Answers ?? [];
        if (rawAnswers.Count > 200)
        {
            throw new AppException(
                "Answers payload cannot exceed 200 items.",
                ErrorCodes.ValidationError,
                400);
        }

        var submittedByQuestion = new Dictionary<Guid, Guid?>();
        foreach (var answer in rawAnswers)
        {
            if (answer is null)
            {
                throw new AppException(
                    "Answer items cannot be null.",
                    ErrorCodes.ValidationError,
                    400);
            }

            if (!submittedByQuestion.TryAdd(answer.QuestionId, answer.SelectedOptionId))
            {
                throw new AppException(
                    $"Duplicate answer for question '{answer.QuestionId}'.",
                    ErrorCodes.DuplicateAnswer,
                    400);
            }
        }

        var quizExists = await _db.Quizzes
            .AsNoTracking()
            .WhereActive()
            .AnyAsync(q => q.Id == id, ct);

        if (!quizExists)
        {
            throw new NotFoundException("Quiz", id);
        }

        var now = UtcNow;
        var durationMinutes = _options.Quiz.DurationMinutes;
        var graceMinutes = _options.Quiz.GracePeriodMinutes;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('quiz:' || {studentId} || ':' || {id}));", ct);

        // Ownership mismatch is reported as 404 so attempts are not enumerable.
        var attempt = await _db.QuizAttempts
            .FirstOrDefaultAsync(
                a => a.Id == attemptId && a.QuizId == id && a.StudentId == studentId,
                ct);

        if (attempt is null)
        {
            throw new NotFoundException("Quiz attempt", attemptId);
        }

        if (attempt.Status == QuizAttemptStatus.Submitted)
        {
            throw new ConflictException(
                "This attempt has already been submitted.",
                ErrorCodes.AttemptAlreadySubmitted,
                new Dictionary<string, object?> { ["attemptId"] = attempt.Id });
        }

        var expiresAt = attempt.GetExpiresAt(durationMinutes, graceMinutes);
        if (attempt.Status == QuizAttemptStatus.Expired || attempt.IsExpiredAt(now, durationMinutes, graceMinutes))
        {
            if (attempt.Status != QuizAttemptStatus.Expired)
            {
                attempt.MarkExpired(now);
                await _db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                _logger.LogInformation(
                    "Quiz attempt {AttemptId} expired during answer save at {ExpiresAt}.",
                    attempt.Id, expiresAt);
            }

            throw new ConflictException(
                "The attempt has expired and was submitted automatically.",
                ErrorCodes.AttemptExpired,
                new Dictionary<string, object?>
                {
                    ["attemptId"] = attempt.Id,
                    ["expiredAt"] = expiresAt
                });
        }

        var allocated = await _db.QuizAnswers
            .Include(a => a.Question)
                .ThenInclude(q => q.Options)
            .Where(a => a.AttemptId == attemptId)
            .ToListAsync(ct);

        var allocatedByQuestion = allocated.ToDictionary(a => a.QuestionId);

        foreach (var (questionId, selectedOptionId) in submittedByQuestion)
        {
            if (!allocatedByQuestion.TryGetValue(questionId, out var row))
            {
                throw new AppException(
                    $"Question '{questionId}' is not part of this attempt.",
                    ErrorCodes.QuestionNotInAttempt,
                    400);
            }

            if (selectedOptionId.HasValue &&
                row.Question.Options.All(o => o.Id != selectedOptionId.Value))
            {
                throw new AppException(
                    $"Selected option does not belong to question '{questionId}'.",
                    ErrorCodes.InvalidOption,
                    400);
            }

            row.SelectedOptionId = selectedOptionId;
        }

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var answeredCount = allocated.Count(a => a.SelectedOptionId.HasValue);

        return new SaveAnswersResponseDto(
            attempt.Id,
            submittedByQuestion.Count,
            answeredCount,
            allocated.Count,
            now);
    }

    // POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit
    [HttpPost("{id:guid}/attempts/{attemptId:guid}/submit")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<QuizSubmissionResultDto>> SubmitQuiz(
        Guid id, Guid attemptId, [FromBody] QuizSubmitRequest request, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return await this.ExecuteIdempotentAsync(
            _idempotency,
            scope: $"quiz-submit:{studentId}:{id}:{attemptId}",
            requestPayload: request,
            successStatusCode: StatusCodes.Status200OK,
            action: token => ExecuteSubmitQuizAsync(id, attemptId, studentId, request, token),
            ct);
    }

    private async Task<QuizSubmissionResultDto> ExecuteSubmitQuizAsync(
        Guid id, Guid attemptId, Guid studentId, QuizSubmitRequest request, CancellationToken ct)
    {
        var quiz = await _db.Quizzes
            .AsNoTracking()
            .WhereActive()
            .FirstOrDefaultAsync(q => q.Id == id, ct);

        if (quiz is null)
        {
            throw new NotFoundException("Quiz", id);
        }

        var now = UtcNow;
        var durationMinutes = _options.Quiz.DurationMinutes;
        var graceMinutes = _options.Quiz.GracePeriodMinutes;
        var maxAttempts = quiz.MaxAttempts > 0 ? quiz.MaxAttempts : _options.Quiz.MaxAttempts;

        QuizSubmissionResultDto result;

        // Same advisory-locked transaction as StartQuiz: concurrent submit/expiry
        // transitions on one attempt are serialized per (student, quiz).
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext('quiz:' || {studentId} || ':' || {id}));", ct);

            // Ownership mismatch is reported as 404 so attempts are not enumerable.
            var attempt = await _db.QuizAttempts
                .FirstOrDefaultAsync(
                    a => a.Id == attemptId && a.QuizId == id && a.StudentId == studentId,
                    ct);

            if (attempt is null)
            {
                throw new NotFoundException("Quiz attempt", attemptId);
            }

            if (attempt.Status == QuizAttemptStatus.Submitted)
            {
                throw new ConflictException(
                    "This attempt has already been submitted.",
                    "ATTEMPT_ALREADY_SUBMITTED",
                    new Dictionary<string, object?> { ["attemptId"] = attempt.Id });
            }

            var expiresAt = attempt.GetExpiresAt(durationMinutes, graceMinutes);
            if (attempt.Status == QuizAttemptStatus.Submitted)
            {
                throw new ConflictException(
                    "This quiz attempt has already been submitted.",
                    ErrorCodes.AttemptAlreadySubmitted);
            }

            if (attempt.Status == QuizAttemptStatus.Expired || attempt.IsExpiredAt(now, durationMinutes, graceMinutes))
            {
                // Durable expiry: the consumed slot is committed *before* the 409 is written.
                if (attempt.Status != QuizAttemptStatus.Expired)
                {
                    attempt.MarkExpired(now);
                    await _db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    _logger.LogInformation(
                        "Quiz attempt {AttemptId} expired during submit at {ExpiresAt}.",
                        attempt.Id, expiresAt);
                }

                throw new ConflictException(
                    "The attempt has expired and was submitted automatically.",
                    ErrorCodes.AttemptExpired,
                    new Dictionary<string, object?>
                    {
                        ["attemptId"] = attempt.Id,
                        ["expiredAt"] = expiresAt
                    });
            }

            // Allocated placeholder rows with everything needed for grading.
            var allocated = await _db.QuizAnswers
                .Include(a => a.Question)
                    .ThenInclude(q => q.Options)
                .Where(a => a.AttemptId == attemptId)
                .ToListAsync(ct);

            if (allocated.Count == 0)
            {
                throw new ConflictException(
                    "No questions were allocated for this attempt.",
                    "QUIZ_BANK_EMPTY");
            }

            // Payload validation: one entry per question, every question allocated,
            // every selected option belonging to its question.
            var rawAnswers = request.Answers ?? [];
            if (rawAnswers.Count > 200)
            {
                throw new AppException(
                    "Answers payload cannot exceed 200 items.",
                    ErrorCodes.ValidationError,
                    400);
            }

            var submittedByQuestion = new Dictionary<Guid, Guid?>();
            foreach (var answer in rawAnswers)
            {
                if (answer is null)
                {
                    throw new AppException("Answer items cannot be null.", ErrorCodes.ValidationError, 400);
                }

                if (!submittedByQuestion.TryAdd(answer.QuestionId, answer.SelectedOptionId))
                {
                    throw new AppException(
                        $"Duplicate answer for question '{answer.QuestionId}'.",
                        "DUPLICATE_ANSWER",
                        400);
                }
            }

            var allocatedIds = allocated.Select(a => a.QuestionId).ToHashSet();
            foreach (var questionId in submittedByQuestion.Keys)
            {
                if (!allocatedIds.Contains(questionId))
                {
                    throw new AppException(
                        $"Question '{questionId}' is not part of this attempt.",
                        "QUESTION_NOT_IN_ATTEMPT",
                        400);
                }
            }

            // ── Grading ───────────────────────────────────────────────
            var feedback = new List<QuizQuestionFeedbackDto>(allocated.Count);
            var earnedByQuestion = new Dictionary<Guid, int>();
            int correctCount = 0;
            int score = 0;

            foreach (var row in allocated.OrderBy(a => a.QuestionId))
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
                var correctOptionId = row.Question.Options.FirstOrDefault(o => o.IsCorrect)?.Id;
                var pointsPossible = _options.Quiz.GetPoints(null);
                var pointsEarned = isCorrect ? pointsPossible : 0;

                row.SelectedOptionId = selectedOptionId;
                row.IsCorrect = isCorrect;

                if (isCorrect)
                {
                    correctCount++;
                    score += pointsPossible;
                    earnedByQuestion[row.QuestionId] = pointsPossible;
                }

                feedback.Add(new QuizQuestionFeedbackDto(
                    row.QuestionId,
                    row.Question.QuestionText,
                    selectedOptionId,
                    correctOptionId,
                    isCorrect,
                    pointsEarned,
                    pointsPossible,
                    row.Question.Explanation,
                    row.Question.TextbookReference));
            }

            attempt.Score = score;
            attempt.Status = QuizAttemptStatus.Submitted;
            attempt.SubmittedAt = now;

            await _db.SaveChangesAsync(ct);

            var completedScores = await _db.QuizAttempts
                .AsNoTracking()
                .Where(a => a.StudentId == studentId && a.QuizId == id && a.SubmittedAt != null)
                .Select(a => a.Score)
                .ToListAsync(ct);

            var scoreEval = QuizScorePolicyCalculator.Evaluate(quiz.ScorePolicy, completedScores, attempt.Score);

            // ── Points: only the counted attempt awards, once per (student, question) via
            //    UNIQUE (student_id, reason) — retakes and later lower Latest scores never claw back.
            var pointsAwarded = 0;
            if (scoreEval.IsCurrentAttemptCounted && earnedByQuestion.Count > 0)
            {
                var awards = earnedByQuestion
                    .Select(kv => (kv.Value, PointsConstants.QuizQuestionReason(id, kv.Key)))
                    .ToList();
                pointsAwarded = await _points.AwardBatchOnceAsync(studentId, awards, now, ct);
            }

            await tx.CommitAsync(ct);

            if (pointsAwarded > 0)
            {
                PointsService.LogAwarded(_logger, studentId, pointsAwarded, "quiz_submission");
            }

            _logger.LogInformation(
                "Submitted quiz attempt {AttemptId} for student {StudentId} on quiz {QuizId}: score {Score}/{MaxScore}, counted {CountedScore} ({ScorePolicy}), correct {CorrectCount}/{Total}, points {PointsAwarded}.",
                attempt.Id, studentId, id, score, attempt.MaxScore, scoreEval.CountedScore, scoreEval.ScorePolicy, correctCount, allocated.Count, pointsAwarded);

            result = new QuizSubmissionResultDto(
                attempt.Id,
                attempt.AttemptNumber,
                attempt.Status.ToString(),
                attempt.Score,
                attempt.MaxScore,
                correctCount,
                pointsAwarded,
                0,
                feedback,
                CountedScore: scoreEval.CountedScore,
                ScorePolicy: scoreEval.ScorePolicy);
        }

        var consumedAttempts = await _db.QuizAttempts
            .AsNoTracking()
            .CountAsync(
                a => a.StudentId == studentId
                     && a.QuizId == id
                     && (a.SubmittedAt != null || a.Status == QuizAttemptStatus.Expired),
                ct);

        var attemptsRemaining = Math.Max(0, maxAttempts - consumedAttempts);
        var weakTopics = await _weakTopics.GetWeakTopicsAsync(studentId, ct);
        await _recommendations.RefreshRecommendationsAsync(studentId, ct);

        return result with
        {
            AttemptsRemaining = attemptsRemaining,
            WeakTopics = weakTopics
        };
    }

    // ── Question allocation ────────────────────────────────────────────

    /// <summary>
    /// Allocates questions using curated <c>QuizQuestions</c> ordered by <c>OrderIndex</c>,
    /// then unseen questions from the full lesson pool (cross-attempt anti-repetition),
    /// falling back to seen questions only when unseen candidates run short.
    /// </summary>
    private async Task<List<Guid>> AllocateQuestionsAsync(
        Guid quizId,
        IReadOnlyList<Guid> pool,
        IReadOnlyCollection<Guid> alreadyAssigned,
        CancellationToken ct)
    {
        var seen = alreadyAssigned as ISet<Guid> ?? alreadyAssigned.ToHashSet();

        var curated = await _db.QuizQuestions
            .AsNoTracking()
            .WhereActive()
            .Where(q => q.QuizId == quizId)
            .OrderBy(q => q.OrderIndex)
            .Select(q => q.QuestionId)
            .ToListAsync(ct);

        var chosen = new List<Guid>(QuestionsPerAttempt);

        // 1. Prefer unseen curated questions, then unseen questions from the lesson pool.
        AppendUnique(chosen, curated.Where(id => !seen.Contains(id)), QuestionsPerAttempt);
        AppendUnique(chosen, pool.Where(id => !seen.Contains(id)), QuestionsPerAttempt);

        // 2. Only fall back to previously seen questions if the unseen bank is exhausted.
        AppendUnique(chosen, curated, QuestionsPerAttempt);
        AppendUnique(chosen, pool, QuestionsPerAttempt);

        return chosen;
    }

    private static void AppendUnique(List<Guid> target, IEnumerable<Guid> candidates, int maxCount)
    {
        foreach (var id in candidates)
        {
            if (target.Count >= maxCount)
            {
                return;
            }

            if (!target.Contains(id))
            {
                target.Add(id);
            }
        }
    }
}
