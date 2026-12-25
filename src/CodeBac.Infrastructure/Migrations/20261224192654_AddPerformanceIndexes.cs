using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_COMMUNITY_POSTS_lesson_id",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropIndex(
                name: "IX_AUDIT_LOGS_user_id",
                table: "AUDIT_LOGS");

            migrationBuilder.CreateIndex(
                name: "IX_STUDENT_PROFILES_leaderboard",
                table: "STUDENT_PROFILES",
                columns: new[] { "leaderboard_opt_in", "total_points" });

            migrationBuilder.CreateIndex(
                name: "IX_POINTS_TRANSACTIONS_created_student",
                table: "POINTS_TRANSACTIONS",
                columns: new[] { "created_at", "student_id" });

            migrationBuilder.CreateIndex(
                name: "IX_POINTS_TRANSACTIONS_student_created",
                table: "POINTS_TRANSACTIONS",
                columns: new[] { "student_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_student_created",
                table: "LEARNING_RECOMMENDATIONS",
                columns: new[] { "student_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REVISIONS_status_created_at",
                table: "CONTENT_REVISIONS",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REVISIONS_type_entity_rev",
                table: "CONTENT_REVISIONS",
                columns: new[] { "content_type", "content_id", "revision_number" });

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_POSTS_created_at",
                table: "COMMUNITY_POSTS",
                columns: new[] { "created_at", "post_id" });

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_POSTS_lesson_created",
                table: "COMMUNITY_POSTS",
                columns: new[] { "lesson_id", "created_at", "post_id" });

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_action_created_at",
                table: "AUDIT_LOGS",
                columns: new[] { "action", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_created_at",
                table: "AUDIT_LOGS",
                columns: new[] { "created_at", "log_id" });

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_user_created_at",
                table: "AUDIT_LOGS",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_AI_INTERACTIONS_student_lesson_created",
                table: "AI_INTERACTIONS",
                columns: new[] { "student_id", "lesson_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_STUDENT_PROFILES_leaderboard",
                table: "STUDENT_PROFILES");

            migrationBuilder.DropIndex(
                name: "IX_POINTS_TRANSACTIONS_created_student",
                table: "POINTS_TRANSACTIONS");

            migrationBuilder.DropIndex(
                name: "IX_POINTS_TRANSACTIONS_student_created",
                table: "POINTS_TRANSACTIONS");

            migrationBuilder.DropIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_student_created",
                table: "LEARNING_RECOMMENDATIONS");

            migrationBuilder.DropIndex(
                name: "IX_CONTENT_REVISIONS_status_created_at",
                table: "CONTENT_REVISIONS");

            migrationBuilder.DropIndex(
                name: "IX_CONTENT_REVISIONS_type_entity_rev",
                table: "CONTENT_REVISIONS");

            migrationBuilder.DropIndex(
                name: "IX_COMMUNITY_POSTS_created_at",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropIndex(
                name: "IX_COMMUNITY_POSTS_lesson_created",
                table: "COMMUNITY_POSTS");

            migrationBuilder.DropIndex(
                name: "IX_AUDIT_LOGS_action_created_at",
                table: "AUDIT_LOGS");

            migrationBuilder.DropIndex(
                name: "IX_AUDIT_LOGS_created_at",
                table: "AUDIT_LOGS");

            migrationBuilder.DropIndex(
                name: "IX_AUDIT_LOGS_user_created_at",
                table: "AUDIT_LOGS");

            migrationBuilder.DropIndex(
                name: "IX_AI_INTERACTIONS_student_lesson_created",
                table: "AI_INTERACTIONS");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_POSTS_lesson_id",
                table: "COMMUNITY_POSTS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_user_id",
                table: "AUDIT_LOGS",
                column: "user_id");
        }
    }
}
