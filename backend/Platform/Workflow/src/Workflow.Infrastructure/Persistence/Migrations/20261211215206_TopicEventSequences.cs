using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TopicEventSequences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "JOB_EVENT_SEQ",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(19)",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TASK_EVENT_SEQ",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(19)",
                nullable: false,
                defaultValue: 0L);

            // A case that is already running goes on from the number it had on the one counter, on every topic:
            // its readers see one gap at most, and never a number at or below their mark.
            migrationBuilder.Sql("UPDATE \"WORKFLOW\".\"CASES\" SET \"TASK_EVENT_SEQ\" = \"EVENT_SEQ\", \"JOB_EVENT_SEQ\" = \"EVENT_SEQ\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "JOB_EVENT_SEQ",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "TASK_EVENT_SEQ",
                schema: "WORKFLOW",
                table: "CASES");
        }
    }
}
