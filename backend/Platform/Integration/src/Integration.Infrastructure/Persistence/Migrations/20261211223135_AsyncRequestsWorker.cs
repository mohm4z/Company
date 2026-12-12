using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Integration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AsyncRequestsWorker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LAST_DETAIL",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "NVARCHAR2(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LAST_OUTCOME",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "NVARCHAR2(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LEASE_TOKEN",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ORDERED",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "REJECTION_CODE",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RESULT_JSON",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "CLOB",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ROUND_START_ATTEMPTS",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "SEQ",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                type: "NUMBER(19)",
                nullable: false)
                // An identity column takes no DEFAULT; existing rows get numbers when the column is added.
                .Annotation("Oracle:Identity", "START WITH 1 INCREMENT BY 1");

            migrationBuilder.CreateTable(
                name: "INT_ASYNC_REQUEST_ACTIONS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ACTION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    REQUEST_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    ACTION = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    FROM_STATE = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_ASYNC_REQUEST_ACTIONS", x => x.ACTION_ID);
                });

            migrationBuilder.CreateIndex(
                name: "UX_INT_ASYNC_SEQ",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                column: "SEQ",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_INT_ASYNC_REQUESTS_RESULT_JSON",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS",
                sql: "\"RESULT_JSON\" IS JSON");

            migrationBuilder.CreateIndex(
                name: "IX_INT_ASYNC_ACTIONS_REQUEST",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUEST_ACTIONS",
                column: "REQUEST_ID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "INT_ASYNC_REQUEST_ACTIONS",
                schema: "INTEGRATION");

            migrationBuilder.DropIndex(
                name: "UX_INT_ASYNC_SEQ",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_INT_ASYNC_REQUESTS_RESULT_JSON",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "LAST_DETAIL",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "LAST_OUTCOME",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "LEASE_TOKEN",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "ORDERED",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "REJECTION_CODE",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "RESULT_JSON",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "ROUND_START_ATTEMPTS",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");

            migrationBuilder.DropColumn(
                name: "SEQ",
                schema: "INTEGRATION",
                table: "INT_ASYNC_REQUESTS");
        }
    }
}
