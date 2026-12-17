using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.Services;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.ContentManagement.Descriptors;

/// <summary>
/// Shared validation and collection-sync helpers for assessment descriptors (<c>quiz</c> and <c>mock-exam</c>).
/// </summary>
internal static class AssessmentDescriptorHelper
{
    public static string ValidateAndNormalizeScorePolicy(IReadOnlyDictionary<string, JsonElement> fields)
    {
        var raw = SnapshotValidator.RequireString(fields, "scorePolicy");
        if (!string.Equals(raw, QuizScorePolicyCalculator.HighestPolicy, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(raw, QuizScorePolicyCalculator.LatestPolicy, StringComparison.OrdinalIgnoreCase))
        {
            throw SnapshotValidator.Fail(
                "scorePolicy",
                $"Field 'scorePolicy' must be '{QuizScorePolicyCalculator.HighestPolicy}' or '{QuizScorePolicyCalculator.LatestPolicy}'.");
        }

        return QuizScorePolicyCalculator.NormalizePolicy(raw);
    }

    public static async Task EnsureActiveQuestionsExistAsync(
        CodeBacDbContext db,
        IReadOnlyList<Guid> questionIds,
        CancellationToken ct)
    {
        var foundIds = await db.Questions
            .AsNoTracking()
            .WhereActive()
            .Where(q => questionIds.Contains(q.Id))
            .Select(q => q.Id)
            .ToListAsync(ct);

        if (foundIds.Count != questionIds.Count)
        {
            var foundSet = foundIds.ToHashSet();
            var missing = questionIds.First(id => !foundSet.Contains(id));
            throw new NotFoundException("Question", missing);
        }
    }
}

