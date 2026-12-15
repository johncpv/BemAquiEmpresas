using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublishedPriceMkt00h : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "marketplaces",
                table: "stock_send_logs",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "stock");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_approved_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_approved_by",
                schema: "marketplaces",
                table: "published_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_approved_target",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_calculated_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "price_from_promotion",
                schema: "marketplaces",
                table: "published_states",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_held_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_held_cause",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_held_kind",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "price_list_version",
                schema: "marketplaces",
                table: "published_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_message",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_minimum",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_published",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_published_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_reject_code",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_rejected_at",
                schema: "marketplaces",
                table: "published_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_rejected_hash",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_skip_reason",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_status",
                schema: "marketplaces",
                table: "published_states",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_target",
                schema: "marketplaces",
                table: "published_states",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "price_drop_limit_percent",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 20);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_published_states_price_held",
                schema: "marketplaces",
                table: "published_states",
                column: "price_status",
                filter: "price_status = 'Held'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_published_states_price_held",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "marketplaces",
                table: "stock_send_logs");

            migrationBuilder.DropColumn(
                name: "price_approved_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_approved_by",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_approved_target",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_calculated_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_from_promotion",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_held_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_held_cause",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_held_kind",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_list_version",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_message",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_minimum",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_published",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_published_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_reject_code",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_rejected_at",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_rejected_hash",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_skip_reason",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_status",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_target",
                schema: "marketplaces",
                table: "published_states");

            migrationBuilder.DropColumn(
                name: "price_drop_limit_percent",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
