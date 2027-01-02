using CodeBac.Application.DTOs.Auth;
using FluentValidation;

namespace CodeBac.Application.Validators.Auth;

public class ParentRegisterValidator : AbstractValidator<ParentRegisterDto>
{
    public ParentRegisterValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Full name is required.")
            .MaximumLength(100).WithMessage("Full name cannot exceed 100 characters.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .MaximumLength(256).WithMessage("Email cannot exceed 256 characters.")
            .EmailAddress().WithMessage("Invalid email format.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Password is required.")
            .MinimumLength(8).WithMessage("Password must be at least 8 characters.")
            .MaximumLength(128).WithMessage("Password cannot exceed 128 characters.")
            .Matches("[A-Z]").WithMessage("Password must contain at least one uppercase letter.")
            .Matches("[a-z]").WithMessage("Password must contain at least one lowercase letter.")
            .Matches("[0-9]").WithMessage("Password must contain at least one digit.")
            .Matches("[^a-zA-Z0-9]").WithMessage("Password must contain at least one special character.");

        RuleFor(x => x.LinkingCode)
            .NotEmpty().WithMessage("Parent linking code is required.")
            .Length(8, 12).WithMessage("Linking code must be between 8 and 12 characters.");

        RuleFor(x => x.ConfirmPassword)
            .NotEmpty().WithMessage("Confirm password is required.")
            .MaximumLength(128).WithMessage("Confirm password cannot exceed 128 characters.")
            .Equal(x => x.Password).WithMessage("Passwords do not match.");
    }
}
