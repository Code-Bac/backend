using System.Data;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Assessments;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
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

    private const string MasteryFoundational = "Foundational";
    private const string MasteryProficient = "Proficient";
    private const string MasteryAdvanced = "Advanced";

    private readonly CodeBacDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly AssessmentOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<QuizzesController> _logger;

    public QuizzesController(
        CodeBacDbContext db,
        ICurrentUserService currentUser,
        IOptions<AssessmentOptions> options,
        TimeProvider timeProvider,
        ILogger<QuizzesController> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    // GET /api/v1/quizzes/{id}
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<QuizDto>> GetQuiz(Guid id, CancellationToken ct)
    {
        var quiz = await _db.Quizzes
            .AsNoTracking()
            .Where(q => q.Id == id)
            .Select(q => new QuizDto(
                q.Id,
                q.LessonId,
                q.Title,
                q.MaxAttempts,
                q.ScorePolicy,
                q.QuizQuestions.Count))
            .FirstOrDefaultAsync(ct);

        if (quiz is null)
        {
            throw new NotFoundException("Quiz", id);
        }

        return Ok(quiz);
    }

    // POST /api/v1/quizzes/{id}/start
    [HttpPost("{id:guid}/start")]
    [Authorize(Roles = "student")]
    public async Task<ActionResult<QuizResultDto>> StartQuiz(Guid id, CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        var quiz = await _db.Quizzes
            .AsNoTracking()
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
                var expiresAt = activeAttempt.StartedAt.AddMinutes(durationMinutes + graceMinutes);

                if (now > expiresAt)
                {
                    // Durable expiry: the consumed slot is committed *before* the 409 is written.
                    activeAttempt.Status = QuizAttemptStatus.Expired;
                    activeAttempt.SubmittedAt = now;
                    activeAttempt.Score = 0;
                    await _db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    _logger.LogInformation(
                        "Quiz attempt {AttemptId} for student {StudentId} expired at {ExpiresAt}.",
                        activeAttempt.Id, studentId, expiresAt);

                    throw new ConflictException(
                        "The active attempt has expired and was submitted automatically.",
                        "ATTEMPT_EXPIRED",
                        new Dictionary<string, object?>
                        {
                            ["attemptId"] = activeAttempt.Id,
                            ["attemptNumber"] = activeAttempt.AttemptNumber,
                            ["expiredAt"] = expiresAt
                        });
                }

                throw new ConflictException(
                    "An active attempt already exists for this quiz. Resume it instead of starting a new one.",
                    "ACTIVE_ATTEMPT_EXISTS",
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
            var masteryTier = await ResolveMasteryTierAsync(studentId, quiz, now, ct);

            var poolRows = await _db.Questions
                .AsNoTracking()
                .Where(q => q.LessonId == quiz.LessonId && !q.IsDeleted)
                .Select(q => new { q.Id, q.Difficulty })
                .ToListAsync(ct);

            if (poolRows.Count == 0)
            {
                throw new ConflictException(
                    "No questions are available for this quiz.",
                    "QUIZ_BANK_EMPTY");
            }

            var pool = poolRows.Select(q => new QuestionBankItem(q.Id, NormalizeDifficulty(q.Difficulty))).ToList();

            var alreadyAssigned = await _db.QuizAnswers
                .AsNoTracking()
                .Where(a => a.Attempt.StudentId == studentId && a.Attempt.QuizId == id)
                .Select(a => a.QuestionId)
                .Distinct()
                .ToListAsync(ct);

            var (allocated, usedAdaptive) = await AllocateQuestionsAsync(id, masteryTier, pool, alreadyAssigned, ct);

            if (allocated.Count == 0)
            {
                throw new ConflictException(
                    "No questions are available for this quiz.",
                    "QUIZ_BANK_EMPTY");
            }

            var difficultyById = pool.ToDictionary(q => q.Id, q => q.Difficulty);
            var maxScore = allocated.Sum(questionId => _options.Quiz.GetPoints(difficultyById[questionId]));

            var attempt = new QuizAttempt
            {
                StudentId = studentId,
                QuizId = id,
                Status = QuizAttemptStatus.InProgress,
                AttemptNumber = attemptNumber,
                MaxScore = maxScore,
                MasteryTier = masteryTier,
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
                "Started quiz attempt {AttemptNumber} ({AttemptId}) for student {StudentId} on quiz {QuizId}. Adaptive={Adaptive}, Tier={Tier}, MaxScore={MaxScore}.",
                attemptNumber, attempt.Id, studentId, id, usedAdaptive, masteryTier, maxScore);

            result = new QuizResultDto(
                attempt.Id,
                attempt.AttemptNumber,
                attempt.StartedAt,
                durationMinutes,
                maxScore,
                masteryTier,
                Math.Max(0, maxAttempts - attemptNumber),
                allocated.Count);
        }

        return Ok(result);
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

        // Ownership mismatch is reported as 404 so attempts are not enumerable.
        var attempt = await _db.QuizAttempts
            .FirstOrDefaultAsync(
                a => a.Id == attemptId && a.QuizId == id && a.StudentId == studentId,
                ct);

        if (attempt is null)
        {
            throw new NotFoundException("Quiz attempt", attemptId);
        }

        var durationMinutes = _options.Quiz.DurationMinutes;
        var expiresAt = attempt.StartedAt.AddMinutes(durationMinutes + _options.Quiz.GracePeriodMinutes);
        var now = UtcNow;

        if (attempt.Status == QuizAttemptStatus.InProgress && now > expiresAt)
        {
            attempt.Status = QuizAttemptStatus.Expired;
            attempt.SubmittedAt = now;
            attempt.Score = 0;
            await _db.SaveChangesAsync(ct);

            throw new ConflictException(
                "The attempt has expired and was submitted automatically.",
                "ATTEMPT_EXPIRED",
                new Dictionary<string, object?>
                {
                    ["attemptId"] = attempt.Id,
                    ["expiredAt"] = expiresAt
                });
        }

        var answers = await _db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.AttemptId == attemptId)
            .Select(a => new
            {
                a.QuestionId,
                Text = a.Question.QuestionText,
                a.Question.Difficulty,
                Options = a.Question.Options
                    .Select(o => new AnswerOptionDto(o.Id, o.OptionText))
                    .ToList()
            })
            .ToListAsync(ct);

        var questions = answers
            .OrderBy(a => DifficultyRank(NormalizeDifficulty(a.Difficulty)))
            .ThenBy(a => a.QuestionId)
            .Select((a, index) => new QuizQuestionDto(
                a.QuestionId,
                a.Text,
                NormalizeDifficulty(a.Difficulty),
                index,
                a.Options.OrderBy(_ => Random.Shared.Next()).ToList()))
            .ToList();

        var remainingSeconds = (int)Math.Max(0, Math.Floor((expiresAt - now).TotalSeconds));

        return Ok(new QuizAttemptDto(
            attempt.Id,
            attempt.QuizId,
            attempt.AttemptNumber,
            attempt.Status.ToString(),
            attempt.MaxScore,
            attempt.MasteryTier,
            attempt.StartedAt,
            expiresAt,
            remainingSeconds,
            questions));
    }

    // ── Mastery tier ───────────────────────────────────────────────────

    /// <summary>
    /// Attempt 1 derives the tier from prior submitted attempts and locks it; later attempts
    /// reuse the locked tier so a student cannot throw Attempt 1 to unlock easier questions.
    /// </summary>
    private async Task<string> ResolveMasteryTierAsync(Guid studentId, Quiz quiz, DateTime now, CancellationToken ct)
    {
        var lockedTier = await _db.QuizAttempts
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.QuizId == quiz.Id && a.MasteryTier != null)
            .OrderBy(a => a.AttemptNumber)
            .Select(a => a.MasteryTier)
            .FirstOrDefaultAsync(ct);

        if (!string.IsNullOrWhiteSpace(lockedTier))
        {
            return lockedTier!;
        }

        var history = await _db.QuizAttempts
            .AsNoTracking()
            .Where(a => a.StudentId == studentId && a.SubmittedAt != null && a.MaxScore > 0)
            .Select(a => new { a.Score, a.MaxScore })
            .ToListAsync(ct);

        var tier = MasteryFoundational;
        if (history.Count > 0)
        {
            var totalMaxScore = history.Sum(a => (decimal)a.MaxScore);
            var accuracy = totalMaxScore > 0
                ? history.Sum(a => a.Score) / totalMaxScore
                : 0m;

            tier = accuracy switch
            {
                >= 0.80m => MasteryAdvanced,
                >= 0.50m => MasteryProficient,
                _ => MasteryFoundational
            };
        }

        _db.AiInteractions.Add(new AiInteraction
        {
            StudentId = studentId,
            LessonId = quiz.LessonId,
            Prompt = "QUIZ_MASTERY_EVALUATION",
            Response = tier,
            CreatedAt = now
        });

        return tier;
    }

    // ── Question allocation ────────────────────────────────────────────

    private sealed record QuestionBankItem(Guid Id, string Difficulty);

    private async Task<(List<Guid> QuestionIds, bool Adaptive)> AllocateQuestionsAsync(
        Guid quizId,
        string masteryTier,
        IReadOnlyList<QuestionBankItem> pool,
        IReadOnlyCollection<Guid> alreadyAssigned,
        CancellationToken ct)
    {
        var byTier = pool
            .GroupBy(q => q.Difficulty)
            .ToDictionary(g => g.Key, g => g.Select(q => q.Id).ToList());

        var mix = MixFor(masteryTier);
        var seen = alreadyAssigned as ISet<Guid> ?? alreadyAssigned.ToHashSet();

        var adaptiveActivated = _options.Quiz.IsAdaptive
            && mix.All(m => byTier.TryGetValue(m.Tier, out var ids) && ids.Count >= _options.Quiz.MinimumBankPerTier);

        if (!adaptiveActivated)
        {
            var curated = await _db.QuizQuestions
                .AsNoTracking()
                .Where(q => q.QuizId == quizId)
                .OrderBy(q => q.OrderIndex)
                .Select(q => q.QuestionId)
                .ToListAsync(ct);

            var curatedSource = curated.Count > 0 ? curated : pool.Select(p => p.Id).ToList();
            var chosen = TakePreferringUnseen(curatedSource, seen, QuestionsPerAttempt).ToList();

            if (chosen.Count < QuestionsPerAttempt)
            {
                chosen.AddRange(
                    TakePreferringUnseen(pool.Select(p => p.Id).ToList(), seen, QuestionsPerAttempt)
                        .Where(questionId => !chosen.Contains(questionId)));
            }

            return (chosen.Take(QuestionsPerAttempt).ToList(), false);
        }

        var selected = new List<Guid>();
        foreach (var (tier, count) in mix)
        {
            if (!byTier.TryGetValue(tier, out var ids) || ids.Count == 0)
            {
                continue;
            }

            var unseen = ids.Where(questionId => !seen.Contains(questionId)).ToList();
            var source = unseen.Count >= count ? unseen : ids;
            selected.AddRange(source.OrderBy(_ => Random.Shared.Next()).Take(count));
        }

        // A tier may have been short; top up from any remaining question.
        if (selected.Count < QuestionsPerAttempt)
        {
            var remaining = pool
                .Select(p => p.Id)
                .Where(questionId => !selected.Contains(questionId))
                .ToList();

            selected.AddRange(TakePreferringUnseen(remaining, seen, QuestionsPerAttempt - selected.Count));
        }

        return (selected.Distinct().Take(QuestionsPerAttempt).ToList(), true);
    }

    /// <summary>
    /// Picks <paramref name="count"/> questions, preferring ones the student has not seen in
    /// earlier attempts of this quiz (cross-attempt anti-repetition). Falls back to repeats
    /// only when the unseen bank runs short.
    /// </summary>
    private static IEnumerable<Guid> TakePreferringUnseen(
        IReadOnlyList<Guid> candidates,
        ISet<Guid> seen,
        int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var unseen = candidates.Where(questionId => !seen.Contains(questionId)).ToList();
        var source = unseen.Count >= count ? unseen : candidates;
        return source.Take(count);
    }

    private static string NormalizeDifficulty(string? difficulty) =>
        difficulty?.Trim().ToLowerInvariant() switch
        {
            "easy" => "Easy",
            "hard" => "Hard",
            _ => "Medium"
        };

    private static int DifficultyRank(string normalizedDifficulty) =>
        normalizedDifficulty switch
        {
            "Easy" => 0,
            "Medium" => 1,
            "Hard" => 2,
            _ => 1
        };

    private static (string Tier, int Count)[] MixFor(string masteryTier) =>
        masteryTier switch
        {
            MasteryAdvanced => [("Easy", 1), ("Medium", 2), ("Hard", 2)],
            MasteryProficient => [("Easy", 2), ("Medium", 2), ("Hard", 1)],
            _ => [("Easy", 3), ("Medium", 2)]
        };
}
