using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinanceSettlementBatchesInt14a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "settlement_batch_lines",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    effect = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    memo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    counter_account_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    counter_bank_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    receivable_external_ids = table.Column<List<string>>(type: "text[]", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bank_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settlement_batch_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "settlement_batches",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    account_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    total_in = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_out = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    body_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    replaced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settlement_batches", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batch_lines_bank_entry_id",
                schema: "finance",
                table: "settlement_batch_lines",
                column: "bank_entry_id",
                filter: "bank_entry_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batch_lines_batch_id_revision_sequence",
                schema: "finance",
                table: "settlement_batch_lines",
                columns: new[] { "batch_id", "revision", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batch_lines_contract_external_id",
                schema: "finance",
                table: "settlement_batch_lines",
                column: "contract_external_id",
                filter: "contract_external_id IS NOT NULL AND superseded_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batch_lines_transfer_id",
                schema: "finance",
                table: "settlement_batch_lines",
                column: "transfer_id",
                filter: "transfer_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batches_app_account_date",
                schema: "finance",
                table: "settlement_batches",
                columns: new[] { "app_id", "bank_account_id", "date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batches_app_external",
                schema: "finance",
                table: "settlement_batches",
                columns: new[] { "app_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batches_bank_account_id_date",
                schema: "finance",
                table: "settlement_batches",
                columns: new[] { "bank_account_id", "date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "settlement_batch_lines",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "settlement_batches",
                schema: "finance");
        }
    }
}
