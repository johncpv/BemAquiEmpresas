using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingBatchMkt06g : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "batch_id",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "category_suggested",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_publish_at",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "publish_digest_on",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "publish_per_day_max",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 200);

            migrationBuilder.AddColumn<int>(
                name: "publish_per_send_max",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 50);

            migrationBuilder.CreateTable(
                name: "listing_batches",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    filters = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    listing_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    product_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created = table.Column<int>(type: "integer", nullable: false),
                    skipped = table.Column<string>(type: "character varying(40000)", maxLength: 40000, nullable: true),
                    processed = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    filled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_batches", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_batches_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_batch_sends",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    preview = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    preview_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    sent = table.Column<int>(type: "integer", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_batch_sends", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_batch_sends_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_listing_batch_sends_listing_batches_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_batch",
                schema: "marketplaces",
                table: "listing_drafts",
                column: "batch_id",
                filter: "batch_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_publish_window",
                schema: "marketplaces",
                table: "listing_drafts",
                columns: new[] { "account_id", "publish_attempt_at" },
                filter: "publish_attempt_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_batch_sends_account_state",
                schema: "marketplaces",
                table: "listing_batch_sends",
                columns: new[] { "account_id", "state", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_batch_sends_batch",
                schema: "marketplaces",
                table: "listing_batch_sends",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_listing_batches_account",
                schema: "marketplaces",
                table: "listing_batches",
                columns: new[] { "account_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_listing_drafts_listing_batches_batch_id",
                schema: "marketplaces",
                table: "listing_drafts",
                column: "batch_id",
                principalSchema: "marketplaces",
                principalTable: "listing_batches",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_listing_drafts_listing_batches_batch_id",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropTable(
                name: "listing_batch_sends",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_batches",
                schema: "marketplaces");

            migrationBuilder.DropIndex(
                name: "ix_listing_drafts_batch",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropIndex(
                name: "ix_listing_drafts_publish_window",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "batch_id",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "category_suggested",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "last_publish_at",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "publish_digest_on",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "publish_per_day_max",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "publish_per_send_max",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
