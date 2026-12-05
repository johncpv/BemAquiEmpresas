using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00e1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "listings",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    seller_sku = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    barcode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    fulfillment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_catalog = table.Column<bool>(type: "boolean", nullable: false),
                    has_variations = table.Column<bool>(type: "boolean", nullable: false),
                    channel_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    channel_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    permalink = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    connector_data = table.Column<string>(type: "jsonb", nullable: true),
                    raw_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    is_new = table.Column<bool>(type: "boolean", nullable: false),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listings", x => x.id);
                    table.ForeignKey(
                        name: "fk_listings_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_variations",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    seller_sku = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    barcode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    attributes = table.Column<string>(type: "jsonb", nullable: false),
                    channel_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    channel_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    connector_data = table.Column<string>(type: "jsonb", nullable: true),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_variations", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_variations_listings_listing_id",
                        column: x => x.listing_id,
                        principalSchema: "marketplaces",
                        principalTable: "listings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_listing_variations_listing_external",
                schema: "marketplaces",
                table: "listing_variations",
                columns: new[] { "listing_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_listings_account_list",
                schema: "marketplaces",
                table: "listings",
                columns: new[] { "account_id", "removed_at", "title" });

            migrationBuilder.CreateIndex(
                name: "ix_listings_account_sku",
                schema: "marketplaces",
                table: "listings",
                columns: new[] { "account_id", "seller_sku" });

            migrationBuilder.CreateIndex(
                name: "ux_listings_account_external",
                schema: "marketplaces",
                table: "listings",
                columns: new[] { "account_id", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_variations",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listings",
                schema: "marketplaces");
        }
    }
}
