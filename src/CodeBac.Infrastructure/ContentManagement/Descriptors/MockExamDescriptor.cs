using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Application.Services;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Descriptor for <c>mock-exam</c> assessments and ordered <see cref="MockExamQuestion"/> collections.
/// </summary>
public sealed class MockExamDescriptor : IContentTypeDescriptor
{
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "subjectId",
        "title",
        "durationMinutes",
        "maxAttempts",
        "scorePolicy",
        "questionIds"
    };

    public string CanonicalType => "mock-exam";

    public IReadOnlyCollection<string> Aliases =>
        ["mock-exams", "mock_exam", "mock_exams", "mockexam", "mockexams"];

    public void ValidateSnapshot(string? snapshotJson, bool isCreate) =>
        _ = ValidateAndParse(snapshotJson, isCreate);

    public async Task<Guid> CreateFromSnapshotAsync(
        CodeBacDbContext db,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: true);

        var subjectId = SnapshotValidator.RequireGuid(fields, "subjectId");
        var subjectExists = await db.Subjects.AnyAsync(s => s.Id == subjectId && !s.IsDeleted, ct);
        if (!subjectExists)
        {
            throw new NotFoundException("Subject", subjectId);
        }

        var questionIds = SnapshotValidator.RequireDistinctGuidList(fields, "questionIds", allowEmpty: false);
        await AssessmentDescriptorHelper.EnsureActiveQuestionsExistAsync(db, questionIds, ct);

        var scorePolicy = fields.ContainsKey("scorePolicy")
            ? AssessmentDescriptorHelper.ValidateAndNormalizeScorePolicy(fields)
            : QuizScorePolicyCalculator.HighestPolicy;

        var maxAttempts = SnapshotValidator.GetOptionalInt(fields, "maxAttempts", min: 1, max: 100) ?? 3;

        var exam = new MockExam
        {
            Id = Guid.NewGuid(),
            SubjectId = subjectId,
            Title = SnapshotValidator.RequireString(fields, "title", maxLength: 200),
            DurationMinutes = SnapshotValidator.RequireInt(fields, "durationMinutes", min: 1, max: 600),
            MaxAttempts = maxAttempts,
            ScorePolicy = scorePolicy,
            CreatedAt = now
        };

        db.MockExams.Add(exam);

        for (var i = 0; i < questionIds.Count; i++)
        {
            db.MockExamQuestions.Add(new MockExamQuestion
            {
                ExamId = exam.Id,
                QuestionId = questionIds[i],
                OrderIndex = i + 1
            });
        }

        return exam.Id;
    }

    public async Task UpdateFromSnapshotAsync(
        CodeBacDbContext db,
        Guid entityId,
        string snapshotJson,
        DateTime now,
        CancellationToken ct = default)
    {
        var fields = ValidateAndParse(snapshotJson, isCreate: false);

        var exam = await db.MockExams
            .WhereActive()
            .Include(m => m.Questions)
            .FirstOrDefaultAsync(m => m.Id == entityId, ct)
            ?? throw new NotFoundException("MockExam", entityId);

        if (fields.ContainsKey("subjectId"))
        {
            var subjectId = SnapshotValidator.RequireGuid(fields, "subjectId");
            var subjectExists = await db.Subjects.AnyAsync(s => s.Id == subjectId && !s.IsDeleted, ct);
            if (!subjectExists)
            {
                throw new NotFoundException("Subject", subjectId);
            }
            exam.SubjectId = subjectId;
        }

        if (fields.ContainsKey("title"))
        {
            exam.Title = SnapshotValidator.RequireString(fields, "title", maxLength: 200);
        }

        if (fields.ContainsKey("durationMinutes"))
        {
            exam.DurationMinutes = SnapshotValidator.RequireInt(fields, "durationMinutes", min: 1, max: 600);
        }

        if (fields.ContainsKey("maxAttempts"))
        {
            exam.MaxAttempts = SnapshotValidator.RequireInt(fields, "maxAttempts", min: 1, max: 100);
        }

        if (fields.ContainsKey("scorePolicy"))
        {
            exam.ScorePolicy = AssessmentDescriptorHelper.ValidateAndNormalizeScorePolicy(fields);
        }

        if (fields.ContainsKey("questionIds"))
        {
            var desiredIds = SnapshotValidator.RequireDistinctGuidList(fields, "questionIds", allowEmpty: false);
            await AssessmentDescriptorHelper.EnsureActiveQuestionsExistAsync(db, desiredIds, ct);

            var desiredSet = desiredIds.ToHashSet();
            var toRemove = exam.Questions.Where(mq => !desiredSet.Contains(mq.QuestionId)).ToList();
            if (toRemove.Count > 0)
            {
                db.MockExamQuestions.RemoveRange(toRemove);
            }

            var existingByQuestionId = exam.Questions.ToDictionary(mq => mq.QuestionId);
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
                    db.MockExamQuestions.Add(new MockExamQuestion
                    {
                        ExamId = exam.Id,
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
        SoftDeletableDescriptorHelper.FilterLive(db.MockExams, includePublished, includeDeleted)
            .Select(m => new AdminContentItemDto(
                m.Id,
                CanonicalType,
                m.Title,
                m.IsDeleted ? "deleted" : "published",
                m.IsDeleted,
                m.DeletedAt,
                m.DeletedBy,
                null,
                null,
                m.CreatedAt));

    public string ExtractSnapshotTitle(string snapshotJson) =>
        SoftDeletableDescriptorHelper.ExtractTitleFromJson(snapshotJson, "title");

    public Task<bool> ExistsActiveAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        db.MockExams.AsNoTracking().WhereActive().AnyAsync(m => m.Id == entityId, ct);

    public Task<SoftDeleteResult> SoftDeleteAsync(CodeBacDbContext db, Guid entityId, Guid deletedBy, DateTime now, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.SoftDeleteAsync(db.MockExams, entityId, deletedBy, now, ct);

    public Task<RestoreResult> RestoreAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default) =>
        SoftDeletableDescriptorHelper.RestoreAsync(db.MockExams, entityId, ct);

    public async Task<string?> GetPublishedSnapshotJsonAsync(CodeBacDbContext db, Guid entityId, CancellationToken ct = default)
    {
        var item = await db.MockExams.AsNoTracking()
            .WhereActive()
            .Where(m => m.Id == entityId)
            .Select(m => new
            {
                m.SubjectId,
                m.Title,
                m.DurationMinutes,
                m.MaxAttempts,
                m.ScorePolicy,
                QuestionIds = m.Questions
                    .OrderBy(mq => mq.OrderIndex)
                    .Select(mq => mq.QuestionId)
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        return item is null ? null : SoftDeletableDescriptorHelper.SerializeSnapshot(item);
    }

    private static Dictionary<string, JsonElement> ValidateAndParse(string? snapshotJson, bool isCreate)
    {
        var fields = SnapshotValidator.ParseAndValidateObject(snapshotJson, AllowedFields);

        if (isCreate || fields.ContainsKey("subjectId"))
        {
            SnapshotValidator.RequireGuid(fields, "subjectId");
        }

        if (isCreate || fields.ContainsKey("title"))
        {
            SnapshotValidator.RequireString(fields, "title", maxLength: 200);
        }

        if (isCreate || fields.ContainsKey("durationMinutes"))
        {
            SnapshotValidator.RequireInt(fields, "durationMinutes", min: 1, max: 600);
        }

        if (fields.ContainsKey("maxAttempts"))
        {
            SnapshotValidator.RequireInt(fields, "maxAttempts", min: 1, max: 100);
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

