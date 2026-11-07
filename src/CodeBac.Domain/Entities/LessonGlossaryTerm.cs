namespace CodeBac.Domain.Entities;

public class LessonGlossaryTerm
{
    public Guid LessonId { get; set; }
    public Guid TermId { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
    public GlossaryTerm Term { get; set; } = null!;
}
