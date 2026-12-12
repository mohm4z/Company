using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowDeliveryState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "TRACE_PARENT", schema: "WORKFLOW", table: "CASES",
                type: "NVARCHAR2(128)", maxLength: 128, nullable: true);
            migrationBuilder.AddColumn<string>(name: "TRACE_PARENT", schema: "WORKFLOW", table: "HISTORY",
                type: "NVARCHAR2(128)", maxLength: 128, nullable: true);
            migrationBuilder.AddColumn<bool>(name: "SCOPE_RESOLVED", schema: "WORKFLOW", table: "TASK_CANDIDATES",
                type: "BOOLEAN", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<string>(name: "FINGERPRINT", schema: "WORKFLOW", table: "APPLIED_REQUESTS",
                type: "NVARCHAR2(64)", maxLength: 64, nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DEFERRED_FOR_CASE_ID",
                schema: "WORKFLOW",
                table: "KEPT_MESSAGES",
                type: "RAW(16)",
                nullable: true);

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

            migrationBuilder.AddColumn<long>(
                name: "STREAM_CHECKPOINT",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(19)",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "CASE_EVENT_SEQ",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(19)",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DEFERRED_FOR_CASE_ID",
                schema: "WORKFLOW",
                table: "KEPT_MESSAGES");

            migrationBuilder.DropColumn(name: "TRACE_PARENT", schema: "WORKFLOW", table: "CASES");
            migrationBuilder.DropColumn(name: "TRACE_PARENT", schema: "WORKFLOW", table: "HISTORY");
            migrationBuilder.DropColumn(name: "SCOPE_RESOLVED", schema: "WORKFLOW", table: "TASK_CANDIDATES");
            migrationBuilder.DropColumn(name: "FINGERPRINT", schema: "WORKFLOW", table: "APPLIED_REQUESTS");
            migrationBuilder.DropColumn(name: "CASE_EVENT_SEQ", schema: "WORKFLOW", table: "CASES");
            migrationBuilder.DropColumn(name: "STREAM_CHECKPOINT", schema: "WORKFLOW", table: "CASES");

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
