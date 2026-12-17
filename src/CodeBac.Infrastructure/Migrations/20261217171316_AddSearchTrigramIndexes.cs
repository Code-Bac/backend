using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSearchTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_content_trgm",
                table: "LESSONS",
                column: "content")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_title_ar_trgm",
                table: "LESSONS",
                column: "title_ar")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_title_en_trgm",
                table: "LESSONS",
                column: "title_en")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISES_description_trgm",
                table: "EXERCISES",
                column: "description")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISES_title_trgm",
                table: "EXERCISES",
                column: "title")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LESSONS_content_trgm",
                table: "LESSONS");

            migrationBuilder.DropIndex(
                name: "IX_LESSONS_title_ar_trgm",
                table: "LESSONS");

            migrationBuilder.DropIndex(
                name: "IX_LESSONS_title_en_trgm",
                table: "LESSONS");

            migrationBuilder.DropIndex(
                name: "IX_EXERCISES_description_trgm",
                table: "EXERCISES");

            migrationBuilder.DropIndex(
                name: "IX_EXERCISES_title_trgm",
                table: "EXERCISES");
        }
    }
}
