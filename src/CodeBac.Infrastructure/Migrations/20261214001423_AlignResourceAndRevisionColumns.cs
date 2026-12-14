using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AlignResourceAndRevisionColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CONTENT_REVISIONS_USERS_author_id",
                table: "CONTENT_REVISIONS");

            migrationBuilder.RenameColumn(
                name: "caption",
                table: "LEARNING_RESOURCES",
                newName: "title");

            migrationBuilder.RenameColumn(
                name: "entity_type",
                table: "CONTENT_REVISIONS",
                newName: "content_type");

            migrationBuilder.RenameColumn(
                name: "content_snapshot",
                table: "CONTENT_REVISIONS",
                newName: "content_data");

            migrationBuilder.RenameColumn(
                name: "author_id",
                table: "CONTENT_REVISIONS",
                newName: "created_by");

            migrationBuilder.RenameIndex(
                name: "IX_CONTENT_REVISIONS_author_id",
                table: "CONTENT_REVISIONS",
                newName: "IX_CONTENT_REVISIONS_created_by");

            migrationBuilder.AddColumn<int>(
                name: "revision_number",
                table: "CONTENT_REVISIONS",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddForeignKey(
                name: "FK_CONTENT_REVISIONS_USERS_created_by",
                table: "CONTENT_REVISIONS",
                column: "created_by",
                principalTable: "USERS",
                principalColumn: "user_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CONTENT_REVISIONS_USERS_created_by",
                table: "CONTENT_REVISIONS");

            migrationBuilder.DropColumn(
                name: "revision_number",
                table: "CONTENT_REVISIONS");

            migrationBuilder.RenameColumn(
                name: "title",
                table: "LEARNING_RESOURCES",
                newName: "caption");

            migrationBuilder.RenameColumn(
                name: "created_by",
                table: "CONTENT_REVISIONS",
                newName: "author_id");

            migrationBuilder.RenameColumn(
                name: "content_type",
                table: "CONTENT_REVISIONS",
                newName: "entity_type");

            migrationBuilder.RenameColumn(
                name: "content_data",
                table: "CONTENT_REVISIONS",
                newName: "content_snapshot");

            migrationBuilder.RenameIndex(
                name: "IX_CONTENT_REVISIONS_created_by",
                table: "CONTENT_REVISIONS",
                newName: "IX_CONTENT_REVISIONS_author_id");

            migrationBuilder.AddForeignKey(
                name: "FK_CONTENT_REVISIONS_USERS_author_id",
                table: "CONTENT_REVISIONS",
                column: "author_id",
                principalTable: "USERS",
                principalColumn: "user_id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
