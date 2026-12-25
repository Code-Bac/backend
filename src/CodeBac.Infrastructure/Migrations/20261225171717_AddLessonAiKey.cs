using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLessonAiKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_lesson_key",
                table: "LESSONS",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_lesson_key",
                table: "LESSONS");
        }
    }
}
