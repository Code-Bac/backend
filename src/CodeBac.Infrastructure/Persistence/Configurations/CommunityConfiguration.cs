using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class CommunityPostConfiguration : IEntityTypeConfiguration<CommunityPost>
{
    public void Configure(EntityTypeBuilder<CommunityPost> e)
    {
        e.ToTable("COMMUNITY_POSTS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("post_id");
        e.Property(x => x.UserId).HasColumnName("user_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Title).HasColumnName("title").IsRequired();
        e.Property(x => x.Content).HasColumnName("content").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        e.ConfigureSoftDelete();
        e.HasIndex(x => new { x.CreatedAt, x.Id })
            .HasDatabaseName("IX_COMMUNITY_POSTS_created_at");
        e.HasIndex(x => new { x.LessonId, x.CreatedAt, x.Id })
            .HasDatabaseName("IX_COMMUNITY_POSTS_lesson_created");
        e.HasOne(x => x.User).WithMany()
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Lesson).WithMany()
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.SetNull);
    }
}

public class CommunityAnswerConfiguration : IEntityTypeConfiguration<CommunityAnswer>
{
    public void Configure(EntityTypeBuilder<CommunityAnswer> e)
    {
        e.ToTable("COMMUNITY_ANSWERS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("answer_id");
        e.Property(x => x.PostId).HasColumnName("post_id");
        e.Property(x => x.UserId).HasColumnName("user_id");
        e.Property(x => x.Content).HasColumnName("content").IsRequired();
        e.Property(x => x.IsBestAnswer).HasColumnName("is_best_answer");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.ConfigureSoftDelete();
        e.HasIndex(x => new { x.PostId, x.IsBestAnswer, x.CreatedAt, x.Id })
            .HasDatabaseName("IX_COMMUNITY_ANSWERS_post_best_created");
        e.HasOne(x => x.Post).WithMany(x => x.Answers)
            .HasForeignKey(x => x.PostId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.User).WithMany()
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
