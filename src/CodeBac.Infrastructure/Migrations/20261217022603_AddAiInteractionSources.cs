using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiInteractionSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AI_INTERACTIONS_student_id",
                table: "AI_INTERACTIONS");

            migrationBuilder.AddColumn<bool>(
                name: "out_of_scope",
                table: "AI_INTERACTIONS",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "sources_json",
                table: "AI_INTERACTIONS",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AI_INTERACTIONS_student_created",
                table: "AI_INTERACTIONS",
                columns: new[] { "student_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AI_INTERACTIONS_student_created",
                table: "AI_INTERACTIONS");

            migrationBuilder.DropColumn(
                name: "out_of_scope",
                table: "AI_INTERACTIONS");

            migrationBuilder.DropColumn(
                name: "sources_json",
                table: "AI_INTERACTIONS");

            migrationBuilder.CreateIndex(
                name: "IX_AI_INTERACTIONS_student_id",
                table: "AI_INTERACTIONS",
                column: "student_id");
        }
    }
}
