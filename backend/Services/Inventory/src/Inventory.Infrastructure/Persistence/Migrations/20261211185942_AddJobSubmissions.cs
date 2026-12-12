using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JOB_SUBMISSIONS",
                schema: "INVENTORY",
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

            migrationBuilder.CreateIndex(
                name: "IX_JOB_RUNS_OPERATION",
                schema: "INVENTORY",
                table: "JOB_RUNS",
                column: "OPERATION_ID");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_SUBMISSIONS_STATE",
                schema: "INVENTORY",
                table: "JOB_SUBMISSIONS",
                columns: new[] { "STATE", "CREATED_AT_UTC" });

            migrationBuilder.CreateIndex(
                name: "UX_JOB_SUBMISSIONS_KEY",
                schema: "INVENTORY",
                table: "JOB_SUBMISSIONS",
                columns: new[] { "CALLER", "ACTION", "REQUEST_KEY_HASH" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JOB_SUBMISSIONS",
                schema: "INVENTORY");

            migrationBuilder.DropIndex(
                name: "IX_JOB_RUNS_OPERATION",
                schema: "INVENTORY",
                table: "JOB_RUNS");
        }
    }
}
