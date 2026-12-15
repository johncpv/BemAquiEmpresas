using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinancePartnerAccountMapInt13 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "partner_account_keys",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_account_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_account_pending",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    path = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    line_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_account_pending", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_account_rules",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    path = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    line_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_suggested = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_account_rules", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_account_settings",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    default_cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    suggested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_account_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_account_keys_key",
                schema: "finance",
                table: "partner_account_keys",
                columns: new[] { "client_id", "account_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_account_pending_key",
                schema: "finance",
                table: "partner_account_pending",
                columns: new[] { "client_id", "kind", "path", "line_type", "category", "account_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_account_rules_key",
                schema: "finance",
                table: "partner_account_rules",
                columns: new[] { "client_id", "path", "line_type", "category" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_account_settings_client",
                schema: "finance",
                table: "partner_account_settings",
                column: "client_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_account_keys",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_account_pending",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_account_rules",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_account_settings",
                schema: "finance");
        }
    }
}
