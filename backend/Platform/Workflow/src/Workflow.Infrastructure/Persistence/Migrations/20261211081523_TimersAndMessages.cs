using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TimersAndMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "APPLIED_REQUESTS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    REQUEST_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    APPLIED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_APPLIED_REQUESTS", x => x.REQUEST_KEY);
                });

            migrationBuilder.CreateTable(
                name: "KEPT_MESSAGES",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    MESSAGE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    NAME = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    DEFINITION_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    BUSINESS_KEY = table.Column<string>(type: "NVARCHAR2(128)", maxLength: 128, nullable: true),
                    PAYLOAD = table.Column<string>(type: "NVARCHAR2(2000)", nullable: false),
                    RECEIVED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    EXPIRES_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KEPT_MESSAGES", x => x.ID);
                    table.ForeignKey(
                        name: "FK_KEPT_MESSAGES_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TIMERS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    CASE_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    TASK_ID = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    KIND = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    REF = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    STEP_VISIT = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    DUE_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    STATUS = table.Column<string>(type: "NVARCHAR2(30)", maxLength: 30, nullable: false),
                    ATTEMPTS = table.Column<int>(type: "NUMBER(10)", nullable: false),
                    LAST_ERROR = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: true),
                    LEASE_OWNER = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: true),
                    LEASE_UNTIL = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: true),
                    CREATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TIMERS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_TIMERS_CASE",
                        column: x => x.CASE_ID,
                        principalSchema: "WORKFLOW",
                        principalTable: "CASES",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KEPT_MESSAGES_CASE",
                schema: "WORKFLOW",
                table: "KEPT_MESSAGES",
                column: "CASE_ID");

            migrationBuilder.CreateIndex(
                name: "IX_KEPT_MESSAGES_EXPIRES",
                schema: "WORKFLOW",
                table: "KEPT_MESSAGES",
                column: "EXPIRES_AT");

            migrationBuilder.CreateIndex(
                name: "IX_KEPT_MESSAGES_KEY",
                schema: "WORKFLOW",
                table: "KEPT_MESSAGES",
                columns: new[] { "DEFINITION_KEY", "SCOPE", "BUSINESS_KEY" });

            migrationBuilder.CreateIndex(
                name: "IX_TIMERS_CASE",
                schema: "WORKFLOW",
                table: "TIMERS",
                column: "CASE_ID");

            migrationBuilder.CreateIndex(
                name: "IX_TIMERS_DUE",
                schema: "WORKFLOW",
                table: "TIMERS",
                columns: new[] { "STATUS", "DUE_AT" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "APPLIED_REQUESTS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "KEPT_MESSAGES",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "TIMERS",
                schema: "WORKFLOW");
        }
    }
}
