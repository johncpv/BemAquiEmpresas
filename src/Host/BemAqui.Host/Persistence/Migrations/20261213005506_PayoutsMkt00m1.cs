using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayoutsMkt00m1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "fees_final",
                schema: "marketplaces",
                table: "channel_orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "payout_tolerance_per_order",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "receiving_account_id",
                schema: "marketplaces",
                table: "channel_accounts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "payout_imports",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    source = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    file_attachment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    file_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    uploaders = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    stale_attachment_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    lines = table.Column<int>(type: "integer", nullable: false),
                    total_in = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_out = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_net = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tolerance_per_order = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    attachment_purge_after = table.Column<DateOnly>(type: "date", nullable: true),
                    attachment_purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_by = table.Column<Guid>(type: "uuid", nullable: true),
                    last_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    late_movements = table.Column<int>(type: "integer", nullable: false),
                    late_movements_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payout_imports", x => x.id);
                    table.ForeignKey(
                        name: "fk_payout_imports_channel_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "marketplaces",
                        principalTable: "channel_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payout_releases",
                schema: "marketplaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_ref = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    fee_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    channel_order_external_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    channel_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: true),
                    gross_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    fee_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    released_on = table.Column<DateOnly>(type: "date", nullable: false),
                    match = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    expected_net = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    difference = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payout_releases", x => x.id);
                    table.ForeignKey(
                        name: "fk_payout_releases_payout_imports_import_id",
                        column: x => x.import_id,
                        principalSchema: "marketplaces",
                        principalTable: "payout_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payout_imports_period_to",
                schema: "marketplaces",
                table: "payout_imports",
                column: "period_to");

            migrationBuilder.CreateIndex(
                name: "ix_payout_imports_purge",
                schema: "marketplaces",
                table: "payout_imports",
                column: "attachment_purge_after",
                filter: "attachment_purged_at IS NULL AND file_attachment_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_payout_imports_file",
                schema: "marketplaces",
                table: "payout_imports",
                columns: new[] { "account_id", "file_sha256" },
                unique: true,
                filter: "file_sha256 IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_payout_imports_period",
                schema: "marketplaces",
                table: "payout_imports",
                columns: new[] { "account_id", "period_from", "period_to" },
                unique: true,
                filter: "status <> 'Rejected'");

            migrationBuilder.CreateIndex(
                name: "ix_payout_releases_import",
                schema: "marketplaces",
                table: "payout_releases",
                column: "import_id");

            migrationBuilder.CreateIndex(
                name: "ix_payout_releases_order",
                schema: "marketplaces",
                table: "payout_releases",
                column: "channel_order_id",
                filter: "channel_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_payout_releases_external",
                schema: "marketplaces",
                table: "payout_releases",
                columns: new[] { "account_id", "external_ref" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payout_releases",
                schema: "marketplaces");

            migrationBuilder.DropTable(
                name: "payout_imports",
                schema: "marketplaces");

            migrationBuilder.DropColumn(
                name: "fees_final",
                schema: "marketplaces",
                table: "channel_orders");

            migrationBuilder.DropColumn(
                name: "payout_tolerance_per_order",
                schema: "marketplaces",
                table: "channel_accounts");

            migrationBuilder.DropColumn(
                name: "receiving_account_id",
                schema: "marketplaces",
                table: "channel_accounts");
        }
    }
}
