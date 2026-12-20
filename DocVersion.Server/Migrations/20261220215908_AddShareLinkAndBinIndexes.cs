using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DocVersion.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddShareLinkAndBinIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "ShareLinks",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "ShareLinks",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "BinItems",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLinks_CreatedAt",
                table: "ShareLinks",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ShareLinks_Token",
                table: "ShareLinks",
                column: "Token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShareLinks_Username",
                table: "ShareLinks",
                column: "Username");

            migrationBuilder.CreateIndex(
                name: "IX_BinItems_ExpiresAt",
                table: "BinItems",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_BinItems_Username",
                table: "BinItems",
                column: "Username");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShareLinks_CreatedAt",
                table: "ShareLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShareLinks_Token",
                table: "ShareLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShareLinks_Username",
                table: "ShareLinks");

            migrationBuilder.DropIndex(
                name: "IX_BinItems_ExpiresAt",
                table: "BinItems");

            migrationBuilder.DropIndex(
                name: "IX_BinItems_Username",
                table: "BinItems");

            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "ShareLinks",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AlterColumn<string>(
                name: "Token",
                table: "ShareLinks",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "BinItems",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");
        }
    }
}
