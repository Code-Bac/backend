using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> e)
    {
        e.ToTable("USERS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("user_id");
        e.Property(x => x.FullName).HasColumnName("full_name").IsRequired();
        e.Property(x => x.Email).HasColumnName("email").IsRequired();
        e.HasIndex(x => x.Email).IsUnique();
        e.Property(x => x.Gender).HasColumnName("gender").HasConversion<string>();
        e.Property(x => x.Role).HasColumnName("role").HasConversion<string>();
        e.Property(x => x.EmailVerified).HasColumnName("email_verified");
        e.Property(x => x.IsActive).HasColumnName("is_active");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");

        e.HasOne(x => x.StudentProfile).WithOne(x => x.Student)
            .HasForeignKey<StudentProfile>(x => x.StudentId);
        e.HasMany(x => x.ParentRelationships).WithOne(x => x.Parent)
            .HasForeignKey(x => x.ParentId);
        e.HasMany(x => x.StudentRelationships).WithOne(x => x.Student)
            .HasForeignKey(x => x.StudentId);
        e.HasMany(x => x.RefreshTokens).WithOne(x => x.User)
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class StudentProfileConfiguration : IEntityTypeConfiguration<StudentProfile>
{
    public void Configure(EntityTypeBuilder<StudentProfile> e)
    {
        e.ToTable("STUDENT_PROFILES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("student_profile_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.TotalPoints).HasColumnName("total_points");
        e.Property(x => x.LeaderboardOptIn)
            .HasColumnName("leaderboard_opt_in")
            .HasDefaultValueSql("TRUE")
            .ValueGeneratedNever();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasIndex(x => new { x.LeaderboardOptIn, x.TotalPoints })
            .HasDatabaseName("IX_STUDENT_PROFILES_leaderboard");
    }
}

public class ParentLinkingCodeConfiguration : IEntityTypeConfiguration<ParentLinkingCode>
{
    public void Configure(EntityTypeBuilder<ParentLinkingCode> e)
    {
        e.ToTable("PARENT_LINKING_CODES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("code_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.Property(x => x.Code).HasColumnName("code").IsRequired();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.IsUsed).HasColumnName("is_used");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.UsedAt).HasColumnName("used_at");
        e.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        e.HasIndex(x => x.StudentId)
            .IsUnique()
            .HasFilter("is_used = false AND revoked_at IS NULL")
            .HasDatabaseName("UX_PARENT_LINKING_CODES_active");
        e.HasOne(x => x.Student).WithMany()
            .HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class ParentStudentRelationshipConfiguration : IEntityTypeConfiguration<ParentStudentRelationship>
{
    public void Configure(EntityTypeBuilder<ParentStudentRelationship> e)
    {
        e.ToTable("PARENT_STUDENT_RELATIONSHIPS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("relationship_id");
        e.Property(x => x.ParentId).HasColumnName("parent_id");
        e.Property(x => x.StudentId).HasColumnName("student_id");
        e.HasIndex(x => x.StudentId).IsUnique();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
    }
}
