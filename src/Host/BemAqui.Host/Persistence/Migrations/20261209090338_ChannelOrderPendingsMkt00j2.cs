using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelOrderPendingsMkt00j2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "buyer_address_city",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_complement",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_district",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_ibge",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_number",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_state",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_street",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_address_zip",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "buyer_differs_from_registry",
                schema: "marketplaces",
                table: "channel_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "buyer_document",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(14)",
                maxLength: 14,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_name",
                schema: "marketplaces",
                table: "channel_orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "generic_product_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "generic_product_by",
                schema: "marketplaces",
                table: "channel_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "mirror_reserved_at",
                schema: "marketplaces",
                table: "channel_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "done_at",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "done_by",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reopened_at",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "seen_at",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "seen_by",
                schema: "marketplaces",
                table: "channel_order_pendings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "marketplaces",
                table: "channel_order_members",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_generic",
                schema: "marketplaces",
                table: "channel_order_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "channel_order_shortages",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requested = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    reserved = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_order_shortages", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_order_shortages_channel_orders_channel_order_id",
                        column: x => x.channel_order_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "order_settings",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    generic_product_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    generic_product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deadline_warning_hours = table.Column<int>(type: "integer", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_order_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_channel_order_shortages_item",
                schema: "marketplaces",
                table: "channel_order_shortages",
                columns: new[] { "channel_order_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_order_settings_key",
                schema: "marketplaces",
                table: "order_settings",
                column: "key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_order_shortages",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "order_settings",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "buyer_address_city",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_complement",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_district",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_ibge",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_number",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_state",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_street",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_address_zip",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_differs_from_registry",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_document",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "buyer_name",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "generic_product_at",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "generic_product_by",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "mirror_reserved_at",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "done_at",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "done_by",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "reopened_at",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "resolved_by",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "seen_at",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "seen_by",
                schema: "marketplaces",
                table: "channel_order_pendings");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "marketplaces",
                table: "channel_order_members");

            migrationBuilder.DropColumn(
                name: "is_generic",
                schema: "marketplaces",
                table: "channel_order_lines");
        }
    }
}
