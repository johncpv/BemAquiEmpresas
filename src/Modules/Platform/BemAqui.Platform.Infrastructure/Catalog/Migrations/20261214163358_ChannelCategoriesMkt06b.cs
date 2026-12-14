using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class ChannelCategoriesMkt06b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channel_categories",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    site = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    parent_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    path = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    is_leaf = table.Column<bool>(type: "boolean", nullable: false),
                    listing_allowed = table.Column<bool>(type: "boolean", nullable: false),
                    catalog_only = table.Column<bool>(type: "boolean", nullable: false),
                    max_title_length = table.Column<int>(type: "integer", nullable: true),
                    max_pictures = table.Column<int>(type: "integer", nullable: true),
                    max_pictures_per_variation = table.Column<int>(type: "integer", nullable: true),
                    max_variations = table.Column<int>(type: "integer", nullable: true),
                    conditions = table.Column<string[]>(type: "text[]", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    migrated_to = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    attributes_truncated = table.Column<bool>(type: "boolean", nullable: false),
                    listed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    detail_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_categories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "channel_category_attributes",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attribute_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    value_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    units = table.Column<string[]>(type: "text[]", nullable: false),
                    max_length = table.Column<int>(type: "integer", nullable: true),
                    tags = table.Column<string[]>(type: "text[]", nullable: false),
                    value_ids = table.Column<string[]>(type: "text[]", nullable: false),
                    value_names = table.Column<string[]>(type: "text[]", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_category_attributes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "channel_category_requests",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    running_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_category_requests", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_categories_channel_parent_id",
                schema: "catalog",
                table: "channel_categories",
                columns: new[] { "channel", "parent_id" });

            migrationBuilder.CreateIndex(
                name: "ux_channel_categories_channel_category",
                schema: "catalog",
                table: "channel_categories",
                columns: new[] { "channel", "category_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_channel_category_attributes_key",
                schema: "catalog",
                table: "channel_category_attributes",
                columns: new[] { "channel", "category_id", "attribute_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_category_requests_channel_next_attempt_at",
                schema: "catalog",
                table: "channel_category_requests",
                columns: new[] { "channel", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_category_requests_tenant_id",
                schema: "catalog",
                table: "channel_category_requests",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ux_channel_category_requests_key",
                schema: "catalog",
                table: "channel_category_requests",
                columns: new[] { "channel", "category_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_categories",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "channel_category_attributes",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "channel_category_requests",
                schema: "catalog");
        }
    }
}
