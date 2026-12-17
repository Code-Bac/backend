using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCommunitySoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_COMMUNITY_ANSWERS_post_id",
                table: "COMMUNITY_ANSWERS");

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "COMMUNITY_POSTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "COMMUNITY_POSTS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                table: "COMMUNITY_POSTS",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "COMMUNITY_ANSWERS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "COMMUNITY_ANSWERS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                table: "COMMUNITY_ANSWERS",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_ANSWERS_post_best_created",
                table: "COMMUNITY_ANSWERS",
                columns: new[] { "post_id", "is_best_answer", "created_at", "answer_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_COMMUNITY_ANSWERS_post_best_created",
                table: "COMMUNITY_ANSWERS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "COMMUNITY_ANSWERS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "COMMUNITY_ANSWERS");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                table: "COMMUNITY_ANSWERS");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_ANSWERS_post_id",
                table: "COMMUNITY_ANSWERS",
                column: "post_id");
        }
    }
}
