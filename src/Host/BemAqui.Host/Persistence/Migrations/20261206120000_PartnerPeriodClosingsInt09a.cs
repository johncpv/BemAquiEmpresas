using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerPeriodClosingsInt09a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "partner_closing_refusals",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    reasons = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_closing_refusals", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_period_closings",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    body_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    contract_count = table.Column<int>(type: "integer", nullable: false),
                    revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tax_deductions = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    pass_through_costs = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    fees = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    adjustments = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    result = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    advances_opening = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_topups = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_consumed = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_closing = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_ledger_checked = table.Column<bool>(type: "boolean", nullable: false),
                    cash_received = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    cash_passed_through = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    cash_fees = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    batch_received = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    batch_passed_through = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    batch_fees = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_period_closings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_period_closing_contracts",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    closing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contract_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tax_deductions = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    pass_through_costs = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    fees = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    adjustments = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    result = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    advances_opening = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_topups = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_consumed = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_closing = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    advances_ledger = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_period_closing_contracts", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_period_closing_contracts_partner_period_closings_cl",
                        column: x => x.closing_id,
                        principalSchema: "finance",
                        principalTable: "partner_period_closings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "partner_period_closing_lines",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    closing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    adjusts_competence = table.Column<DateOnly>(type: "date", nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    memo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_period_closing_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_period_closing_lines_chart_of_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "finance",
                        principalTable: "chart_of_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_partner_period_closing_lines_partner_period_closings_closin",
                        column: x => x.closing_id,
                        principalSchema: "finance",
                        principalTable: "partner_period_closings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_refusals_app_id_received_at",
                schema: "finance",
                table: "partner_closing_refusals",
                columns: new[] { "app_id", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_refusals_client_id_received_at",
                schema: "finance",
                table: "partner_closing_refusals",
                columns: new[] { "client_id", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closing_contracts_contract_id",
                schema: "finance",
                table: "partner_period_closing_contracts",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closing_contracts_key",
                schema: "finance",
                table: "partner_period_closing_contracts",
                columns: new[] { "closing_id", "contract_external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closing_lines_account_id",
                schema: "finance",
                table: "partner_period_closing_lines",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closing_lines_closing_id_position",
                schema: "finance",
                table: "partner_period_closing_lines",
                columns: new[] { "closing_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closings_app_external",
                schema: "finance",
                table: "partner_period_closings",
                columns: new[] { "app_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closings_app_id_competence",
                schema: "finance",
                table: "partner_period_closings",
                columns: new[] { "app_id", "competence" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_period_closings_client_id_competence",
                schema: "finance",
                table: "partner_period_closings",
                columns: new[] { "client_id", "competence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_closing_refusals",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_period_closing_contracts",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_period_closing_lines",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_period_closings",
                schema: "finance");
        }
    }
}
