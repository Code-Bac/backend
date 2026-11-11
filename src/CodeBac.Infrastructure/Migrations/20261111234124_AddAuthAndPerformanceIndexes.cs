using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAuthAndPerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QUIZ_ATTEMPTS_student_id",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.DropIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_student_id",
                table: "MOCK_EXAM_ATTEMPTS");

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_token_hash",
                table: "REFRESH_TOKENS",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ATTEMPTS_student_id_quiz_id_submitted_at",
                table: "QUIZ_ATTEMPTS",
                columns: new[] { "student_id", "quiz_id", "submitted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_student_id_exam_id_submitted_at",
                table: "MOCK_EXAM_ATTEMPTS",
                columns: new[] { "student_id", "exam_id", "submitted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_SUBMISSIONS_student_exercise_submitted",
                table: "EXERCISE_SUBMISSIONS",
                columns: new[] { "student_id", "exercise_id", "submitted_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_REFRESH_TOKENS_token_hash",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropIndex(
                name: "IX_QUIZ_ATTEMPTS_student_id_quiz_id_submitted_at",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.DropIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_student_id_exam_id_submitted_at",
                table: "MOCK_EXAM_ATTEMPTS");

            migrationBuilder.DropIndex(
                name: "IX_EXERCISE_SUBMISSIONS_student_exercise_submitted",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ATTEMPTS_student_id",
                table: "QUIZ_ATTEMPTS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_student_id",
                table: "MOCK_EXAM_ATTEMPTS",
                column: "student_id");
        }
    }
}
