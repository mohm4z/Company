using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PeopleWork : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DELEGATED_BY",
                schema: "WORKFLOW",
                table: "TASKS",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "INPUTS",
                schema: "WORKFLOW",
                table: "TASKS",
                type: "NVARCHAR2(2000)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PARTICIPANTS",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NVARCHAR2(2000)",
                nullable: false,
                defaultValue: "{}");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DELEGATED_BY",
                schema: "WORKFLOW",
                table: "TASKS");

            migrationBuilder.DropColumn(
                name: "INPUTS",
                schema: "WORKFLOW",
                table: "TASKS");

            migrationBuilder.DropColumn(
                name: "PARTICIPANTS",
                schema: "WORKFLOW",
                table: "CASES");
        }
    }
}
