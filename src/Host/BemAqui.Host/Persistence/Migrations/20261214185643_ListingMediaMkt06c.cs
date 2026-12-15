using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingMediaMkt06c : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "description_error",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "description_own",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "description_sent_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "pictures_chosen",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "pictures_review",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "channel_pictures",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_pictures", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_pictures_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_draft_pictures",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_draft_pictures", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_draft_pictures_listing_drafts_draft_id",
                        column: x => x.draft_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_channel_pictures_account_sha256",
                schema: "marketplaces",
                table: "channel_pictures",
                columns: new[] { "account_id", "sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_listing_draft_pictures_draft_attachment",
                schema: "marketplaces",
                table: "listing_draft_pictures",
                columns: new[] { "draft_id", "attachment_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_pictures",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_draft_pictures",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "description_error",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "description_own",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "description_sent_at",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "pictures_chosen",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "pictures_review",
                schema: "marketplaces",
                table: "listing_drafts");
        }
    }
}
