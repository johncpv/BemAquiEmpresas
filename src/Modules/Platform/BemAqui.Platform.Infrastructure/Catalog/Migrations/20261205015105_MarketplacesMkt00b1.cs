using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00b1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "marketplace_apps",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    client_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    credentials_cipher = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    credentials_updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    redirect_uri = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pkce_exception_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    pkce_exception_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pkce_exception_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    max_access_lifetime_seconds = table.Column<int>(type: "integer", nullable: true),
                    max_refresh_lifetime_seconds = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_apps", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "marketplace_seller_index",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    seller_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    release_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marketplace_seller_index", x => x.id);
                    table.ForeignKey(
                        name: "fk_marketplace_seller_index_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "catalog",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_apps_channel",
                schema: "catalog",
                table: "marketplace_apps",
                column: "channel",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_marketplace_seller_index_tenant_id_account_id",
                schema: "catalog",
                table: "marketplace_seller_index",
                columns: new[] { "tenant_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ux_marketplace_seller_index_active",
                schema: "catalog",
                table: "marketplace_seller_index",
                columns: new[] { "channel", "seller_id" },
                unique: true,
                filter: "status = 'Active'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "marketplace_apps",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "marketplace_seller_index",
                schema: "catalog");
        }
    }
}
