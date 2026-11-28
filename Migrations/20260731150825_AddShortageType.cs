using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KhanLogistics.Migrations
{
    public partial class AddShortageType : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ShortageType",
                table: "TblDispatches",
                type: "nvarchar(max)",
                nullable: true);

        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ShortageType",
                table: "TblDispatches");

        }
    }
}
