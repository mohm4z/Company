using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Integration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JOB_LOCK",
                schema: "INTEGRATION",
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
                name: "JOB_RUN_EVENTS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ID = table.Column<long>(type: "NUMBER(19)", nullable: false)
                        .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1"),
                    RUN_ID = table.Column<string>(type: "VARCHAR2(64)", unicode: false, maxLength: 64, nullable: false),
                    AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    STATE = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: false),
                    ATTEMPT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    REASON = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: true),
                    ERROR_ID = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_RUN_EVENTS", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "JOB_RUNS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    RUN_ID = table.Column<string>(type: "VARCHAR2(64)", unicode: false, maxLength: 64, nullable: false),
                    DEFINITION_ID = table.Column<string>(type: "VARCHAR2(100)", unicode: false, maxLength: 100, nullable: false),
                    TRIGGER = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: false),
                    STATE = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: false),
                    OPERATION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    INPUT_JSON = table.Column<string>(type: "NCLOB", nullable: true),
                    REQUESTED_BY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    SCHEDULED_FOR_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    STARTED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    FINISHED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ATTEMPT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    SERVER_NAME = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    PROGRESS_STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    PROGRESS_DONE = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    PROGRESS_TOTAL = table.Column<long>(type: "NUMBER(19)", nullable: true),
                    PROGRESS_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ERROR_ID = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: true),
                    ERROR_MESSAGE = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: true),
                    TRACE_ID = table.Column<string>(type: "VARCHAR2(32)", unicode: false, maxLength: 32, nullable: true),
                    UPDATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_RUNS", x => x.RUN_ID);
                });

            migrationBuilder.CreateTable(
                name: "JOB_SCHEDULES",
                schema: "INTEGRATION",
                columns: table => new
                {
                    DEFINITION_ID = table.Column<string>(type: "VARCHAR2(100)", unicode: false, maxLength: 100, nullable: false),
                    PAUSED = table.Column<bool>(type: "BOOLEAN", nullable: false),
                    CHANGED_BY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    CHANGED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_SCHEDULES", x => x.DEFINITION_ID);
                });

            migrationBuilder.CreateTable(
                name: "JOB_SUBMISSIONS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CALLER = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    CALLER_NAME = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    ACTION = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: false),
                    REQUEST_KEY_HASH = table.Column<string>(type: "VARCHAR2(64)", unicode: false, maxLength: 64, nullable: false),
                    FINGERPRINT = table.Column<string>(type: "VARCHAR2(64)", unicode: false, maxLength: 64, nullable: false),
                    TARGET = table.Column<string>(type: "VARCHAR2(100)", unicode: false, maxLength: 100, nullable: false),
                    DEFINITION_ID = table.Column<string>(type: "VARCHAR2(100)", unicode: false, maxLength: 100, nullable: false),
                    OPERATION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    REQUEST_JSON = table.Column<string>(type: "NCLOB", nullable: true),
                    TRACE_ID = table.Column<string>(type: "VARCHAR2(32)", unicode: false, maxLength: 32, nullable: true),
                    STATE = table.Column<string>(type: "VARCHAR2(20)", unicode: false, maxLength: 20, nullable: false),
                    RUN_ID = table.Column<string>(type: "VARCHAR2(64)", unicode: false, maxLength: 64, nullable: true),
                    RESULT_STATUS = table.Column<int>(type: "NUMBER(10)", nullable: true),
                    RESULT_CODE = table.Column<string>(type: "VARCHAR2(100)", unicode: false, maxLength: 100, nullable: true),
                    RESULT_DETAIL = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: true),
                    CREATED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    COMPLETED_AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_SUBMISSIONS", x => x.ID);
                });

            migrationBuilder.InsertData(
                schema: "INTEGRATION",
                table: "JOB_LOCK",
                columns: new[] { "NAME", "LAST_RUN_UTC", "LOCKED_BY" },
                values: new object[,]
                {
                    { "integration.calls.purge", null, null },
                    { "integration.history.purge", null, null },
                    { "integration.jobs.history-purge", null, null },
                    { "integration.messaging.purge", null, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUN_EVENTS_RUN",
                schema: "INTEGRATION",
                table: "JOB_RUN_EVENTS",
                columns: new[] { "RUN_ID", "ID" });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_DEFINITION",
                schema: "INTEGRATION",
                table: "JOB_RUNS",
                columns: new[] { "DEFINITION_ID", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_OPERATION",
                schema: "INTEGRATION",
                table: "JOB_RUNS",
                column: "OPERATION_ID");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_STATE",
                schema: "INTEGRATION",
                table: "JOB_RUNS",
                columns: new[] { "STATE", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_SUBMISSIONS_STATE",
                schema: "INTEGRATION",
                table: "JOB_SUBMISSIONS",
                columns: new[] { "STATE", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "UX_JOB_SUBMISSIONS_KEY",
                schema: "INTEGRATION",
                table: "JOB_SUBMISSIONS",
                columns: new[] { "CALLER", "ACTION", "REQUEST_KEY_HASH" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JOB_LOCK",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "JOB_RUN_EVENTS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "JOB_RUNS",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "JOB_SCHEDULES",
                schema: "INTEGRATION");

            migrationBuilder.DropTable(
                name: "JOB_SUBMISSIONS",
                schema: "INTEGRATION");
        }
    }
}
