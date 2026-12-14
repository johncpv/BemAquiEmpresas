using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingSpecsMkt06b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "category_memory",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    erp_category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_category_memory", x => x.id);
                    table.ForeignKey(
                        name: "fk_category_memory_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "listing_draft_attributes",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    value_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    value = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_draft_attributes", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_draft_attributes_listing_drafts_draft_id",
                        column: x => x.draft_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "listing_draft_channel_reads",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    input_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    data = table.Column<string>(type: "character varying(60000)", maxLength: 60000, nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listing_draft_channel_reads", x => x.id);
                    table.ForeignKey(
                        name: "fk_listing_draft_channel_reads_listing_drafts_draft_id",
                        column: x => x.draft_id,
                        principalSchema: "marketplaces",
                        principalTable: "listing_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_category_memory_account_category",
                schema: "marketplaces",
                table: "category_memory",
                columns: new[] { "account_id", "erp_category_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_listing_draft_attributes_draft_attribute",
                schema: "marketplaces",
                table: "listing_draft_attributes",
                columns: new[] { "draft_id", "attribute_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_listing_draft_channel_reads_draft_kind",
                schema: "marketplaces",
                table: "listing_draft_channel_reads",
                columns: new[] { "draft_id", "kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "category_memory",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_draft_attributes",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "listing_draft_channel_reads",
                schema: "marketplaces");
        }
    }
}
