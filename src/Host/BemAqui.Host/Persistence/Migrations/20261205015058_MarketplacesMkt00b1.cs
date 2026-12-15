using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketplacesMkt00b1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "origin_environment",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_account_tokens",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    access_cipher = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                    refresh_cipher = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: true),
                    access_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    refresh_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    scopes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    refresh_generation = table.Column<int>(type: "integer", nullable: false),
                    refreshing_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    refresh_owner = table.Column<Guid>(type: "uuid", nullable: true),
                    last_refreshed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    failed_refreshes = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_account_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_account_tokens_channel_accounts_id",
                        column: x => x.id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "oauth_states",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    state_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pkce_verifier_cipher = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    browser_binding_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_oauth_states", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_oauth_states_created_at",
                schema: "marketplaces",
                table: "oauth_states",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ux_oauth_states_state_hash",
                schema: "marketplaces",
                table: "oauth_states",
                column: "state_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_account_tokens",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "oauth_states",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "origin_environment",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
