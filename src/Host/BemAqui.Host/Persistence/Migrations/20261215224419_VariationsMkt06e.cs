using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VariationsMkt06e : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "has_grade",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "preview_shape",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "shape_checked_at",
                schema: "marketplaces",
                table: "listing_drafts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "listing_draft_variations",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selected = table.Column<bool>(type: "boolean", nullable: false),
                    choices = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempt_key = table.Column<Guid>(type: "uuid", nullable: true),
                    create_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    check_round = table.Column<int>(type: "integer", nullable: false),
                    search_first = table.Column<bool>(type: "boolean", nullable: false),
                    external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    preview_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    preview_quantity = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_draft_variations", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_draft_variations_listing_drafts_draft_id",
                        column: x => x.draft_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "variation_memory",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    grade_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    attribute_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_variation_memory", x => x.id);
                    table.ForeignKey(
                        name: "fk_variation_memory_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listing_draft_variations_product",
                schema: "marketplaces",
                table: "listing_draft_variations",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ux_listing_draft_variations_draft_product",
                schema: "marketplaces",
                table: "listing_draft_variations",
                columns: new[] { "draft_id", "product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_variation_memory_account_category_name",
                schema: "marketplaces",
                table: "variation_memory",
                columns: new[] { "account_id", "category_id", "grade_name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "listing_draft_variations",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "variation_memory",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "has_grade",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "preview_shape",
                schema: "marketplaces",
                table: "listing_drafts");

            migrationBuilder.DropColumn(
                name: "shape_checked_at",
                schema: "marketplaces",
                table: "listing_drafts");
        }
    }
}
