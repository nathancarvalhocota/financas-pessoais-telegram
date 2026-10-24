using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceBot.Infrastructure.Migrations
{
    public partial class AddGlobalModelSelection : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "model_selection",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_model_selection", x => x.id);
                    table.CheckConstraint("CK_model_selection_global", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "model_selection",
                columns: new[] { "id", "model" },
                values: new object[] { 1, "gemini-3.8-flash" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "model_selection");
        }
    }
}
