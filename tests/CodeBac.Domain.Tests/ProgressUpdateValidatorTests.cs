using CodeBac.Application.DTOs.Curriculum;
using CodeBac.Application.Validators;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ProgressUpdateValidatorTests
{
    private readonly ProgressUpdateValidator _validator = new();

    [Theory]
    [InlineData(ProgressStatus.NotStarted)]
    [InlineData(ProgressStatus.InProgress)]
    [InlineData(ProgressStatus.Completed)]
    public void Validator_ShouldPass_ForValidProgressStatuses(ProgressStatus status)
    {
        var dto = new ProgressUpdateDto(status);
        var result = _validator.Validate(dto);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_ShouldFail_ForInvalidProgressStatus()
    {
        var dto = new ProgressUpdateDto((ProgressStatus)999);
        var result = _validator.Validate(dto);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Status");
    }
}

