using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CaseTrees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ARRIVALS",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NVARCHAR2(2000)",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "BRANCH_CODE",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DEPTH",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "DETACHED",
                schema: "WORKFLOW",
                table: "CASES",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "JOIN_ARRIVED",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "JOIN_EXPECTED",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "PARENT_CASE_ID",
                schema: "WORKFLOW",
                table: "CASES",
                type: "RAW(16)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PARENT_STEP",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PARENT_STEP_VISIT",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NUMBER(10)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "ROOT_CASE_ID",
                schema: "WORKFLOW",
                table: "CASES",
                type: "RAW(16)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "TREE_KEY",
                schema: "WORKFLOW",
                table: "CASES",
                type: "NVARCHAR2(450)",
                maxLength: 450,
                nullable: true);

            // The cases that already exist are roots: each is the first case of its own tree.
            migrationBuilder.Sql("UPDATE \"WORKFLOW\".\"CASES\" SET \"ROOT_CASE_ID\" = \"ID\"");

            migrationBuilder.CreateIndex(
                name: "IX_CASES_ROOT",
                schema: "WORKFLOW",
                table: "CASES",
                column: "ROOT_CASE_ID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CASES_ROOT",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "ARRIVALS",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "BRANCH_CODE",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "DEPTH",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "DETACHED",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "JOIN_ARRIVED",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "JOIN_EXPECTED",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "PARENT_CASE_ID",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "PARENT_STEP",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "PARENT_STEP_VISIT",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "ROOT_CASE_ID",
                schema: "WORKFLOW",
                table: "CASES");

            migrationBuilder.DropColumn(
                name: "TREE_KEY",
                schema: "WORKFLOW",
                table: "CASES");
        }
    }
}
