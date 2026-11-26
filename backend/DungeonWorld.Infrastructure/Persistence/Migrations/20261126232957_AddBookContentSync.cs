using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DungeonWorld.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookContentSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "Books",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceFile",
                table: "Books",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Books_SourceFile",
                table: "Books",
                column: "SourceFile");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Books_SourceFile",
                table: "Books");

            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "Books");

            migrationBuilder.DropColumn(
                name: "SourceFile",
                table: "Books");
        }
    }
}
