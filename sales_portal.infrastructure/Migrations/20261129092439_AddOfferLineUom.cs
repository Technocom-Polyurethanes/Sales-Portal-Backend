using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace sales_portal.infrastructure.Migrations
{
    /// <summary>
    /// Adds a per-line UOM; existing lines keep kg and the rate column keeps its name.
    /// </summary>
    public partial class AddOfferLineUom : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");

            migrationBuilder.AddColumn<string>(
                name: "uom",
                table: "offer_lines",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "kg");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offer_lines_uom",
                table: "offer_lines",
                sql: "uom IN ('kg', 'ton', 'unit')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offer_lines_uom",
                table: "offer_lines");

            migrationBuilder.DropColumn(
                name: "uom",
                table: "offer_lines");
        }
    }
}
