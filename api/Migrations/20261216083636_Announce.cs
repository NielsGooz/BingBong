using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BingBong.Api.Migrations
{
    /// <inheritdoc />
    public partial class Announce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // New permission. User managers (8) get it, and they decide who else may.
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions | 256 WHERE Permissions & 8");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions & ~256");
        }
    }
}
