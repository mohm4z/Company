using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Integration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobRunErrorCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ERROR_CODE",
                schema: "INTEGRATION",
                table: "JOB_RUNS",
                type: "VARCHAR2(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ERROR_CODE",
                schema: "INTEGRATION",
                table: "JOB_RUNS");
        }
    }
}
