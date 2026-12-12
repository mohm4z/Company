using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DirectoryAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AWAY_FROM",
                schema: "WORKFLOW",
                table: "PEOPLE",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AWAY_UNTIL",
                schema: "WORKFLOW",
                table: "PEOPLE",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DEPUTY",
                schema: "WORKFLOW",
                table: "PEOPLE",
                type: "RAW(16)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AWAY_FROM",
                schema: "WORKFLOW",
                table: "PEOPLE");

            migrationBuilder.DropColumn(
                name: "AWAY_UNTIL",
                schema: "WORKFLOW",
                table: "PEOPLE");

            migrationBuilder.DropColumn(
                name: "DEPUTY",
                schema: "WORKFLOW",
                table: "PEOPLE");
        }
    }
}
