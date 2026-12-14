using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "UNITS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "UNITS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "SUMMARIES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "SUMMARIES",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "SUBJECTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "SUBJECTS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "QUIZZES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "QUIZZES",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "QUESTIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "QUESTIONS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "MOCK_EXAMS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "MOCK_EXAMS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "LESSONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "LESSONS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "LEARNING_RESOURCES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "LEARNING_RESOURCES",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "GLOSSARY_TERMS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "GLOSSARY_TERMS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at",
                table: "EXERCISES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by",
                table: "EXERCISES",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "UNITS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "UNITS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "SUMMARIES");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "SUMMARIES");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "SUBJECTS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "SUBJECTS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "QUIZZES");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "QUIZZES");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "QUESTIONS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "QUESTIONS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "MOCK_EXAMS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "MOCK_EXAMS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "LESSONS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "LESSONS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "LEARNING_RESOURCES");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "LEARNING_RESOURCES");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "GLOSSARY_TERMS");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "EXERCISES");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "EXERCISES");
        }
    }
}
