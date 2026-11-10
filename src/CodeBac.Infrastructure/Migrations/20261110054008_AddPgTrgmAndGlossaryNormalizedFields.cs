using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPgTrgmAndGlossaryNormalizedFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.AddColumn<string>(
                name: "definition_ar_normalized",
                table: "GLOSSARY_TERMS",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "term_ar_normalized",
                table: "GLOSSARY_TERMS",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_GLOSSARY_TERMS_def_ar_trgm",
                table: "GLOSSARY_TERMS",
                column: "definition_ar_normalized")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_GLOSSARY_TERMS_def_en_trgm",
                table: "GLOSSARY_TERMS",
                column: "definition_en")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_GLOSSARY_TERMS_term_ar_trgm",
                table: "GLOSSARY_TERMS",
                column: "term_ar_normalized")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_GLOSSARY_TERMS_term_en_trgm",
                table: "GLOSSARY_TERMS",
                column: "term_en")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_GLOSSARY_TERMS_def_ar_trgm",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropIndex(
                name: "IX_GLOSSARY_TERMS_def_en_trgm",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropIndex(
                name: "IX_GLOSSARY_TERMS_term_ar_trgm",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropIndex(
                name: "IX_GLOSSARY_TERMS_term_en_trgm",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropColumn(
                name: "definition_ar_normalized",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropColumn(
                name: "term_ar_normalized",
                table: "GLOSSARY_TERMS");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }
    }
}
