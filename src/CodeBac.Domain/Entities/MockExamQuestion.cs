namespace CodeBac.Domain.Entities;

public class MockExamQuestion
{
    public Guid ExamId { get; set; }
    public Guid QuestionId { get; set; }
    public int OrderIndex { get; set; }

    // Navigation
    public MockExam Exam { get; set; } = null!;
    public Question Question { get; set; } = null!;
}
