using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSecurityHardeningSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "family_expires_at",
                table: "REFRESH_TOKENS",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "interaction_type",
                table: "AI_INTERACTIONS",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Tutor");

            migrationBuilder.CreateTable(
                name: "DATA_PROTECTION_KEYS",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    friendly_name = table.Column<string>(type: "text", nullable: true),
                    xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DATA_PROTECTION_KEYS", x => x.id);
                });

            migrationBuilder.Sql(@"
                UPDATE ""REFRESH_TOKENS""
                SET family_expires_at = COALESCE(created_at, NOW()) + INTERVAL '30 days'
                WHERE family_expires_at <= TIMESTAMPTZ '0001-01-01 00:00:00+00';");

            migrationBuilder.Sql(@"
                UPDATE ""AI_INTERACTIONS""
                SET interaction_type = 'Hint'
                WHERE prompt LIKE 'HINT_REQUEST:%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DATA_PROTECTION_KEYS");

            migrationBuilder.DropColumn(
                name: "family_expires_at",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropColumn(
                name: "interaction_type",
                table: "AI_INTERACTIONS");
        }
    }
}
