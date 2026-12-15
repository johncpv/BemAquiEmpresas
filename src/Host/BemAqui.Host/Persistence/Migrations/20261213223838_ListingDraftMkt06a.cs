using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingDraftMkt06a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "draft_id",
                schema: "marketplaces",
                table: "listings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "marketplaces",
                table: "listings",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "Imported");

            migrationBuilder.AddColumn<string>(
                name: "publish_profile",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "publish_profile_read_at",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "listing_drafts",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    listing_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    group_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    condition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    warranty_months = table.Column<int>(type: "integer", nullable: true),
                    manufacturing_days = table.Column<int>(type: "integer", nullable: true),
                    sku = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    description = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    publish_started = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    issues_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_drafts", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_drafts_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_draft_issues",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    message = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    action_label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_draft_issues", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_draft_issues_listing_drafts_draft_id",
                        column: x => x.draft_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_draft_issues_draft",
                schema: "marketplaces",
                table: "listing_draft_issues",
                column: "draft_id");

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_account",
                schema: "marketplaces",
                table: "listing_drafts",
                columns: new[] { "account_id", "is_deleted", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_item",
                schema: "marketplaces",
                table: "listing_drafts",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_product",
                schema: "marketplaces",
                table: "listing_drafts",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ux_listing_drafts_open",
                schema: "marketplaces",
                table: "listing_drafts",
                columns: new[] { "account_id", "product_id", "listing_type" },
                unique: true,
                filter: "NOT is_deleted AND status <> 'Closed'")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_draft_issues",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_drafts",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "draft_id",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "marketplaces",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "publish_profile",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "publish_profile_read_at",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
