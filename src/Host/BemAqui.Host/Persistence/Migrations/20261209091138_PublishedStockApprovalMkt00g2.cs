using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublishedStockApprovalMkt00g2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "stock_approved_target",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                schema: "marketplaces",
                table: "published_states",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "stock_approved_target",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "xmin",
                schema: "marketplaces",
                table: "published_states");
        }
    }
}
