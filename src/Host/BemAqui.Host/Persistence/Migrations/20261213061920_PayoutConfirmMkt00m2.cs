using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayoutConfirmMkt00m2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "confirm_decisions",
                schema: "marketplaces",
                table: "payout_imports",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "confirm_justification",
                schema: "marketplaces",
                table: "payout_imports",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "self_confirmed",
                schema: "marketplaces",
                table: "payout_imports",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "statement_line_id",
                schema: "marketplaces",
                table: "payout_imports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "undo_reason",
                schema: "marketplaces",
                table: "payout_imports",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "undone_at",
                schema: "marketplaces",
                table: "payout_imports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "undone_by",
                schema: "marketplaces",
                table: "payout_imports",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_expenses",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reversed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reversed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_expenses", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_expenses_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalSchema: "finance",
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_channel_expenses_chart_of_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "finance",
                        principalTable: "chart_of_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_channel_expenses_cost_centers_cost_center_id",
                        column: x => x.cost_center_id,
                        principalSchema: "finance",
                        principalTable: "cost_centers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_settlements",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reconciliation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    cash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    expenses = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    self_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    undone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    undone_by = table.Column<Guid>(type: "uuid", nullable: true),
                    undo_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_settlements", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_settlements_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalSchema: "finance",
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_settlement_items",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_settlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_expected_fee = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    previous_net = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    previous_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    expected_fee = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    cash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    settlement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    linked_only = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_settlement_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_settlement_items_channel_settlements_channel_settle",
                        column: x => x.channel_settlement_id,
                        principalSchema: "finance",
                        principalTable: "channel_settlements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_channel_settlement_items_receivables_receivable_id",
                        column: x => x.receivable_id,
                        principalSchema: "finance",
                        principalTable: "receivables",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_expenses_account_id",
                schema: "finance",
                table: "channel_expenses",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_expenses_bank_account_id",
                schema: "finance",
                table: "channel_expenses",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_expenses_cost_center_id",
                schema: "finance",
                table: "channel_expenses",
                column: "cost_center_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_expenses_date_account_id",
                schema: "finance",
                table: "channel_expenses",
                columns: new[] { "date", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ux_channel_expenses_source_kind",
                schema: "finance",
                table: "channel_expenses",
                columns: new[] { "source_id", "kind" },
                unique: true,
                filter: "reversed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_settlement_items_channel_settlement_id",
                schema: "finance",
                table: "channel_settlement_items",
                column: "channel_settlement_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_settlement_items_receivable_id",
                schema: "finance",
                table: "channel_settlement_items",
                column: "receivable_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_settlements_bank_account_id",
                schema: "finance",
                table: "channel_settlements",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_settlements_statement_line_id",
                schema: "finance",
                table: "channel_settlements",
                column: "statement_line_id");

            migrationBuilder.CreateIndex(
                name: "ux_channel_settlements_source",
                schema: "finance",
                table: "channel_settlements",
                column: "source_id",
                unique: true,
                filter: "undone_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_expenses",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "channel_settlement_items",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "channel_settlements",
                schema: "finance");

            migrationBuilder.DropColumn(
                name: "confirm_decisions",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "confirm_justification",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "self_confirmed",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "statement_line_id",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "undo_reason",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "undone_at",
                schema: "marketplaces",
                table: "payout_imports");

            migrationBuilder.DropColumn(
                name: "undone_by",
                schema: "marketplaces",
                table: "payout_imports");
        }
    }
}
