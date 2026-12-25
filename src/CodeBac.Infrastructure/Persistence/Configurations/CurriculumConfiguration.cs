using CodeBac.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class SubjectConfiguration : IEntityTypeConfiguration<Subject>
{
    public void Configure(EntityTypeBuilder<Subject> e)
    {
        e.ToTable("SUBJECTS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("subject_id");
        e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
        e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
        e.Property(x => x.Description).HasColumnName("description");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.ConfigureSoftDelete();
    }
}

public class UnitConfiguration : IEntityTypeConfiguration<Unit>
{
    public void Configure(EntityTypeBuilder<Unit> e)
    {
        e.ToTable("UNITS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("unit_id");
        e.Property(x => x.SubjectId).HasColumnName("subject_id");
        e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
        e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
        e.Property(x => x.Description).HasColumnName("description");
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Subject).WithMany(x => x.Units)
            .HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
        e.ConfigureSoftDelete();
    }
}

public class LessonConfiguration : IEntityTypeConfiguration<Lesson>
{
    public void Configure(EntityTypeBuilder<Lesson> e)
    {
        e.ToTable("LESSONS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("lesson_id");
        e.Property(x => x.UnitId).HasColumnName("unit_id");
        e.Property(x => x.TitleAr).HasColumnName("title_ar").IsRequired();
        e.Property(x => x.TitleEn).HasColumnName("title_en").IsRequired();
        e.Property(x => x.Content).HasColumnName("content");
        e.Property(x => x.TextbookReference).HasColumnName("textbook_reference").HasMaxLength(200);
        e.Property(x => x.AiLessonKey).HasColumnName("ai_lesson_key").HasMaxLength(200);
        e.Property(x => x.EstimatedDuration).HasColumnName("estimated_duration");
        e.Property(x => x.OrderIndex).HasColumnName("order_index");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        e.HasIndex(x => new { x.UnitId, x.OrderIndex })
            .HasDatabaseName("IX_LESSONS_unit_id_order_index");
        e.HasIndex(x => x.TitleAr)
            .HasDatabaseName("IX_LESSONS_title_ar_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        e.HasIndex(x => x.TitleEn)
            .HasDatabaseName("IX_LESSONS_title_en_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        e.HasIndex(x => x.Content)
            .HasDatabaseName("IX_LESSONS_content_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        e.HasOne(x => x.Unit).WithMany(x => x.Lessons)
            .HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
        e.ConfigureSoftDelete();
    }
}

public class LearningResourceConfiguration : IEntityTypeConfiguration<LearningResource>
{
    public void Configure(EntityTypeBuilder<LearningResource> e)
    {
        e.ToTable("LEARNING_RESOURCES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("resource_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.ResourceType).HasColumnName("resource_type").IsRequired();
        e.Property(x => x.Url).HasColumnName("url").IsRequired();
        e.Property(x => x.Title).HasColumnName("title");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Lesson).WithMany(x => x.Resources)
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.ConfigureSoftDelete();
    }
}

public class GlossaryTermConfiguration : IEntityTypeConfiguration<GlossaryTerm>
{
    public void Configure(EntityTypeBuilder<GlossaryTerm> e)
    {
        e.ToTable("GLOSSARY_TERMS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("term_id");
        e.Property(x => x.TermAr).HasColumnName("term_ar").IsRequired();
        e.Property(x => x.TermEn).HasColumnName("term_en").IsRequired();
        e.Property(x => x.DefinitionAr).HasColumnName("definition_ar").IsRequired();
        e.Property(x => x.DefinitionEn).HasColumnName("definition_en").IsRequired();
        e.Property(x => x.TermArNormalized).HasColumnName("term_ar_normalized").IsRequired();
        e.Property(x => x.DefinitionArNormalized).HasColumnName("definition_ar_normalized").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.ConfigureSoftDelete();

        e.HasIndex(x => x.TermArNormalized)
            .HasDatabaseName("IX_GLOSSARY_TERMS_term_ar_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        e.HasIndex(x => x.DefinitionArNormalized)
            .HasDatabaseName("IX_GLOSSARY_TERMS_def_ar_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        e.HasIndex(x => x.TermEn)
            .HasDatabaseName("IX_GLOSSARY_TERMS_term_en_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        e.HasIndex(x => x.DefinitionEn)
            .HasDatabaseName("IX_GLOSSARY_TERMS_def_en_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }
}

public class LessonGlossaryTermConfiguration : IEntityTypeConfiguration<LessonGlossaryTerm>
{
    public void Configure(EntityTypeBuilder<LessonGlossaryTerm> e)
    {
        e.ToTable("LESSON_GLOSSARY_TERMS");
        e.HasKey(x => new { x.LessonId, x.TermId });
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.TermId).HasColumnName("term_id");
        e.HasOne(x => x.Lesson).WithMany(x => x.GlossaryTerms)
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Term).WithMany(x => x.LessonTerms)
            .HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class SummaryConfiguration : IEntityTypeConfiguration<Summary>
{
    public void Configure(EntityTypeBuilder<Summary> e)
    {
        e.ToTable("SUMMARIES");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("summary_id");
        e.Property(x => x.LessonId).HasColumnName("lesson_id");
        e.Property(x => x.Scope).HasColumnName("scope").HasConversion<string>();
        e.Property(x => x.Content).HasColumnName("content").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasOne(x => x.Lesson).WithMany(x => x.Summaries)
            .HasForeignKey(x => x.LessonId).OnDelete(DeleteBehavior.Cascade);
        e.ConfigureSoftDelete();
    }
}
