using CodeBac.Domain.Entities;

namespace CodeBac.Infrastructure.Persistence;

/// <summary>
/// Queryable extensions that exclude rows whose entity or any curriculum ancestor is soft-deleted.
/// </summary>
public static class SoftDeleteQueryExtensions
{
    public static IQueryable<Unit> WhereActive(this IQueryable<Unit> query) =>
        query.Where(u => !u.IsDeleted && !u.Subject.IsDeleted);

    public static IQueryable<Lesson> WhereActive(this IQueryable<Lesson> query) =>
        query.Where(l => !l.IsDeleted && !l.Unit.IsDeleted && !l.Unit.Subject.IsDeleted);

    public static IQueryable<Exercise> WhereActive(this IQueryable<Exercise> query) =>
        query.Where(e => !e.IsDeleted && !e.Lesson.IsDeleted && !e.Lesson.Unit.IsDeleted && !e.Lesson.Unit.Subject.IsDeleted);

    public static IQueryable<Quiz> WhereActive(this IQueryable<Quiz> query) =>
        query.Where(q => !q.IsDeleted && !q.Lesson.IsDeleted && !q.Lesson.Unit.IsDeleted && !q.Lesson.Unit.Subject.IsDeleted);

    public static IQueryable<MockExam> WhereActive(this IQueryable<MockExam> query) =>
        query.Where(e => !e.IsDeleted && !e.Subject.IsDeleted);

    public static IQueryable<Question> WhereActive(this IQueryable<Question> query) =>
        query.Where(q => !q.IsDeleted && !q.Lesson.IsDeleted && !q.Lesson.Unit.IsDeleted && !q.Lesson.Unit.Subject.IsDeleted);

    public static IQueryable<QuizQuestion> WhereActive(this IQueryable<QuizQuestion> query) =>
        query.Where(qq => !qq.Question.IsDeleted
                          && !qq.Question.Lesson.IsDeleted
                          && !qq.Question.Lesson.Unit.IsDeleted
                          && !qq.Question.Lesson.Unit.Subject.IsDeleted);

    public static IQueryable<MockExamQuestion> WhereActive(this IQueryable<MockExamQuestion> query) =>
        query.Where(mq => !mq.Question.IsDeleted
                          && !mq.Question.Lesson.IsDeleted
                          && !mq.Question.Lesson.Unit.IsDeleted
                          && !mq.Question.Lesson.Unit.Subject.IsDeleted);

    public static IQueryable<QuizAttempt> WhereActive(this IQueryable<QuizAttempt> query) =>
        query.Where(a => !a.Quiz.IsDeleted
                         && !a.Quiz.Lesson.IsDeleted
                         && !a.Quiz.Lesson.Unit.IsDeleted
                         && !a.Quiz.Lesson.Unit.Subject.IsDeleted);
}

