using CodeBac.Application.Services;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class HintAllocationRulesTests
{
    [Fact]
    public void GetNextHintNumber_FollowsOneTwoThenNull()
    {
        HintAllocationRules.GetNextHintNumber([]).Should().Be(1);
        HintAllocationRules.GetNextHintNumber([1]).Should().Be(2);
        HintAllocationRules.GetNextHintNumber([1, 2]).Should().BeNull();
    }

    [Fact]
    public void GetNextHintNumber_ReclaimsMissingSlotOneBeforeTwo()
    {
        HintAllocationRules.GetNextHintNumber([2]).Should().Be(1);
    }

    [Fact]
    public void GetNextHintNumber_ReturnsNullWhenCountExceedsCap()
    {
        HintAllocationRules.GetNextHintNumber([1, 2, 3]).Should().BeNull();
    }

    [Fact]
    public void GetNextHintNumber_IgnoresUnexpectedHintNumberForSlotOne()
    {
        HintAllocationRules.GetNextHintNumber([99]).Should().Be(1);
    }
}

