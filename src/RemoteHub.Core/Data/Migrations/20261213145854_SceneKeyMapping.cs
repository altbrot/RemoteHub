using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RemoteHub.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SceneKeyMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Keys",
                table: "Scenes",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Keys",
                table: "Scenes");
        }
    }
}
