using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ImportChannelOrdersMkt00j1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "parties",
                table: "parties",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin_channel",
                schema: "parties",
                table: "parties",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin_external_id",
                schema: "parties",
                table: "parties",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_orders",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    fulfillment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    buyer_external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    buyer_nickname = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    buyer_anonymized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    order_discount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    buyer_party_id = table.Column<Guid>(type: "uuid", nullable: true),
                    items_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    shipping_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    ordered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ship_by = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cart_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sales_order_paid = table.Column<bool>(type: "boolean", nullable: false),
                    import_state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    raw_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    first_fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_orders", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_orders_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_order_lines",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    listing_external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    variation_external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    line_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    units_per_sale = table.Column<int>(type: "integer", nullable: true),
                    list_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    minimum_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_order_lines_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "channel_order_members",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_members", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_order_members_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_order_pendings",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    detail = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_pendings", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_order_pendings_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_shipments",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ship_by = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_shipments", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_shipments_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_parties_origin_channel_external",
                schema: "parties",
                table: "parties",
                columns: new[] { "origin_channel", "origin_external_id" },
                unique: true,
                filter: "origin_channel IS NOT NULL AND origin_external_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_lines_number",
                schema: "marketplaces",
                table: "channel_order_lines",
                columns: new[] { "channel_order_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_members_external",
                schema: "marketplaces",
                table: "channel_order_members",
                columns: new[] { "channel_order_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_pendings_open",
                schema: "marketplaces",
                table: "channel_order_pendings",
                columns: new[] { "channel_order_id", "kind" },
                unique: true,
                filter: "resolved_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_account_state",
                schema: "marketplaces",
                table: "channel_orders",
                columns: new[] { "account_id", "import_state", "ordered_at" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_buyer_party",
                schema: "marketplaces",
                table: "channel_orders",
                column: "buyer_party_id",
                filter: "buyer_party_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_orders_sales_order",
                schema: "marketplaces",
                table: "channel_orders",
                column: "sales_order_id",
                filter: "sales_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_channel_orders_account_external",
                schema: "marketplaces",
                table: "channel_orders",
                columns: new[] { "account_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_shipments_order",
                schema: "marketplaces",
                table: "channel_shipments",
                column: "channel_order_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_order_lines",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_order_members",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_order_pendings",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_shipments",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "channel_orders",
                schema: "marketplaces");

            migrationBuilder.DropIndex(
                name: "ux_parties_origin_channel_external",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "origin_channel",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "origin_external_id",
                schema: "parties",
                table: "parties");
        }
    }
}
