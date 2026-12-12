using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerTaxNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TAX_NUMBER",
                schema: "SALES",
                table: "CUSTOMERS",
                type: "NVARCHAR2(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TAX_NUMBER_STATUS",
                schema: "SALES",
                table: "CUSTOMERS",
                type: "NVARCHAR2(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TAX_NUMBER_VERIFIED_AT_UTC",
                schema: "SALES",
                table: "CUSTOMERS",
                type: "TIMESTAMP(7)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VERIFIED_LEGAL_NAME",
                schema: "SALES",
                table: "CUSTOMERS",
                type: "NVARCHAR2(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CUSTOMERS_TAX_NUMBER",
                schema: "SALES",
                table: "CUSTOMERS",
                column: "TAX_NUMBER");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CUSTOMERS_TAX_NUMBER",
                schema: "SALES",
                table: "CUSTOMERS");

            migrationBuilder.DropColumn(
                name: "TAX_NUMBER",
                schema: "SALES",
                table: "CUSTOMERS");

            migrationBuilder.DropColumn(
                name: "TAX_NUMBER_STATUS",
                schema: "SALES",
                table: "CUSTOMERS");

            migrationBuilder.DropColumn(
                name: "TAX_NUMBER_VERIFIED_AT_UTC",
                schema: "SALES",
                table: "CUSTOMERS");

            migrationBuilder.DropColumn(
                name: "VERIFIED_LEGAL_NAME",
                schema: "SALES",
                table: "CUSTOMERS");
        }
    }
}
