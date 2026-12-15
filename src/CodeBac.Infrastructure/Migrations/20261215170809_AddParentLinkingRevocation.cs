using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentLinkingRevocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PARENT_LINKING_CODES_student_id",
                table: "PARENT_LINKING_CODES");

            migrationBuilder.AddColumn<DateTime>(
                name: "expires_at",
                table: "PARENT_LINKING_CODES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "revoked_at",
                table: "PARENT_LINKING_CODES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_PARENT_LINKING_CODES_active",
                table: "PARENT_LINKING_CODES",
                column: "student_id",
                unique: true,
                filter: "is_used = false AND revoked_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_PARENT_LINKING_CODES_active",
                table: "PARENT_LINKING_CODES");

            migrationBuilder.DropColumn(
                name: "expires_at",
                table: "PARENT_LINKING_CODES");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                table: "PARENT_LINKING_CODES");

            migrationBuilder.CreateIndex(
                name: "IX_PARENT_LINKING_CODES_student_id",
                table: "PARENT_LINKING_CODES",
                column: "student_id");
        }
    }
}
