using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAuthAndProgressIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_QUIZ_ATTEMPTS_student_id\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_PROGRESS_student_id\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_MOCK_EXAM_ATTEMPTS_student_id\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_EXERCISE_SUBMISSIONS_student_id\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS \"IX_REFRESH_TOKENS_token_hash\" ON \"REFRESH_TOKENS\" (token_hash);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_QUIZ_ATTEMPTS_student_id_quiz_id_submitted_at\" ON \"QUIZ_ATTEMPTS\" (student_id, quiz_id, submitted_at);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS \"IX_PROGRESS_student_id_lesson_id\" ON \"PROGRESS\" (student_id, lesson_id);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_MOCK_EXAM_ATTEMPTS_student_id_exam_id_submitted_at\" ON \"MOCK_EXAM_ATTEMPTS\" (student_id, exam_id, submitted_at);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_EXERCISE_SUBMISSIONS_student_id_exercise_id_submitted_at\" ON \"EXERCISE_SUBMISSIONS\" (student_id, exercise_id, submitted_at);",
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_REFRESH_TOKENS_token_hash\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_QUIZ_ATTEMPTS_student_id_quiz_id_submitted_at\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_PROGRESS_student_id_lesson_id\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_MOCK_EXAM_ATTEMPTS_student_id_exam_id_submitted_at\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "DROP INDEX CONCURRENTLY IF EXISTS \"IX_EXERCISE_SUBMISSIONS_student_id_exercise_id_submitted_at\";",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_QUIZ_ATTEMPTS_student_id\" ON \"QUIZ_ATTEMPTS\" (student_id);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_PROGRESS_student_id\" ON \"PROGRESS\" (student_id);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_MOCK_EXAM_ATTEMPTS_student_id\" ON \"MOCK_EXAM_ATTEMPTS\" (student_id);",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS \"IX_EXERCISE_SUBMISSIONS_student_id\" ON \"EXERCISE_SUBMISSIONS\" (student_id);",
                suppressTransaction: true);
        }
    }
}
