using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KhanLogistics.Migrations
{
    public partial class AddAdvanceToDispatch : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Advance",
                table: "TblDispatches",
                type: "float",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Advance",
                table: "TblDispatches");
        }
    }
}
