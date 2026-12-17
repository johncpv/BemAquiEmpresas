using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingEditMkt06f : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "changed_in_channel_at",
                schema: "marketplaces",
                table: "listings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "channel_content_hash",
                schema: "marketplaces",
                table: "listings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "paused_by_user",
                schema: "marketplaces",
                table: "listings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "requested_status",
                schema: "marketplaces",
                table: "listings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status_note",
                schema: "marketplaces",
                table: "listings",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "status_requested_at",
                schema: "marketplaces",
                table: "listings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                schema: "marketplaces",
                table: "listings",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<string>(
                name: "changed_fields",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "channel_update_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "channel_update_error",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "channel_update_fingerprint",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "channel_updated_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "pictures_from_channel",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "product_changed_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "listing_status_requests",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    listing_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_status_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_status_requests_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_status_requests_account_state",
                schema: "marketplaces",
                table: "listing_status_requests",
                columns: new[] { "account_id", "state", "requested_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_status_requests",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "changed_in_channel_at",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "channel_content_hash",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "paused_by_user",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "requested_status",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "status_note",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "status_requested_at",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "xmin",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "changed_fields",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "channel_update_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "channel_update_error",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "channel_update_fingerprint",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "channel_updated_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "pictures_from_channel",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "product_changed_at",
                schema: "marketplaces",
                table: "listing_drafts");
        }
    }
}
