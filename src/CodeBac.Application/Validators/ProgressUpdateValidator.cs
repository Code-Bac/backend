using CodeBac.Application.DTOs.Curriculum;
using FluentValidation;

namespace CodeBac.Application.Validators;

public class ProgressUpdateValidator : AbstractValidator<ProgressUpdateDto>
{
    public ProgressUpdateValidator()
    {
        RuleFor(x => x.Status)
            .IsInEnum()
            .WithMessage("Invalid progress status value.");
    }
}

