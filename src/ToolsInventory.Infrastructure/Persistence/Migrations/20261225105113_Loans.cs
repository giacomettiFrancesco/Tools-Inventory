using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ToolsInventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Loans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "LoanReturn",
                schema: "app",
                table: "Instrument",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoanTo",
                schema: "app",
                table: "Instrument",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true,
                collation: "Latin1_General_100_CI_AS");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LoanReturn",
                schema: "app",
                table: "Instrument");

            migrationBuilder.DropColumn(
                name: "LoanTo",
                schema: "app",
                table: "Instrument");
        }
    }
}
