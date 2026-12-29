using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MS.Microservice.Persistence.EFCore.Migrations.Activation
{
    /// <inheritdoc />
    public partial class AddLabTokenVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "TokenVersion",
                schema: "fz_platform_activation",
                table: "Users",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TokenVersion",
                schema: "fz_platform_activation",
                table: "Users");
        }
    }
}
