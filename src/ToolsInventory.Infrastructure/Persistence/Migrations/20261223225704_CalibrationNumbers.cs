using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ToolsInventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CalibrationNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CalibrationNumber",
                schema: "app",
                columns: table => new
                {
                    Number = table.Column<int>(type: "int", nullable: false),
                    PersonSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    InstrumentId = table.Column<int>(type: "int", nullable: false),
                    ReservedUntil = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalibrationNumber", x => x.Number);
                    table.ForeignKey(
                        name: "FK_CalibrationNumber_Instrument_InstrumentId",
                        column: x => x.InstrumentId,
                        principalSchema: "app",
                        principalTable: "Instrument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalibrationNumber_InstrumentId",
                schema: "app",
                table: "CalibrationNumber",
                column: "InstrumentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CalibrationNumber",
                schema: "app");
        }
    }
}
