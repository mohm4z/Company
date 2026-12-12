using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "WORKFLOW");

            migrationBuilder.CreateTable(
                name: "DEFINITIONS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DEF_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    VERSION = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    LIVE_SLOT = table.Column<string>(type: "NVARCHAR2(450)", maxLength: 450, nullable: true),
                    NAME_EN = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    NAME_AR = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    USES_STARTER = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    DOCUMENT = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    DOCUMENT_HASH = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    CREATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    CREATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    PUBLISHED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    PUBLISHED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    RETIRED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DEFINITIONS", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "IDEMPOTENCY_KEYS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    KEY_HASH = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    FINGERPRINT = table.Column<string>(type: "NVARCHAR2(64)", maxLength: 64, nullable: false),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    EXPIRES_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    RESPONSE_STATUS = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    CONTENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LOCATION = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    BODY = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IDEMPOTENCY_KEYS", x => x.KEY_HASH);
                });

            migrationBuilder.CreateTable(
                name: "INBOX_MESSAGES",
                schema: "WORKFLOW",
                columns: table => new
                {
                    MESSAGE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TOPIC = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    EVENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    HANDLED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INBOX_MESSAGES", x => x.MESSAGE_ID);
                });

            migrationBuilder.CreateTable(
                name: "JOB_LOCK",
                schema: "WORKFLOW",
                columns: table => new
                {
                    NAME = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    LOCKED_BY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LAST_RUN_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_LOCK", x => x.NAME);
                });

            migrationBuilder.CreateTable(
                name: "OUTBOX_LOCK",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LOCKED_BY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LOCKED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OUTBOX_LOCK", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "OUTBOX_MESSAGES",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    MESSAGE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TOPIC = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    MESSAGE_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    EVENT_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    PAYLOAD = table.Column<string>(type: "NCLOB", nullable: false),
                    OCCURRED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    TRACE_PARENT = table.Column<string>(type: "VARCHAR2(55)", unicode: false, maxLength: 55, nullable: true),
                    PROCESSED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LAST_ERROR = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OUTBOX_MESSAGES", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "PEOPLE",
                schema: "WORKFLOW",
                columns: table => new
                {
                    SUBJECT = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DISPLAY_NAME = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    ACTIVE = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    UPDATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PEOPLE", x => x.SUBJECT);
                });

            migrationBuilder.CreateTable(
                name: "PERSON_GROUPS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    SOURCE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SUBJECT = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    GROUP_CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PERSON_GROUPS", x => new { x.SOURCE, x.SUBJECT, x.GROUP_CODE, x.SCOPE });
                });

            migrationBuilder.CreateTable(
                name: "PERSON_MANAGERS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    SOURCE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SUBJECT = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    RELATION = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    MANAGER = table.Column<Guid>(type: "RAW(16)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PERSON_MANAGERS", x => new { x.SOURCE, x.SUBJECT, x.RELATION });
                });

            migrationBuilder.CreateTable(
                name: "CASES",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DEFINITION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DEF_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    DEF_VERSION = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    BUSINESS_KEY = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: true),
                    OPEN_SLOT = table.Column<string>(type: "NVARCHAR2(450)", maxLength: 450, nullable: true),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    PREVIOUS_STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    STEP_VISIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    STEP_ENTERED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    OUTCOME = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    PRIORITY = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    DATA = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    STEP_ACTORS = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    STARTED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    STARTED_BY_CLIENT = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    STARTED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CLOSED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    LAST_SEQ = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    EVENT_SEQ = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CASES", x => x.ID);
                    table.ForeignKey(
                        name: "FK_CASES_DEFINITION",
                        column: x => x.DEFINITION_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "DEFINITIONS",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HISTORY",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    SEQ = table.Column<long>(type: "NUMBER(19)", nullable: false),
                    KIND = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    TRANSITION = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    FROM_STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    TO_STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    TRIGGER_KIND = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: true),
                    ACTOR_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    CLIENT = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    TASK_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    REF_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    SUBJECT = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    COMMENT_TEXT = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    REASON_CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    INPUTS = table.Column<string>(type: "NVARCHAR2(2000)", nullable: true),
                    DETAILS = table.Column<string>(type: "NVARCHAR2(2000)", nullable: true),
                    AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HISTORY", x => x.ID);
                    table.ForeignKey(
                        name: "FK_HISTORY_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JOBS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STEP_VISIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    JOB_TYPE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    INPUT = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    ATTEMPT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    RESULT = table.Column<string>(type: "NVARCHAR2(2000)", nullable: true),
                    ERROR_CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    LAST_ERROR = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    DEADLINE_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CREATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    COMPLETED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOBS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_JOBS_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TASKS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DEF_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STEP_VISIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    TITLE_EN = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    TITLE_AR = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    QUEUE_CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    ASSIGNEE = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ASSIGNED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    HOLDER_ONLY = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    OUTCOME = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    COMPLETED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    COMPLETED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    DUE_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    PRIORITY = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    CREATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TASKS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_TASKS_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TASK_CANDIDATES",
                schema: "WORKFLOW",
                columns: table => new
                {
                    KIND = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    VALUE = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    TASK_ID = table.Column<Guid>(type: "RAW(16)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TASK_CANDIDATES", x => new { x.TASK_ID, x.KIND, x.VALUE });
                    table.ForeignKey(
                        name: "FK_TASK_CANDIDATES_TASK",
                        column: x => x.TASK_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "TASKS",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                schema: "WORKFLOW",
                table: "JOB_LOCK",
                columns: new[] { "NAME", "LAST_RUN_UTC", "LOCKED_BY" },
                values: new object[] { "retention", null, null });

            migrationBuilder.InsertData(
                schema: "WORKFLOW",
                table: "OUTBOX_LOCK",
                columns: new[] { "ID", "LOCKED_AT_UTC", "LOCKED_BY" },
                values: new object[] { 1, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_CASES_DEFINITION_ID",
                schema: "WORKFLOW",
                table: "CASES",
                column: "DEFINITION_ID");

            migrationBuilder.CreateIndex(
                name: "IX_CASES_STARTED_BY",
                schema: "WORKFLOW",
                table: "CASES",
                columns: new[] { "STARTED_BY", "STATUS" });

            migrationBuilder.CreateIndex(
                name: "IX_CASES_STATUS_STEP",
                schema: "WORKFLOW",
                table: "CASES",
                columns: new[] { "STATUS", "DEF_KEY", "STEP" });

            migrationBuilder.CreateIndex(
                name: "UX_CASES_OPEN_SLOT",
                schema: "WORKFLOW",
                table: "CASES",
                column: "OPEN_SLOT",
                unique: true,
                filter: "\"OPEN_SLOT\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_DEFINITIONS_KEY_VERSION",
                schema: "WORKFLOW",
                table: "DEFINITIONS",
                columns: new[] { "DEF_KEY", "VERSION", "SCOPE" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_DEFINITIONS_LIVE_SLOT",
                schema: "WORKFLOW",
                table: "DEFINITIONS",
                column: "LIVE_SLOT",
                unique: true,
                filter: "\"LIVE_SLOT\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_HISTORY_CASE_SEQ",
                schema: "WORKFLOW",
                table: "HISTORY",
                columns: new[] { "CASE_ID", "SEQ" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IDEMPOTENCY_KEYS_EXPIRES",
                schema: "WORKFLOW",
                table: "IDEMPOTENCY_KEYS",
                column: "EXPIRES_AT_UTC");

            migrationBuilder.CreateIndex(
                name: "IX_JOBS_TYPE_STATUS",
                schema: "WORKFLOW",
                table: "JOBS",
                columns: new[] { "JOB_TYPE", "STATUS" });

            migrationBuilder.CreateIndex(
                name: "UX_JOBS_CASE_VISIT",
                schema: "WORKFLOW",
                table: "JOBS",
                columns: new[] { "CASE_ID", "STEP_VISIT" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OUTBOX_MESSAGES_PENDING",
                schema: "WORKFLOW",
                table: "OUTBOX_MESSAGES",
                columns: new[] { "PROCESSED_AT_UTC", "ID" });

            migrationBuilder.CreateIndex(
                name: "UX_OUTBOX_MESSAGES_MESSAGE_ID",
                schema: "WORKFLOW",
                table: "OUTBOX_MESSAGES",
                column: "MESSAGE_ID",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PERSON_GROUPS_SUBJECT",
                schema: "WORKFLOW",
                table: "PERSON_GROUPS",
                column: "SUBJECT");

            migrationBuilder.CreateIndex(
                name: "IX_TASK_CANDIDATES_VALUE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                columns: new[] { "KIND", "VALUE", "TASK_ID" });

            migrationBuilder.CreateIndex(
                name: "IX_TASKS_ASSIGNEE",
                schema: "WORKFLOW",
                table: "TASKS",
                columns: new[] { "ASSIGNEE", "STATUS" });

            migrationBuilder.CreateIndex(
                name: "IX_TASKS_CASE",
                schema: "WORKFLOW",
                table: "TASKS",
                column: "CASE_ID");

            migrationBuilder.CreateIndex(
                name: "IX_TASKS_STATUS",
                schema: "WORKFLOW",
                table: "TASKS",
                columns: new[] { "STATUS", "PRIORITY", "CREATED_AT" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HISTORY",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "IDEMPOTENCY_KEYS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "INBOX_MESSAGES",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "JOB_LOCK",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "JOBS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "OUTBOX_LOCK",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "OUTBOX_MESSAGES",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "PEOPLE",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "PERSON_GROUPS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "PERSON_MANAGERS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "TASK_CANDIDATES",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "TASKS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "CASES",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "DEFINITIONS",
                schema: "WORKFLOW");
        }
    }
}
