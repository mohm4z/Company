using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Integration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InboundWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CAPABILITY_ID",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES",
                type: "NVARCHAR2(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LAST_DETAIL",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES",
                type: "NVARCHAR2(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UPDATED_AT_UTC",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES",
                type: "TIMESTAMP(7)",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateTable(
                name: "INT_INBOUND_MESSAGE_ACTIONS",
                schema: "INTEGRATION",
                columns: table => new
                {
                    ACTION_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    RECEIPT_ID = table.Column<Guid>(type: "RAW(16)", nullable: false),
                    ACTION = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    FROM_STATE = table.Column<string>(type: "NVARCHAR2(20)", maxLength: 20, nullable: false),
                    AT_UTC = table.Column<DateTime>(type: "TIMESTAMP(7)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INT_INBOUND_MESSAGE_ACTIONS", x => x.ACTION_ID);
                });

            migrationBuilder.CreateIndex(
                name: "IX_INT_INBOUND_ACTIONS_RECEIPT",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGE_ACTIONS",
                column: "RECEIPT_ID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "INT_INBOUND_MESSAGE_ACTIONS",
                schema: "INTEGRATION");

            migrationBuilder.DropColumn(
                name: "CAPABILITY_ID",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES");

            migrationBuilder.DropColumn(
                name: "LAST_DETAIL",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES");

            migrationBuilder.DropColumn(
                name: "UPDATED_AT_UTC",
                schema: "INTEGRATION",
                table: "INT_INBOUND_MESSAGES");
        }
    }
}
