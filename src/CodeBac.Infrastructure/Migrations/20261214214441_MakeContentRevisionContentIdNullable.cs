using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MakeContentRevisionContentIdNullable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "entity_id",
                table: "CONTENT_REVISIONS",
                newName: "content_id");

            migrationBuilder.AlterColumn<Guid>(
                name: "content_id",
                table: "CONTENT_REVISIONS",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.Sql(
                """UPDATE "CONTENT_REVISIONS" SET content_id = NULL WHERE content_id = '00000000-0000-0000-0000-000000000000';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """UPDATE "CONTENT_REVISIONS" SET content_id = '00000000-0000-0000-0000-000000000000' WHERE content_id IS NULL;""");

            migrationBuilder.RenameColumn(
                name: "content_id",
                table: "CONTENT_REVISIONS",
                newName: "entity_id");

            migrationBuilder.AlterColumn<Guid>(
                name: "entity_id",
                table: "CONTENT_REVISIONS",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
