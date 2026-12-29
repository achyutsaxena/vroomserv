using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vroomserv.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedLibraries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "WaitingForHelper",
                table: "Events",
                newName: "WaitingForFiles");

            migrationBuilder.AddColumn<int>(
                name: "UserId",
                table: "HelperPairings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // The one helper of earlier versions was the admin's. Should there be several, the newest stays.
            migrationBuilder.Sql("""
                DELETE FROM HelperPairings WHERE Id <> (SELECT MAX(Id) FROM HelperPairings);
                UPDATE HelperPairings SET UserId = COALESCE((SELECT Id FROM Users WHERE Role = 0 ORDER BY Id LIMIT 1), 0);
                DELETE FROM HelperPairings WHERE UserId = 0;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_HelperPairings_UserId",
                table: "HelperPairings",
                column: "UserId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_HelperPairings_Users_UserId",
                table: "HelperPairings",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HelperPairings_Users_UserId",
                table: "HelperPairings");

            migrationBuilder.DropIndex(
                name: "IX_HelperPairings_UserId",
                table: "HelperPairings");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "HelperPairings");

            migrationBuilder.RenameColumn(
                name: "WaitingForFiles",
                table: "Events",
                newName: "WaitingForHelper");
        }
    }
}
