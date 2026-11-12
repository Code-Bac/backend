using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQuizAttemptStateAndAnswerUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QUIZ_ANSWERS_attempt_id",
                table: "QUIZ_ANSWERS");

            migrationBuilder.AddColumn<int>(
                name: "attempt_number",
                table: "QUIZ_ATTEMPTS",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "mastery_tier",
                table: "QUIZ_ATTEMPTS",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_score",
                table: "QUIZ_ATTEMPTS",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "QUIZ_ATTEMPTS",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "InProgress");

            migrationBuilder.CreateIndex(
                name: "UX_QUIZ_ANSWERS_attempt_question",
                table: "QUIZ_ANSWERS",
                columns: new[] { "attempt_id", "question_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_QUIZ_ANSWERS_attempt_question",
                table: "QUIZ_ANSWERS");

            migrationBuilder.DropColumn(
                name: "attempt_number",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.DropColumn(
                name: "mastery_tier",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.DropColumn(
                name: "max_score",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.DropColumn(
                name: "status",
                table: "QUIZ_ATTEMPTS");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ANSWERS_attempt_id",
                table: "QUIZ_ANSWERS",
                column: "attempt_id");
        }
    }
}
