using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddContentReindexQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CONTENT_REINDEX_QUEUE",
                columns: table => new
                {
                    reindex_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_type = table.Column<string>(type: "text", nullable: false),
                    content_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Pending"),
                    processed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CONTENT_REINDEX_QUEUE", x => x.reindex_id);
                    table.ForeignKey(
                        name: "FK_CONTENT_REINDEX_QUEUE_CONTENT_REVISIONS_revision_id",
                        column: x => x.revision_id,
                        principalTable: "CONTENT_REVISIONS",
                        principalColumn: "revision_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REINDEX_QUEUE_revision_id",
                table: "CONTENT_REINDEX_QUEUE",
                column: "revision_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REINDEX_QUEUE_status_created_at",
                table: "CONTENT_REINDEX_QUEUE",
                columns: new[] { "status", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CONTENT_REINDEX_QUEUE");
        }
    }
}
