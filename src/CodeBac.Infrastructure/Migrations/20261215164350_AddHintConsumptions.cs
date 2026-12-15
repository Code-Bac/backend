using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHintConsumptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "STUDENT_HINT_CONSUMPTIONS",
                columns: table => new
                {
                    consumption_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exercise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hint_number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    consumed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STUDENT_HINT_CONSUMPTIONS", x => x.consumption_id);
                    table.CheckConstraint("CK_STUDENT_HINT_CONSUMPTIONS_hint_number", "hint_number IN (1, 2)");
                    table.CheckConstraint("CK_STUDENT_HINT_CONSUMPTIONS_status", "status IN ('Pending', 'Consumed', 'Refunded')");
                    table.ForeignKey(
                        name: "FK_STUDENT_HINT_CONSUMPTIONS_EXERCISES_exercise_id",
                        column: x => x.exercise_id,
                        principalTable: "EXERCISES",
                        principalColumn: "exercise_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_STUDENT_HINT_CONSUMPTIONS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_STUDENT_HINT_CONSUMPTIONS_exercise_id",
                table: "STUDENT_HINT_CONSUMPTIONS",
                column: "exercise_id");

            migrationBuilder.CreateIndex(
                name: "UX_STUDENT_HINT_CONSUMPTIONS_active_slot",
                table: "STUDENT_HINT_CONSUMPTIONS",
                columns: new[] { "student_id", "exercise_id", "hint_number" },
                unique: true,
                filter: "status IN ('Pending', 'Consumed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "STUDENT_HINT_CONSUMPTIONS");
        }
    }
}
