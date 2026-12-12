using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DistributionAndVersionMove : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AWAITS_ALLOCATION",
                schema: "WORKFLOW",
                table: "TASKS",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "MIGRATION_PLANS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    DEF_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    FROM_DEFINITION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    FROM_VERSION = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    TO_DEFINITION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TO_VERSION = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    STEP_MAP = table.Column<string>(type: "NCLOB", nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    CHECKED_TREES = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    MOVABLE = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    MOVED = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    REFUSED = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    CREATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    CREATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    STARTED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    STARTED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    FINISHED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MIGRATION_PLANS", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "MIGRATION_REFUSALS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    PLAN_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    ROOT_CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    REASON = table.Column<string>(type: "NVARCHAR2(1000)", maxLength: 1000, nullable: false),
                    AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MIGRATION_REFUSALS", x => new { x.PLAN_ID, x.ROOT_CASE_ID });
                });

            migrationBuilder.InsertData(
                schema: "WORKFLOW",
                table: "JOB_LOCK",
                columns: new[] { "NAME", "LAST_RUN_UTC", "LOCKED_BY" },
                values: new object[] { "migrations", null, null });

            migrationBuilder.CreateIndex(
                name: "IX_TASKS_QUEUE",
                schema: "WORKFLOW",
                table: "TASKS",
                columns: new[] { "DEF_KEY", "QUEUE_CODE", "ASSIGNEE" });

            migrationBuilder.CreateIndex(
                name: "IX_MIGRATION_PLANS_STATUS",
                schema: "WORKFLOW",
                table: "MIGRATION_PLANS",
                column: "STATUS");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MIGRATION_PLANS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "MIGRATION_REFUSALS",
                schema: "WORKFLOW");

            migrationBuilder.DropIndex(
                name: "IX_TASKS_QUEUE",
                schema: "WORKFLOW",
                table: "TASKS");

            migrationBuilder.DeleteData(
                schema: "WORKFLOW",
                table: "JOB_LOCK",
                keyColumn: "NAME",
                keyValue: "migrations");

            migrationBuilder.DropColumn(
                name: "AWAITS_ALLOCATION",
                schema: "WORKFLOW",
                table: "TASKS");
        }
    }
}
