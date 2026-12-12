using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JOB_LOCK",
                schema: "INVENTORY",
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
                schema: "INVENTORY",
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
                schema: "INVENTORY",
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
                schema: "INVENTORY",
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

            migrationBuilder.InsertData(
                schema: "INVENTORY",
                table: "JOB_LOCK",
                columns: new[] { "NAME", "LAST_RUN_UTC", "LOCKED_BY" },
                values: new object[,]
                {
                    { "inventory.jobs.history-purge", null, null },
                    { "inventory.messaging.purge", null, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUN_EVENTS_RUN",
                schema: "INVENTORY",
                table: "JOB_RUN_EVENTS",
                columns: new[] { "RUN_ID", "ID" });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_DEFINITION",
                schema: "INVENTORY",
                table: "JOB_RUNS",
                columns: new[] { "DEFINITION_ID", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_STATE",
                schema: "INVENTORY",
                table: "JOB_RUNS",
                columns: new[] { "STATE", "CREATED_AT_UTC" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JOB_LOCK",
                schema: "INVENTORY");

            migrationBuilder.DropTable(
                name: "JOB_RUN_EVENTS",
                schema: "INVENTORY");

            migrationBuilder.DropTable(
                name: "JOB_RUNS",
                schema: "INVENTORY");

            migrationBuilder.DropTable(
                name: "JOB_SCHEDULES",
                schema: "INVENTORY");
        }
    }
}
