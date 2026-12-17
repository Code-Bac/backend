using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using CodeBac.Domain.Enums;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Weak-topic diagnostic calculator (Task BE-12 / D1). Groups the student's graded quiz and
/// mock-exam answers per lesson, computes the error rate, and flags lessons with a meaningful
/// sample size whose error rate meets or exceeds the configured threshold (default 0.40).
/// </summary>
public class WeakTopicService : IWeakTopicService
{
    private readonly CodeBacDbContext _db;
    private readonly AssessmentOptions _options;

    public WeakTopicService(CodeBacDbContext db, IOptions<AssessmentOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<IReadOnlyList<WeakTopicDto>> GetWeakTopicsAsync(Guid studentId, CancellationToken ct = default)
    {
        var minimumSampleSize = _options.WeakTopics.MinimumSampleSize;
        var errorRateThreshold = (decimal)_options.WeakTopics.ErrorRateThreshold;

        // One row per graded answer, flattened to the lesson/unit it belongs to.
        // Only submitted (graded) quiz and mock exam attempts from non-deleted content count.
        var quizRows = await _db.QuizAnswers
            .AsNoTracking()
            .Where(a => a.Attempt.StudentId == studentId
                        && a.Attempt.Status == QuizAttemptStatus.Submitted
                        && !a.Attempt.Quiz.IsDeleted
                        && !a.Attempt.Quiz.Lesson.IsDeleted
                        && !a.Attempt.Quiz.Lesson.Unit.IsDeleted
                        && !a.Attempt.Quiz.Lesson.Unit.Subject.IsDeleted
                        && !a.Question.IsDeleted
                        && !a.Question.Lesson.IsDeleted
                        && !a.Question.Lesson.Unit.IsDeleted
                        && !a.Question.Lesson.Unit.Subject.IsDeleted)
            .Select(a => new AnswerRow(
                a.IsCorrect,
                a.Question.LessonId,
                a.Question.Lesson.TitleAr,
                a.Question.Lesson.TitleEn,
                a.Question.Lesson.UnitId,
                a.Question.Lesson.Unit.TitleAr,
                a.Question.Lesson.Unit.TitleEn))
            .ToListAsync(ct);

        var mockExamRows = await _db.MockExamAnswers
            .AsNoTracking()
            .Where(a => a.Attempt.StudentId == studentId
                        && a.Attempt.SubmittedAt != null
                        && !a.Attempt.Exam.IsDeleted
                        && !a.Attempt.Exam.Subject.IsDeleted
                        && !a.Question.IsDeleted
                        && !a.Question.Lesson.IsDeleted
                        && !a.Question.Lesson.Unit.IsDeleted
                        && !a.Question.Lesson.Unit.Subject.IsDeleted)
            .Select(a => new AnswerRow(
                a.IsCorrect,
                a.Question.LessonId,
                a.Question.Lesson.TitleAr,
                a.Question.Lesson.TitleEn,
                a.Question.Lesson.UnitId,
                a.Question.Lesson.Unit.TitleAr,
                a.Question.Lesson.Unit.TitleEn))
            .ToListAsync(ct);

        var rows = new List<AnswerRow>(quizRows.Count + mockExamRows.Count);
        rows.AddRange(quizRows);
        rows.AddRange(mockExamRows);

        var weakTopics = rows
            .GroupBy(r => r.LessonId)
            .Select(g =>
            {
                var total = g.Count();
                var incorrect = g.Count(r => !r.IsCorrect);
                return (Rows: g.ToList(), Total: total, Incorrect: incorrect);
            })
            .Where(x => x.Total >= minimumSampleSize
                        && x.Incorrect > 0
                        && (decimal)x.Incorrect / x.Total >= errorRateThreshold)
            .Select(x =>
            {
                var sample = x.Rows[0];
                return new WeakTopicDto(
                    sample.UnitId,
                    sample.UnitTitleAr,
                    sample.UnitTitleEn,
                    sample.LessonId,
                    sample.LessonTitleAr,
                    sample.LessonTitleEn,
                    x.Total,
                    x.Incorrect,
                    Math.Round((decimal)x.Incorrect / x.Total, 2));
            })
            .OrderByDescending(t => t.ErrorRate)
            .ThenBy(t => t.LessonTitleEn)
            .ToList();

        return weakTopics;
    }

    private sealed record AnswerRow(
        bool IsCorrect,
        Guid LessonId,
        string LessonTitleAr,
        string LessonTitleEn,
        Guid UnitId,
        string UnitTitleAr,
        string UnitTitleEn);
}
