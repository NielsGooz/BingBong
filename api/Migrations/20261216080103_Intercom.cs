using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BingBong.Api.Migrations
{
    /// <inheritdoc />
    public partial class Intercom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nobody could talk to everyone before. User managers (8) can, and they decide who else may.
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions | 128 WHERE Permissions & 8");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions & ~128");
        }
    }
}
