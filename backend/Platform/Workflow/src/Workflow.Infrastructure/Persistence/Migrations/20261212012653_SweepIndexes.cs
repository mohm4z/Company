using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SweepIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_INCIDENTS_RESOLVED",
                schema: "WORKFLOW",
                table: "INCIDENTS",
                column: "RESOLVED_AT");

            migrationBuilder.CreateIndex(
                name: "IX_INBOX_MESSAGES_HANDLED",
                schema: "WORKFLOW",
                table: "INBOX_MESSAGES",
                column: "HANDLED_AT_UTC");

            migrationBuilder.CreateIndex(
                name: "IX_CASES_CLOSED",
                schema: "WORKFLOW",
                table: "CASES",
                column: "CLOSED_AT");

            migrationBuilder.CreateIndex(
                name: "IX_APPLIED_REQUESTS_APPLIED",
                schema: "WORKFLOW",
                table: "APPLIED_REQUESTS",
                column: "APPLIED_AT");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_INCIDENTS_RESOLVED",
                schema: "WORKFLOW",
                table: "INCIDENTS");

            migrationBuilder.DropIndex(
                name: "IX_INBOX_MESSAGES_HANDLED",
                schema: "WORKFLOW",
                table: "INBOX_MESSAGES");

            migrationBuilder.DropIndex(
                name: "IX_CASES_CLOSED",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropIndex(
                name: "IX_APPLIED_REQUESTS_APPLIED",
                schema: "WORKFLOW",
                table: "APPLIED_REQUESTS");
        }
    }
}
