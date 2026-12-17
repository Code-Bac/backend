using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Services;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>quiz</c> assessments and ordered <see cref="QuizQuestion"/> collections.
/// </summary>
public sealed class QuizDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "lessonId",
        "title",
        "maxAttempts",
        "scorePolicy",
        "questionIds"
    };

    public string CanonicalType => "quiz";

    public IReadOnlyCollection<string> Aliases => ["quizzes"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
        var lessonExists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
        if (!lessonExists)
        {
            throw new NotFoundException("Lesson", lessonId);
        }

        var questionIds = SnapshotValidator.RequireDistinctGuidList(fields, "questionIds", allowEmpty: false);
        await AssessmentDescriptorHelper.EnsureActiveQuestionsExistAsync(db, questionIds, ct);

        var scorePolicy = fields.ContainsKey("scorePolicy")
            ? AssessmentDescriptorHelper.ValidateAndNormalizeScorePolicy(fields)
            : QuizScorePolicyCalculator.HighestPolicy;

        var maxAttempts = SnapshotValidator.GetOptionalInt(fields, "maxAttempts", min: 1) ?? 3;

        var quiz = new Quiz
        {
            Id = Guid.NewGuid(),
            LessonId = lessonId,
            Title = SnapshotValidator.RequireString(fields, "title"),
            MaxAttempts = maxAttempts,
            ScorePolicy = scorePolicy,
            CreatedAt = now
        };

        db.Quizzes.Add(quiz);

        for (var i = 0; i < questionIds.Count; i++)
        {
            db.QuizQuestions.Add(new QuizQuestion
            {
                QuizId = quiz.Id,
                QuestionId = questionIds[i],
                OrderIndex = i + 1
            });
        }

        return quiz.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var quiz = await db.Quizzes
            .WhereActive()
            .Include(q => q.QuizQuestions)
            .FirstOrDefaultAsync(q => q.Id == entityId, ct)
            ?? throw new NotFoundException("Quiz", entityId);

        if (fields.ContainsKey("lessonId"))
        {
            var lessonId = SnapshotValidator.RequireGuid(fields, "lessonId");
            var lessonExists = await db.Lessons.WhereActive().AnyAsync(l => l.Id == lessonId, ct);
            if (!lessonExists)
            {
                throw new NotFoundException("Lesson", lessonId);
            }
            quiz.LessonId = lessonId;
        }

        if (fields.ContainsKey("title"))
        {
            quiz.Title = SnapshotValidator.RequireString(fields, "title");
        }

        if (fields.ContainsKey("maxAttempts"))
        {
            quiz.MaxAttempts = SnapshotValidator.RequireInt(fields, "maxAttempts", min: 1);
        }

        if (fields.ContainsKey("scorePolicy"))
        {
            quiz.ScorePolicy = AssessmentDescriptorHelper.ValidateAndNormalizeScorePolicy(fields);
        }

        if (fields.ContainsKey("questionIds"))
        {
            var desiredIds = SnapshotValidator.RequireDistinctGuidList(fields, "questionIds", allowEmpty: false);
            await AssessmentDescriptorHelper.EnsureActiveQuestionsExistAsync(db, desiredIds, ct);

            var desiredSet = desiredIds.ToHashSet();
            var toRemove = quiz.QuizQuestions.Where(qq => !desiredSet.Contains(qq.QuestionId)).ToList();
            if (toRemove.Count > 0)
            {
                db.QuizQuestions.RemoveRange(toRemove);
            }

            var existingByQuestionId = quiz.QuizQuestions.ToDictionary(qq => qq.QuestionId);
            for (var i = 0; i < desiredIds.Count; i++)
            {
                var qId = desiredIds[i];
                var orderIndex = i + 1;
                if (existingByQuestionId.TryGetValue(qId, out var existing))
                {
                    existing.OrderIndex = orderIndex;
                }
                else
                {
                    db.QuizQuestions.Add(new QuizQuestion
                    {
                        QuizId = quiz.Id,
                        QuestionId = qId,
                        OrderIndex = orderIndex
                    });
                }
            }
        }
    }

    public IQueryable<AdminContentItemDto> QueryLiveForAdmin(
        CodeBacDbContext db,
        bool includePublished,
        bool includeDeleted) =>
        SoftDeletableDescriptorHelper.FilterLive(db.Quizzes, includePublished, includeDeleted)
            .Select(q => new AdminContentItemDto(
                q.Id,
                CanonicalType,
                q.Title,
                q.IsDeleted ? "deleted" : "published",
                q.IsDeleted,
                q.DeletedAt,
                q.DeletedBy,
                null,
                null,
                q.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "title");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.Quizzes.AsNoTracking().WhereActive().AnyAsync(q => q.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.Quizzes, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.Quizzes, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.Quizzes.AsNoTracking()
            .WhereActive()
            .Where(q => q.Id == entityId)
            .Select(q => new
            {
                q.LessonId,
                q.Title,
                q.MaxAttempts,
                q.ScorePolicy,
                QuestionIds = q.QuizQuestions
                    .OrderBy(qq => qq.OrderIndex)
                    .Select(qq => qq.QuestionId)
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("lessonId"))
        {
            SnapshotValidator.RequireGuid(fields, "lessonId");
        }

        if (isCreate || fields.ContainsKey("title"))
        {
            SnapshotValidator.RequireString(fields, "title");
        }

        if (fields.ContainsKey("maxAttempts"))
        {
            SnapshotValidator.RequireInt(fields, "maxAttempts", min: 1);
        }

        if (fields.ContainsKey("scorePolicy"))
        {
            AssessmentDescriptorHelper.ValidateAndNormalizeScorePolicy(fields);
        }

        if (isCreate || fields.ContainsKey("questionIds"))
        {
            SnapshotValidator.RequireDistinctGuidList(fields, "questionIds", allowEmpty: false);
        }

        return fields;
    }
}

