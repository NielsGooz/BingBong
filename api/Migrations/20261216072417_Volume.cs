using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BingBong.Api.Migrations
{
    /// <inheritdoc />
    public partial class Volume : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Music (1) used to include the volume (64), so nobody loses it.
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions | 64 WHERE Permissions & 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Users SET Permissions = Permissions & ~64");
        }
    }
}
