using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolshed.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClockOffsetTicks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "offset_milliseconds",
                table: "clock_state",
                newName: "offset_ticks");

            // Existing offsets were stored in milliseconds.
            migrationBuilder.Sql("UPDATE clock_state SET offset_ticks = offset_ticks * 10000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE clock_state SET offset_ticks = offset_ticks / 10000");

            migrationBuilder.RenameColumn(
                name: "offset_ticks",
                table: "clock_state",
                newName: "offset_milliseconds");
        }
    }
}
