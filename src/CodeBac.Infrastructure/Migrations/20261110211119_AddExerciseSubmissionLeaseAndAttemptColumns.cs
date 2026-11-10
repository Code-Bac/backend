using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExerciseSubmissionLeaseAndAttemptColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EXERCISE_SUBMISSIONS_student_id",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.AddColumn<Guid>(
                name: "ai_lease_token",
                table: "EXERCISE_SUBMISSIONS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ai_lease_until",
                table: "EXERCISE_SUBMISSIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ai_retry_count",
                table: "EXERCISE_SUBMISSIONS",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "attempt_number",
                table: "EXERCISE_SUBMISSIONS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "lease_heartbeat_at",
                table: "EXERCISE_SUBMISSIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lease_token",
                table: "EXERCISE_SUBMISSIONS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "lease_until",
                table: "EXERCISE_SUBMISSIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "EXERCISE_SUBMISSIONS",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Completed");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_SUBMISSIONS_recovery",
                table: "EXERCISE_SUBMISSIONS",
                columns: new[] { "status", "lease_until" },
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt",
                table: "EXERCISE_SUBMISSIONS",
                columns: new[] { "student_id", "exercise_id", "attempt_number" },
                unique: true,
                filter: "attempt_number IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EXERCISE_SUBMISSIONS_attempt_number",
                table: "EXERCISE_SUBMISSIONS",
                sql: "attempt_number IS NULL OR (attempt_number >= 1 AND attempt_number <= 5)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EXERCISE_SUBMISSIONS_status",
                table: "EXERCISE_SUBMISSIONS",
                sql: "status IN ('Pending', 'Completed', 'TimedOut', 'Failed', 'ExecutionError')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EXERCISE_SUBMISSIONS_recovery",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropIndex(
                name: "UX_EXERCISE_SUBMISSIONS_student_exercise_attempt",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EXERCISE_SUBMISSIONS_attempt_number",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EXERCISE_SUBMISSIONS_status",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "ai_lease_token",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "ai_lease_until",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "ai_retry_count",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "attempt_number",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "lease_heartbeat_at",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "lease_token",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "lease_until",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropColumn(
                name: "status",
                table: "EXERCISE_SUBMISSIONS");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_SUBMISSIONS_student_id",
                table: "EXERCISE_SUBMISSIONS",
                column: "student_id");
        }
    }
}
