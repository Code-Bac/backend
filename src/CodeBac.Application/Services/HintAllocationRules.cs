using CodeBac.Domain.Entities;

namespace CodeBac.Application.Services;

/// <summary>
/// Pure slot-selection rules for sequential two-hint progression (Hint 1, then Hint 2).
/// </summary>
public static class HintAllocationRules
{
    public static int? GetNextHintNumber(IReadOnlyCollection<int> activeHintNumbers)
    {
        if (activeHintNumbers.Count >= StudentHintConsumption.MaxHints)
        {
            return null;
        }

        if (!activeHintNumbers.Contains(1))
        {
            return 1;
        }

        if (!activeHintNumbers.Contains(2))
        {
            return 2;
        }

        return null;
    }
}

