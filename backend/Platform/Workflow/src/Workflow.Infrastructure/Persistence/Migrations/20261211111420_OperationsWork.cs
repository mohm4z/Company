using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OperationsWork : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "REMAINING_SECONDS",
                schema: "WORKFLOW",
                table: "TIMERS",
                type: "NUMBER(19)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RESUME_STATUS",
                schema: "WORKFLOW",
                table: "TASKS",
                type: "NVARCHAR2(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LEASE_OWNER",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "NVARCHAR2(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LEASE_TOKEN",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LEASE_UNTIL",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NEXT_ATTEMPT_AT",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PARKED",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RETRIES_LEFT",
                schema: "WORKFLOW",
                table: "JOBS",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "INCIDENTS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    KIND = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    CAUSE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    STEP = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STEP_VISIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    REF_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    DETAILS = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    OCCURRENCES = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    FIRST_SEEN_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    LAST_SEEN_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    RESOLUTION = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: true),
                    RESOLVED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    RESOLVED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INCIDENTS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_INCIDENTS_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_INCIDENTS_CASE",
                schema: "WORKFLOW",
                table: "INCIDENTS",
                columns: new[] { "CASE_ID", "STATUS" });

            migrationBuilder.CreateIndex(
                name: "IX_INCIDENTS_OPEN",
                schema: "WORKFLOW",
                table: "INCIDENTS",
                columns: new[] { "STATUS", "LAST_SEEN_AT" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "INCIDENTS",
                schema: "WORKFLOW");

            migrationBuilder.DropColumn(
                name: "REMAINING_SECONDS",
                schema: "WORKFLOW",
                table: "TIMERS");

            migrationBuilder.DropColumn(
                name: "RESUME_STATUS",
                schema: "WORKFLOW",
                table: "TASKS");

            migrationBuilder.DropColumn(
                name: "LEASE_OWNER",
                schema: "WORKFLOW",
                table: "JOBS");

            migrationBuilder.DropColumn(
                name: "LEASE_TOKEN",
                schema: "WORKFLOW",
                table: "JOBS");

            migrationBuilder.DropColumn(
                name: "LEASE_UNTIL",
                schema: "WORKFLOW",
                table: "JOBS");

            migrationBuilder.DropColumn(
                name: "NEXT_ATTEMPT_AT",
                schema: "WORKFLOW",
                table: "JOBS");

            migrationBuilder.DropColumn(
                name: "PARKED",
                schema: "WORKFLOW",
                table: "JOBS");

            migrationBuilder.DropColumn(
                name: "RETRIES_LEFT",
                schema: "WORKFLOW",
                table: "JOBS");
        }
    }
}
