using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingPublishMkt06d : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "create_sent_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "description_tried_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "follow_up_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderation_reason",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderation_remedy",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderation_section",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "preview_price",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "preview_quantity",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "preview_version",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "publish_attempt_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "publish_attempt_key",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "publish_note",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "publish_search_first",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "publish_started_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "published_by",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "published_content_hash",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_listing_drafts_follow_up",
                schema: "marketplaces",
                table: "listing_drafts",
                columns: new[] { "status", "updated_at" },
                filter: "NOT is_deleted AND status IN ('UnderReview', 'Checking', 'Publishing')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_listing_drafts_follow_up",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "create_sent_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "description_tried_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "follow_up_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "moderation_reason",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "moderation_remedy",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "moderation_section",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "preview_price",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "preview_quantity",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "preview_version",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "publish_attempt_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "publish_attempt_key",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "publish_note",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "publish_search_first",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "publish_started_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "published_by",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "published_content_hash",
                schema: "marketplaces",
                table: "listing_drafts");
        }
    }
}
