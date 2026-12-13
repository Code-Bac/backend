using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveMasteryTierFromQuizAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "mastery_tier",
                table: "QUIZ_ATTEMPTS");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "mastery_tier",
                table: "QUIZ_ATTEMPTS",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);
        }
    }
}
