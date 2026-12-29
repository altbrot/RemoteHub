using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RemoteHub.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhysicalRemoteButtons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Buttons",
                table: "Remotes",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Buttons",
                table: "Remotes");
        }
    }
}
