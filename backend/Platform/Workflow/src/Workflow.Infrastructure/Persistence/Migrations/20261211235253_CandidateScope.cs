using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CandidateScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_TASK_CANDIDATES",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES");

            migrationBuilder.DropIndex(
                name: "IX_TASK_CANDIDATES_VALUE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES");

            migrationBuilder.AddColumn<string>(
                name: "SCOPE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: false,
                // The rows written before the column: every membership of their group matched, and still does.
                defaultValue: "~");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TASK_CANDIDATES",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                columns: new[] { "TASK_ID", "KIND", "VALUE", "SCOPE" });

            migrationBuilder.CreateIndex(
                name: "IX_TASK_CANDIDATES_VALUE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                columns: new[] { "KIND", "VALUE", "SCOPE", "TASK_ID" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_TASK_CANDIDATES",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES");

            migrationBuilder.DropIndex(
                name: "IX_TASK_CANDIDATES_VALUE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES");

            migrationBuilder.DropColumn(
                name: "SCOPE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES");

            migrationBuilder.AddPrimaryKey(
                name: "PK_TASK_CANDIDATES",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                columns: new[] { "TASK_ID", "KIND", "VALUE" });

            migrationBuilder.CreateIndex(
                name: "IX_TASK_CANDIDATES_VALUE",
                schema: "WORKFLOW",
                table: "TASK_CANDIDATES",
                columns: new[] { "KIND", "VALUE", "TASK_ID" });
        }
    }
}
