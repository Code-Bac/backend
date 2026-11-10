using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueConstraintsProgressAndPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PROGRESS_student_id",
                table: "PROGRESS");

            migrationBuilder.DropIndex(
                name: "IX_POINTS_TRANSACTIONS_student_id",
                table: "POINTS_TRANSACTIONS");

            migrationBuilder.CreateIndex(
                name: "UX_PROGRESS_student_lesson",
                table: "PROGRESS",
                columns: new[] { "student_id", "lesson_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_POINTS_TRANSACTIONS_student_reason",
                table: "POINTS_TRANSACTIONS",
                columns: new[] { "student_id", "reason" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_PROGRESS_student_lesson",
                table: "PROGRESS");

            migrationBuilder.DropIndex(
                name: "UX_POINTS_TRANSACTIONS_student_reason",
                table: "POINTS_TRANSACTIONS");

            migrationBuilder.CreateIndex(
                name: "IX_PROGRESS_student_id",
                table: "PROGRESS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_POINTS_TRANSACTIONS_student_id",
                table: "POINTS_TRANSACTIONS",
                column: "student_id");
        }
    }
}
