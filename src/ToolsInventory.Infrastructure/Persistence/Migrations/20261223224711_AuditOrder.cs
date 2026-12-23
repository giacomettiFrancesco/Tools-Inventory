using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ToolsInventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entry_At",
                schema: "audit",
                table: "Entry");

            migrationBuilder.CreateIndex(
                name: "IX_Entry_At_Id",
                schema: "audit",
                table: "Entry",
                columns: new[] { "At", "Id" },
                descending: new bool[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entry_At_Id",
                schema: "audit",
                table: "Entry");

            migrationBuilder.CreateIndex(
                name: "IX_Entry_At",
                schema: "audit",
                table: "Entry",
                column: "At",
                descending: new bool[0]);
        }
    }
}
