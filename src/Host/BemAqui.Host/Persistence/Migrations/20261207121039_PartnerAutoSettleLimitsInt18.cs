using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerAutoSettleLimitsInt18 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "limit_changed_at",
                schema: "finance",
                table: "partner_account_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "limit_changed_by",
                schema: "finance",
                table: "partner_account_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "limit_daily_amount",
                schema: "finance",
                table: "partner_account_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "limit_daily_count",
                schema: "finance",
                table: "partner_account_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "limit_enabled",
                schema: "finance",
                table: "partner_account_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true); // INT-18 CA 6: falha fechada, o teto nasce ligado

            migrationBuilder.AddColumn<decimal>(
                name: "limit_single_amount",
                schema: "finance",
                table: "partner_account_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "limit_starts_on",
                schema: "finance",
                table: "partner_account_settings",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "partner_limit_changes",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    summary = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_limit_changes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_limit_usage",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    near = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_limit_usage", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_pending_operations",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grantor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    partner_receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    creates_title = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    paid_on = table.Column<DateOnly>(type: "date", nullable: true),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    body = table.Column<string>(type: "jsonb", nullable: false),
                    body_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decision_text = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    reject_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    not_executed_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_pending_operations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_limit_changes_client_id_changed_at",
                schema: "finance",
                table: "partner_limit_changes",
                columns: new[] { "client_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ux_partner_limit_usage_day",
                schema: "finance",
                table: "partner_limit_usage",
                columns: new[] { "client_id", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_pending_operations_client_id_external_id_body_hash",
                schema: "finance",
                table: "partner_pending_operations",
                columns: new[] { "client_id", "external_id", "body_hash" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_pending_operations_receivable_id",
                schema: "finance",
                table: "partner_pending_operations",
                column: "receivable_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_pending_operations_status_requested_at",
                schema: "finance",
                table: "partner_pending_operations",
                columns: new[] { "status", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ux_partner_pending_operations_open",
                schema: "finance",
                table: "partner_pending_operations",
                columns: new[] { "client_id", "external_id", "kind" },
                unique: true,
                filter: "status = 'pending_approval'");

            // INT-18 CA 31 (P3): aplicativos já conectados ou que já mandaram título ganham a linha do teto ligada, sem valores, valendo só 15 dias depois do
            // aviso no CHANGELOG do contrato; no primeiro uso depois disso, os valores nascem com o maior entre o padrão do tenant (D8) e 2 × p95 do histórico.
            migrationBuilder.Sql("""
                UPDATE finance.partner_account_settings SET limit_starts_on = (now() AT TIME ZONE 'America/Sao_Paulo')::date + 15 WHERE limit_daily_count IS NULL;
                INSERT INTO finance.partner_account_settings (id, client_id, limit_enabled, limit_starts_on, updated_at)
                SELECT gen_random_uuid(), c.client_id, TRUE, (now() AT TIME ZONE 'America/Sao_Paulo')::date + 15, now()
                FROM (
                    SELECT DISTINCT client_id FROM finance.partner_receivables
                    UNION
                    SELECT a.client_id FROM identity.connected_apps a JOIN identity.app_connections n ON n.app_id = a.id WHERE n.status <> 'Revoked'
                ) c
                ON CONFLICT (client_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_limit_changes",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_limit_usage",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_pending_operations",
                schema: "finance");

            migrationBuilder.DropColumn(
                name: "limit_changed_at",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_changed_by",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_daily_amount",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_daily_count",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_enabled",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_single_amount",
                schema: "finance",
                table: "partner_account_settings");

            migrationBuilder.DropColumn(
                name: "limit_starts_on",
                schema: "finance",
                table: "partner_account_settings");
        }
    }
}
