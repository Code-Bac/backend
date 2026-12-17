using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRecommendationUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_student_id",
                table: "LEARNING_RECOMMENDATIONS");

            migrationBuilder.CreateIndex(
                name: "UX_LEARNING_RECOMMENDATIONS_student_lesson",
                table: "LEARNING_RECOMMENDATIONS",
                columns: new[] { "student_id", "lesson_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_LEARNING_RECOMMENDATIONS_student_lesson",
                table: "LEARNING_RECOMMENDATIONS");

            migrationBuilder.CreateIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_student_id",
                table: "LEARNING_RECOMMENDATIONS",
                column: "student_id");
        }
    }
}
