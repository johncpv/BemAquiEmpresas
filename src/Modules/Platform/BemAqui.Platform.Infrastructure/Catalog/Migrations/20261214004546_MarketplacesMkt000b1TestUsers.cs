using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt000b1TestUsers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "owner_seller_id",
                schema: "catalog",
                table: "marketplace_apps",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "marketplace_test_users",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_user_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    nickname = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    owner_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    start_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    removed_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_test_users", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_test_users_channel_owner_id",
                schema: "catalog",
                table: "marketplace_test_users",
                columns: new[] { "channel", "owner_id" });

            migrationBuilder.CreateIndex(
                name: "ux_marketplace_test_users_channel_user",
                schema: "catalog",
                table: "marketplace_test_users",
                columns: new[] { "channel", "external_user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_marketplace_test_users_start",
                schema: "catalog",
                table: "marketplace_test_users",
                column: "start_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_test_users",
                schema: "catalog");

            migrationBuilder.DropColumn(
                name: "owner_seller_id",
                schema: "catalog",
                table: "marketplace_apps");
        }
    }
}
