using System.ComponentModel.DataAnnotations;
using System.Text;

namespace CodeBac.Infrastructure.Identity;

public class JwtOptions : IValidatableObject
{
    public const string SectionName = "Jwt";

    [Required(ErrorMessage = "Jwt:Key is required.")]
    public string Key { get; set; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Issuer is required.")]
    public string Issuer { get; set; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Audience is required.")]
    public string Audience { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "Jwt:ExpiresMinutes must be greater than 0.")]
    public int ExpiresMinutes { get; set; } = 30;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Key))
        {
            yield return new ValidationResult(
                "Jwt:Key is required and cannot be empty. Provide it with " +
                "'dotnet user-secrets set \"Jwt:Key\" \"<value>\" --project src/CodeBac.WebApi' " +
                "or the 'Jwt__Key' environment variable.",
                [nameof(Key)]);
        }
        else if (Encoding.UTF8.GetByteCount(Key) < 32)
        {
            yield return new ValidationResult(
                $"Jwt:Key must be at least 32 bytes (UTF-8). Key currently contains {Encoding.UTF8.GetByteCount(Key)} bytes.",
                [nameof(Key)]);
        }

        if (string.IsNullOrWhiteSpace(Issuer))
        {
            yield return new ValidationResult(
                "Jwt:Issuer is required and cannot be empty.",
                [nameof(Issuer)]);
        }

        if (string.IsNullOrWhiteSpace(Audience))
        {
            yield return new ValidationResult(
                "Jwt:Audience is required and cannot be empty.",
                [nameof(Audience)]);
        }
    }
}

