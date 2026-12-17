using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingAdoptionMkt06i : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "adopted_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "adopted_by",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "adopted_from_listing_id",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "adoption_batches",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    one_listing = table.Column<bool>(type: "boolean", nullable: false),
                    listing_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    preview = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_adoption_batches", x => x.id);
                    table.ForeignKey(
                        name: "fk_adoption_batches_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_adoptions",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    auto_adopt = table.Column<bool>(type: "boolean", nullable: false),
                    skipped = table.Column<bool>(type: "boolean", nullable: false),
                    cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    queued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    content = table.Column<string>(type: "jsonb", nullable: true),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    adopted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    adopted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_adoptions", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_adoptions_adoption_batches_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "marketplaces",
                        principalTable: "adoption_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_listing_adoptions_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_listing_adoptions_listings_listing_id",
                        column: x => x.listing_id,
                        principalSchema: "marketplaces",
                        principalTable: "listings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_adoption_batches_account_state",
                schema: "marketplaces",
                table: "adoption_batches",
                columns: new[] { "account_id", "state", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_adoptions_account_listing",
                schema: "marketplaces",
                table: "listing_adoptions",
                columns: new[] { "account_id", "listing_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_adoptions_account_window",
                schema: "marketplaces",
                table: "listing_adoptions",
                columns: new[] { "account_id", "queued_at" },
                filter: "queued_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_adoptions_batch",
                schema: "marketplaces",
                table: "listing_adoptions",
                column: "batch_id",
                filter: "batch_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_listing_adoptions_listing_id",
                schema: "marketplaces",
                table: "listing_adoptions",
                column: "listing_id");

            migrationBuilder.CreateIndex(
                name: "ux_listing_adoptions_open",
                schema: "marketplaces",
                table: "listing_adoptions",
                columns: new[] { "account_id", "listing_id" },
                unique: true,
                filter: "state IN ('Waiting', 'Reading', 'Ready')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_adoptions",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "adoption_batches",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "adopted_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "adopted_by",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "adopted_from_listing_id",
                schema: "marketplaces",
                table: "listing_drafts");
        }
    }
}
