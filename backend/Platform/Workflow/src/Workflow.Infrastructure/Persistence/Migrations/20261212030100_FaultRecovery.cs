using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FaultRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "INACTIVE_SINCE",
                schema: "WORKFLOW",
                table: "PEOPLE",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PARKED_FACT_JSON",
                schema: "WORKFLOW",
                table: "INCIDENTS",
                type: "NCLOB",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TRIGGER_KIND",
                schema: "WORKFLOW",
                table: "INCIDENTS",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "INACTIVE_SINCE",
                schema: "WORKFLOW",
                table: "PEOPLE");

            migrationBuilder.DropColumn(
                name: "PARKED_FACT_JSON",
                schema: "WORKFLOW",
                table: "INCIDENTS");

            migrationBuilder.DropColumn(
                name: "TRIGGER_KIND",
                schema: "WORKFLOW",
                table: "INCIDENTS");
        }
    }
}
