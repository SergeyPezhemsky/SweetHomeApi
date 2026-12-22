using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistance.Migrations
{
    /// <inheritdoc />
    public partial class AddFinanceTagsAndTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "PurchasedTime",
                table: "FinanceReceipts",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "Tags",
                table: "FinanceReceipts",
                type: "text[]",
                nullable: false,
                defaultValueSql: "ARRAY[]::text[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PurchasedTime",
                table: "FinanceReceipts");

            migrationBuilder.DropColumn(
                name: "Tags",
                table: "FinanceReceipts");
        }
    }
}
