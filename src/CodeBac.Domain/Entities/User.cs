using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class User : BaseEntity
{
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public GenderType? Gender { get; set; }
    public UserRole Role { get; set; }
    public bool EmailVerified { get; set; }
    public bool IsActive { get; set; } = true;

    // Navigation
    public StudentProfile? StudentProfile { get; set; }
    public ICollection<ParentStudentRelationship> ParentRelationships { get; set; } = [];
    public ICollection<ParentStudentRelationship> StudentRelationships { get; set; } = [];
    public ICollection<RefreshToken> RefreshTokens { get; set; } = [];
}
