using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ToolsInventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditAuthor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Entry_ActorName_At_Id",
                schema: "audit",
                table: "Entry",
                columns: new[] { "ActorName", "At", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entry_ActorName_At_Id",
                schema: "audit",
                table: "Entry");
        }
    }
}
