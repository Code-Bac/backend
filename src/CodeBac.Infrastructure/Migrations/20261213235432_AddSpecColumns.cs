using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSpecColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LESSONS_unit_id",
                table: "LESSONS");

            migrationBuilder.AddColumn<string>(
                name: "textbook_reference",
                table: "QUESTIONS",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "estimated_duration",
                table: "LESSONS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "textbook_reference",
                table: "LESSONS",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "difficulty",
                table: "EXERCISES",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_unit_id_order_index",
                table: "LESSONS",
                columns: new[] { "unit_id", "order_index" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LESSONS_unit_id_order_index",
                table: "LESSONS");

            migrationBuilder.DropColumn(
                name: "textbook_reference",
                table: "QUESTIONS");

            migrationBuilder.DropColumn(
                name: "estimated_duration",
                table: "LESSONS");

            migrationBuilder.DropColumn(
                name: "textbook_reference",
                table: "LESSONS");

            migrationBuilder.DropColumn(
                name: "difficulty",
                table: "EXERCISES");

            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_unit_id",
                table: "LESSONS",
                column: "unit_id");
        }
    }
}
