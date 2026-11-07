using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CodeBac.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Initial_37_Domain_Tables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AspNetRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUsers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FullName = table.Column<string>(type: "text", nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedUserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EmailConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    SecurityStamp = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true),
                    PhoneNumber = table.Column<string>(type: "text", nullable: true),
                    PhoneNumberConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    TwoFactorEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LockoutEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LockoutEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    AccessFailedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUsers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BADGES",
                columns: table => new
                {
                    badge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    points_threshold = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BADGES", x => x.badge_id);
                });

            migrationBuilder.CreateTable(
                name: "GLOSSARY_TERMS",
                columns: table => new
                {
                    term_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_ar = table.Column<string>(type: "text", nullable: false),
                    term_en = table.Column<string>(type: "text", nullable: false),
                    definition_ar = table.Column<string>(type: "text", nullable: false),
                    definition_en = table.Column<string>(type: "text", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GLOSSARY_TERMS", x => x.term_id);
                });

            migrationBuilder.CreateTable(
                name: "SUBJECTS",
                columns: table => new
                {
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title_ar = table.Column<string>(type: "text", nullable: false),
                    title_en = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SUBJECTS", x => x.subject_id);
                });

            migrationBuilder.CreateTable(
                name: "USERS",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false),
                    gender = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "text", nullable: false),
                    email_verified = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USERS", x => x.user_id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetRoleClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoleClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetRoleClaims_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetUserClaims_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserLogins",
                columns: table => new
                {
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    ProviderKey = table.Column<string>(type: "text", nullable: false),
                    ProviderDisplayName = table.Column<string>(type: "text", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserLogins", x => new { x.LoginProvider, x.ProviderKey });
                    table.ForeignKey(
                        name: "FK_AspNetUserLogins_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserRoles",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserRoles", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserTokens",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserTokens", x => new { x.UserId, x.LoginProvider, x.Name });
                    table.ForeignKey(
                        name: "FK_AspNetUserTokens_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MOCK_EXAMS",
                columns: table => new
                {
                    exam_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    score_policy = table.Column<string>(type: "text", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOCK_EXAMS", x => x.exam_id);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAMS_SUBJECTS_subject_id",
                        column: x => x.subject_id,
                        principalTable: "SUBJECTS",
                        principalColumn: "subject_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UNITS",
                columns: table => new
                {
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title_ar = table.Column<string>(type: "text", nullable: false),
                    title_en = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    order_index = table.Column<int>(type: "integer", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UNITS", x => x.unit_id);
                    table.ForeignKey(
                        name: "FK_UNITS_SUBJECTS_subject_id",
                        column: x => x.subject_id,
                        principalTable: "SUBJECTS",
                        principalColumn: "subject_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AUDIT_LOGS",
                columns: table => new
                {
                    log_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: false),
                    details = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUDIT_LOGS", x => x.log_id);
                    table.ForeignKey(
                        name: "FK_AUDIT_LOGS_USERS_user_id",
                        column: x => x.user_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "CONTENT_REVISIONS",
                columns: table => new
                {
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity_type = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_snapshot = table.Column<string>(type: "text", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CONTENT_REVISIONS", x => x.revision_id);
                    table.ForeignKey(
                        name: "FK_CONTENT_REVISIONS_USERS_author_id",
                        column: x => x.author_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PARENT_LINKING_CODES",
                columns: table => new
                {
                    code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    is_used = table.Column<bool>(type: "boolean", nullable: false),
                    used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PARENT_LINKING_CODES", x => x.code_id);
                    table.ForeignKey(
                        name: "FK_PARENT_LINKING_CODES_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PARENT_STUDENT_RELATIONSHIPS",
                columns: table => new
                {
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PARENT_STUDENT_RELATIONSHIPS", x => x.relationship_id);
                    table.ForeignKey(
                        name: "FK_PARENT_STUDENT_RELATIONSHIPS_USERS_parent_id",
                        column: x => x.parent_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PARENT_STUDENT_RELATIONSHIPS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "POINTS_TRANSACTIONS",
                columns: table => new
                {
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    points = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_POINTS_TRANSACTIONS", x => x.transaction_id);
                    table.ForeignKey(
                        name: "FK_POINTS_TRANSACTIONS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "REFRESH_TOKENS",
                columns: table => new
                {
                    token_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "text", nullable: false),
                    is_revoked = table.Column<bool>(type: "boolean", nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REFRESH_TOKENS", x => x.token_id);
                    table.ForeignKey(
                        name: "FK_REFRESH_TOKENS_USERS_user_id",
                        column: x => x.user_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "STREAKS",
                columns: table => new
                {
                    streak_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    current_streak = table.Column<int>(type: "integer", nullable: false),
                    longest_streak = table.Column<int>(type: "integer", nullable: false),
                    last_login_date = table.Column<DateOnly>(type: "date", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STREAKS", x => x.streak_id);
                    table.ForeignKey(
                        name: "FK_STREAKS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "STUDENT_BADGES",
                columns: table => new
                {
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    badge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    earned_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STUDENT_BADGES", x => new { x.student_id, x.badge_id });
                    table.ForeignKey(
                        name: "FK_STUDENT_BADGES_BADGES_badge_id",
                        column: x => x.badge_id,
                        principalTable: "BADGES",
                        principalColumn: "badge_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_STUDENT_BADGES_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "STUDENT_PROFILES",
                columns: table => new
                {
                    student_profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    total_points = table.Column<int>(type: "integer", nullable: false),
                    leaderboard_opt_in = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_STUDENT_PROFILES", x => x.student_profile_id);
                    table.ForeignKey(
                        name: "FK_STUDENT_PROFILES_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MOCK_EXAM_ATTEMPTS",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exam_id = table.Column<Guid>(type: "uuid", nullable: false),
                    score = table.Column<decimal>(type: "numeric", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOCK_EXAM_ATTEMPTS", x => x.attempt_id);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_ATTEMPTS_MOCK_EXAMS_exam_id",
                        column: x => x.exam_id,
                        principalTable: "MOCK_EXAMS",
                        principalColumn: "exam_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_ATTEMPTS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LESSONS",
                columns: table => new
                {
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title_ar = table.Column<string>(type: "text", nullable: false),
                    title_en = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: true),
                    order_index = table.Column<int>(type: "integer", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LESSONS", x => x.lesson_id);
                    table.ForeignKey(
                        name: "FK_LESSONS_UNITS_unit_id",
                        column: x => x.unit_id,
                        principalTable: "UNITS",
                        principalColumn: "unit_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CONTENT_REVIEWS",
                columns: table => new
                {
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "text", nullable: false),
                    comments = table.Column<string>(type: "text", nullable: true),
                    reviewed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CONTENT_REVIEWS", x => x.review_id);
                    table.ForeignKey(
                        name: "FK_CONTENT_REVIEWS_CONTENT_REVISIONS_revision_id",
                        column: x => x.revision_id,
                        principalTable: "CONTENT_REVISIONS",
                        principalColumn: "revision_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CONTENT_REVIEWS_USERS_reviewer_id",
                        column: x => x.reviewer_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AI_INTERACTIONS",
                columns: table => new
                {
                    interaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: true),
                    prompt = table.Column<string>(type: "text", nullable: false),
                    response = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AI_INTERACTIONS", x => x.interaction_id);
                    table.ForeignKey(
                        name: "FK_AI_INTERACTIONS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_AI_INTERACTIONS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "COMMUNITY_POSTS",
                columns: table => new
                {
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: true),
                    title = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_COMMUNITY_POSTS", x => x.post_id);
                    table.ForeignKey(
                        name: "FK_COMMUNITY_POSTS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_COMMUNITY_POSTS_USERS_user_id",
                        column: x => x.user_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EXERCISES",
                columns: table => new
                {
                    exercise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    starter_code = table.Column<string>(type: "text", nullable: true),
                    solution_code = table.Column<string>(type: "text", nullable: false),
                    order_index = table.Column<int>(type: "integer", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EXERCISES", x => x.exercise_id);
                    table.ForeignKey(
                        name: "FK_EXERCISES_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LEARNING_RECOMMENDATIONS",
                columns: table => new
                {
                    recommendation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LEARNING_RECOMMENDATIONS", x => x.recommendation_id);
                    table.ForeignKey(
                        name: "FK_LEARNING_RECOMMENDATIONS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LEARNING_RECOMMENDATIONS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LEARNING_RESOURCES",
                columns: table => new
                {
                    resource_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resource_type = table.Column<string>(type: "text", nullable: false),
                    url = table.Column<string>(type: "text", nullable: false),
                    caption = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LEARNING_RESOURCES", x => x.resource_id);
                    table.ForeignKey(
                        name: "FK_LEARNING_RESOURCES_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LESSON_GLOSSARY_TERMS",
                columns: table => new
                {
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LESSON_GLOSSARY_TERMS", x => new { x.lesson_id, x.term_id });
                    table.ForeignKey(
                        name: "FK_LESSON_GLOSSARY_TERMS_GLOSSARY_TERMS_term_id",
                        column: x => x.term_id,
                        principalTable: "GLOSSARY_TERMS",
                        principalColumn: "term_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LESSON_GLOSSARY_TERMS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PROGRESS",
                columns: table => new
                {
                    progress_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    completion_percentage = table.Column<decimal>(type: "numeric", nullable: false),
                    last_accessed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PROGRESS", x => x.progress_id);
                    table.ForeignKey(
                        name: "FK_PROGRESS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PROGRESS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QUESTIONS",
                columns: table => new
                {
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_text = table.Column<string>(type: "text", nullable: false),
                    question_type = table.Column<string>(type: "text", nullable: false),
                    difficulty = table.Column<string>(type: "text", nullable: false),
                    explanation = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QUESTIONS", x => x.question_id);
                    table.ForeignKey(
                        name: "FK_QUESTIONS_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QUIZZES",
                columns: table => new
                {
                    quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    score_policy = table.Column<string>(type: "text", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QUIZZES", x => x.quiz_id);
                    table.ForeignKey(
                        name: "FK_QUIZZES_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SUMMARIES",
                columns: table => new
                {
                    summary_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SUMMARIES", x => x.summary_id);
                    table.ForeignKey(
                        name: "FK_SUMMARIES_LESSONS_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "LESSONS",
                        principalColumn: "lesson_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "COMMUNITY_ANSWERS",
                columns: table => new
                {
                    answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    is_best_answer = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_COMMUNITY_ANSWERS", x => x.answer_id);
                    table.ForeignKey(
                        name: "FK_COMMUNITY_ANSWERS_COMMUNITY_POSTS_post_id",
                        column: x => x.post_id,
                        principalTable: "COMMUNITY_POSTS",
                        principalColumn: "post_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_COMMUNITY_ANSWERS_USERS_user_id",
                        column: x => x.user_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EXERCISE_SUBMISSIONS",
                columns: table => new
                {
                    submission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exercise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    submitted_code = table.Column<string>(type: "text", nullable: false),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    ai_feedback = table.Column<string>(type: "text", nullable: true),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EXERCISE_SUBMISSIONS", x => x.submission_id);
                    table.ForeignKey(
                        name: "FK_EXERCISE_SUBMISSIONS_EXERCISES_exercise_id",
                        column: x => x.exercise_id,
                        principalTable: "EXERCISES",
                        principalColumn: "exercise_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EXERCISE_SUBMISSIONS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EXERCISE_TEST_CASES",
                columns: table => new
                {
                    test_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exercise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    input = table.Column<string>(type: "text", nullable: false),
                    expected_output = table.Column<string>(type: "text", nullable: false),
                    is_hidden = table.Column<bool>(type: "boolean", nullable: false),
                    order_index = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EXERCISE_TEST_CASES", x => x.test_case_id);
                    table.ForeignKey(
                        name: "FK_EXERCISE_TEST_CASES_EXERCISES_exercise_id",
                        column: x => x.exercise_id,
                        principalTable: "EXERCISES",
                        principalColumn: "exercise_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "HINTS",
                columns: table => new
                {
                    hint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exercise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hint_number = table.Column<int>(type: "integer", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HINTS", x => x.hint_id);
                    table.CheckConstraint("CK_HINTS_hint_number", "hint_number IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_HINTS_EXERCISES_exercise_id",
                        column: x => x.exercise_id,
                        principalTable: "EXERCISES",
                        principalColumn: "exercise_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ANSWER_OPTIONS",
                columns: table => new
                {
                    option_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    option_text = table.Column<string>(type: "text", nullable: false),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ANSWER_OPTIONS", x => x.option_id);
                    table.ForeignKey(
                        name: "FK_ANSWER_OPTIONS_QUESTIONS_question_id",
                        column: x => x.question_id,
                        principalTable: "QUESTIONS",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MOCK_EXAM_QUESTIONS",
                columns: table => new
                {
                    exam_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_index = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOCK_EXAM_QUESTIONS", x => new { x.exam_id, x.question_id });
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_QUESTIONS_MOCK_EXAMS_exam_id",
                        column: x => x.exam_id,
                        principalTable: "MOCK_EXAMS",
                        principalColumn: "exam_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_QUESTIONS_QUESTIONS_question_id",
                        column: x => x.question_id,
                        principalTable: "QUESTIONS",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QUIZ_ATTEMPTS",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                    score = table.Column<decimal>(type: "numeric", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QUIZ_ATTEMPTS", x => x.attempt_id);
                    table.ForeignKey(
                        name: "FK_QUIZ_ATTEMPTS_QUIZZES_quiz_id",
                        column: x => x.quiz_id,
                        principalTable: "QUIZZES",
                        principalColumn: "quiz_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QUIZ_ATTEMPTS_USERS_student_id",
                        column: x => x.student_id,
                        principalTable: "USERS",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QUIZ_QUESTIONS",
                columns: table => new
                {
                    quiz_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_index = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QUIZ_QUESTIONS", x => new { x.quiz_id, x.question_id });
                    table.ForeignKey(
                        name: "FK_QUIZ_QUESTIONS_QUESTIONS_question_id",
                        column: x => x.question_id,
                        principalTable: "QUESTIONS",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QUIZ_QUESTIONS_QUIZZES_quiz_id",
                        column: x => x.quiz_id,
                        principalTable: "QUIZZES",
                        principalColumn: "quiz_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MOCK_EXAM_ANSWERS",
                columns: table => new
                {
                    exam_answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selected_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOCK_EXAM_ANSWERS", x => x.exam_answer_id);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_ANSWERS_ANSWER_OPTIONS_selected_option_id",
                        column: x => x.selected_option_id,
                        principalTable: "ANSWER_OPTIONS",
                        principalColumn: "option_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_ANSWERS_MOCK_EXAM_ATTEMPTS_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "MOCK_EXAM_ATTEMPTS",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MOCK_EXAM_ANSWERS_QUESTIONS_question_id",
                        column: x => x.question_id,
                        principalTable: "QUESTIONS",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QUIZ_ANSWERS",
                columns: table => new
                {
                    quiz_answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selected_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QUIZ_ANSWERS", x => x.quiz_answer_id);
                    table.ForeignKey(
                        name: "FK_QUIZ_ANSWERS_ANSWER_OPTIONS_selected_option_id",
                        column: x => x.selected_option_id,
                        principalTable: "ANSWER_OPTIONS",
                        principalColumn: "option_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QUIZ_ANSWERS_QUESTIONS_question_id",
                        column: x => x.question_id,
                        principalTable: "QUESTIONS",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QUIZ_ANSWERS_QUIZ_ATTEMPTS_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "QUIZ_ATTEMPTS",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AI_INTERACTIONS_lesson_id",
                table: "AI_INTERACTIONS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_AI_INTERACTIONS_student_id",
                table: "AI_INTERACTIONS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_ANSWER_OPTIONS_question_id",
                table: "ANSWER_OPTIONS",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetRoleClaims_RoleId",
                table: "AspNetRoleClaims",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "RoleNameIndex",
                table: "AspNetRoles",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserClaims_UserId",
                table: "AspNetUserClaims",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserLogins_UserId",
                table: "AspNetUserLogins",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserRoles_RoleId",
                table: "AspNetUserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");

            migrationBuilder.CreateIndex(
                name: "UserNameIndex",
                table: "AspNetUsers",
                column: "NormalizedUserName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_user_id",
                table: "AUDIT_LOGS",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_ANSWERS_post_id",
                table: "COMMUNITY_ANSWERS",
                column: "post_id");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_ANSWERS_user_id",
                table: "COMMUNITY_ANSWERS",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_POSTS_lesson_id",
                table: "COMMUNITY_POSTS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_COMMUNITY_POSTS_user_id",
                table: "COMMUNITY_POSTS",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REVIEWS_reviewer_id",
                table: "CONTENT_REVIEWS",
                column: "reviewer_id");

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REVIEWS_revision_id",
                table: "CONTENT_REVIEWS",
                column: "revision_id");

            migrationBuilder.CreateIndex(
                name: "IX_CONTENT_REVISIONS_author_id",
                table: "CONTENT_REVISIONS",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_SUBMISSIONS_exercise_id",
                table: "EXERCISE_SUBMISSIONS",
                column: "exercise_id");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_SUBMISSIONS_student_id",
                table: "EXERCISE_SUBMISSIONS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISE_TEST_CASES_exercise_id",
                table: "EXERCISE_TEST_CASES",
                column: "exercise_id");

            migrationBuilder.CreateIndex(
                name: "IX_EXERCISES_lesson_id",
                table: "EXERCISES",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_HINTS_exercise_id",
                table: "HINTS",
                column: "exercise_id");

            migrationBuilder.CreateIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_lesson_id",
                table: "LEARNING_RECOMMENDATIONS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_LEARNING_RECOMMENDATIONS_student_id",
                table: "LEARNING_RECOMMENDATIONS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_LEARNING_RESOURCES_lesson_id",
                table: "LEARNING_RESOURCES",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_LESSON_GLOSSARY_TERMS_term_id",
                table: "LESSON_GLOSSARY_TERMS",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "IX_LESSONS_unit_id",
                table: "LESSONS",
                column: "unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ANSWERS_attempt_id",
                table: "MOCK_EXAM_ANSWERS",
                column: "attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ANSWERS_question_id",
                table: "MOCK_EXAM_ANSWERS",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ANSWERS_selected_option_id",
                table: "MOCK_EXAM_ANSWERS",
                column: "selected_option_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_exam_id",
                table: "MOCK_EXAM_ATTEMPTS",
                column: "exam_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_ATTEMPTS_student_id",
                table: "MOCK_EXAM_ATTEMPTS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAM_QUESTIONS_question_id",
                table: "MOCK_EXAM_QUESTIONS",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOCK_EXAMS_subject_id",
                table: "MOCK_EXAMS",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "IX_PARENT_LINKING_CODES_code",
                table: "PARENT_LINKING_CODES",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PARENT_LINKING_CODES_student_id",
                table: "PARENT_LINKING_CODES",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_PARENT_STUDENT_RELATIONSHIPS_parent_id",
                table: "PARENT_STUDENT_RELATIONSHIPS",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "IX_PARENT_STUDENT_RELATIONSHIPS_student_id",
                table: "PARENT_STUDENT_RELATIONSHIPS",
                column: "student_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_POINTS_TRANSACTIONS_student_id",
                table: "POINTS_TRANSACTIONS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_PROGRESS_lesson_id",
                table: "PROGRESS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_PROGRESS_student_id",
                table: "PROGRESS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUESTIONS_lesson_id",
                table: "QUESTIONS",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ANSWERS_attempt_id",
                table: "QUIZ_ANSWERS",
                column: "attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ANSWERS_question_id",
                table: "QUIZ_ANSWERS",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ANSWERS_selected_option_id",
                table: "QUIZ_ANSWERS",
                column: "selected_option_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ATTEMPTS_quiz_id",
                table: "QUIZ_ATTEMPTS",
                column: "quiz_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_ATTEMPTS_student_id",
                table: "QUIZ_ATTEMPTS",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZ_QUESTIONS_question_id",
                table: "QUIZ_QUESTIONS",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "IX_QUIZZES_lesson_id",
                table: "QUIZZES",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_user_id",
                table: "REFRESH_TOKENS",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_STREAKS_student_id",
                table: "STREAKS",
                column: "student_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_STUDENT_BADGES_badge_id",
                table: "STUDENT_BADGES",
                column: "badge_id");

            migrationBuilder.CreateIndex(
                name: "IX_STUDENT_PROFILES_student_id",
                table: "STUDENT_PROFILES",
                column: "student_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SUMMARIES_lesson_id",
                table: "SUMMARIES",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "IX_UNITS_subject_id",
                table: "UNITS",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "IX_USERS_email",
                table: "USERS",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AI_INTERACTIONS");

            migrationBuilder.DropTable(
                name: "AspNetRoleClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserLogins");

            migrationBuilder.DropTable(
                name: "AspNetUserRoles");

            migrationBuilder.DropTable(
                name: "AspNetUserTokens");

            migrationBuilder.DropTable(
                name: "AUDIT_LOGS");

            migrationBuilder.DropTable(
                name: "COMMUNITY_ANSWERS");

            migrationBuilder.DropTable(
                name: "CONTENT_REVIEWS");

            migrationBuilder.DropTable(
                name: "EXERCISE_SUBMISSIONS");

            migrationBuilder.DropTable(
                name: "EXERCISE_TEST_CASES");

            migrationBuilder.DropTable(
                name: "HINTS");

            migrationBuilder.DropTable(
                name: "LEARNING_RECOMMENDATIONS");

            migrationBuilder.DropTable(
                name: "LEARNING_RESOURCES");

            migrationBuilder.DropTable(
                name: "LESSON_GLOSSARY_TERMS");

            migrationBuilder.DropTable(
                name: "MOCK_EXAM_ANSWERS");

            migrationBuilder.DropTable(
                name: "MOCK_EXAM_QUESTIONS");

            migrationBuilder.DropTable(
                name: "PARENT_LINKING_CODES");

            migrationBuilder.DropTable(
                name: "PARENT_STUDENT_RELATIONSHIPS");

            migrationBuilder.DropTable(
                name: "POINTS_TRANSACTIONS");

            migrationBuilder.DropTable(
                name: "PROGRESS");

            migrationBuilder.DropTable(
                name: "QUIZ_ANSWERS");

            migrationBuilder.DropTable(
                name: "QUIZ_QUESTIONS");

            migrationBuilder.DropTable(
                name: "REFRESH_TOKENS");

            migrationBuilder.DropTable(
                name: "STREAKS");

            migrationBuilder.DropTable(
                name: "STUDENT_BADGES");

            migrationBuilder.DropTable(
                name: "STUDENT_PROFILES");

            migrationBuilder.DropTable(
                name: "SUMMARIES");

            migrationBuilder.DropTable(
                name: "AspNetRoles");

            migrationBuilder.DropTable(
                name: "AspNetUsers");

            migrationBuilder.DropTable(
                name: "COMMUNITY_POSTS");

            migrationBuilder.DropTable(
                name: "CONTENT_REVISIONS");

            migrationBuilder.DropTable(
                name: "EXERCISES");

            migrationBuilder.DropTable(
                name: "GLOSSARY_TERMS");

            migrationBuilder.DropTable(
                name: "MOCK_EXAM_ATTEMPTS");

            migrationBuilder.DropTable(
                name: "ANSWER_OPTIONS");

            migrationBuilder.DropTable(
                name: "QUIZ_ATTEMPTS");

            migrationBuilder.DropTable(
                name: "BADGES");

            migrationBuilder.DropTable(
                name: "MOCK_EXAMS");

            migrationBuilder.DropTable(
                name: "QUESTIONS");

            migrationBuilder.DropTable(
                name: "QUIZZES");

            migrationBuilder.DropTable(
                name: "USERS");

            migrationBuilder.DropTable(
                name: "LESSONS");

            migrationBuilder.DropTable(
                name: "UNITS");

            migrationBuilder.DropTable(
                name: "SUBJECTS");
        }
    }
}
