using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workflow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Administration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The texts with no length of their own become NCLOB in a migration of their own, LongTexts: it copies
            // data, so it is written to start again after a run that was cut, which these statements cannot.
            migrationBuilder.AddColumn<bool>(
                name: "BUSINESS_TIME",
                schema: "WORKFLOW",
                table: "TIMERS",
                type: "BOOLEAN",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "CALENDARS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    CODE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    TIME_ZONE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    WORK_WEEK = table.Column<string>(type: "NCLOB", nullable: false),
                    WORK_DAYS = table.Column<string>(type: "NCLOB", nullable: false),
                    UPDATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CALENDARS", x => new { x.OWNER, x.CODE });
                });

            migrationBuilder.CreateTable(
                name: "SETTINGS",
                schema: "WORKFLOW",
                columns: table => new
                {
                    OWNER = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SETTING_KEY = table.Column<string>(type: "NVARCHAR2(200)", maxLength: 200, nullable: false),
                    SCOPE = table.Column<string>(type: "NVARCHAR2(100)", maxLength: 100, nullable: false),
                    SETTING_VALUE = table.Column<string>(type: "NVARCHAR2(2000)", maxLength: 2000, nullable: false),
                    UPDATED_AT = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false),
                    UPDATED_BY = table.Column<Guid>(type: "RAW(16)", nullable: true),
                    ROW_VERSION = table.Column<long>(type: "NUMBER(19)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SETTINGS", x => new { x.OWNER, x.SETTING_KEY, x.SCOPE });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CALENDARS",
                schema: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "SETTINGS",
                schema: "WORKFLOW");

            migrationBuilder.DropColumn(
                name: "BUSINESS_TIME",
                schema: "WORKFLOW",
                table: "TIMERS");
        }
    }
}
