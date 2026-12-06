using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesLinksMkt00e2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "listing_links",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    units_per_sale = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    batch_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    previous_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    previous_product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    previous_units_per_sale = table.Column<int>(type: "integer", nullable: true),
                    previous_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    previous_confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    previous_confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_links", x => x.id);
                    table.CheckConstraint("ck_listing_links_units_per_sale", "units_per_sale >= 1");
                    table.ForeignKey(
                        name: "fk_listing_links_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_listing_links_listing_variations_variation_id",
                        column: x => x.variation_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_variations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_listing_links_listings_listing_id",
                        column: x => x.listing_id,
                        principalSchema: "marketplaces",
                        principalTable: "listings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_link_issues",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_link_issues", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_link_issues_listing_links_link_id",
                        column: x => x.link_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_listing_link_issues_open",
                schema: "marketplaces",
                table: "listing_link_issues",
                columns: new[] { "link_id", "kind" },
                unique: true,
                filter: "resolved_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_links_account_status",
                schema: "marketplaces",
                table: "listing_links",
                columns: new[] { "account_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_links_batch",
                schema: "marketplaces",
                table: "listing_links",
                columns: new[] { "account_id", "batch_id" },
                filter: "batch_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_links_product",
                schema: "marketplaces",
                table: "listing_links",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_listing_links_variation_id",
                schema: "marketplaces",
                table: "listing_links",
                column: "variation_id");

            migrationBuilder.CreateIndex(
                name: "ux_listing_links_target",
                schema: "marketplaces",
                table: "listing_links",
                columns: new[] { "listing_id", "variation_id" },
                unique: true,
                filter: "NOT is_deleted")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_link_issues",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_links",
                schema: "marketplaces");
        }
    }
}
