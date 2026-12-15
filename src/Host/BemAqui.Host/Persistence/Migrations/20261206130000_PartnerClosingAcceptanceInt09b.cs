using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerClosingAcceptanceInt09b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "auto_accepted",
                schema: "finance",
                table: "partner_period_closings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "decided_at",
                schema: "finance",
                table: "partner_period_closings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "decided_by",
                schema: "finance",
                table: "partner_period_closings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "inactive_contracts_confirmed",
                schema: "finance",
                table: "partner_period_closings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "rejection_reason",
                schema: "finance",
                table: "partner_period_closings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "partner_advance_openings",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    as_of = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    informed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    informed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_advance_openings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_closing_entries",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    closing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    line_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    adjusts_competence = table.Column<DateOnly>(type: "date", nullable: true),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_closing_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_closing_entries_chart_of_accounts_account_id",
                        column: x => x.account_id,
                        principalSchema: "finance",
                        principalTable: "chart_of_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_partner_closing_entries_partner_period_closings_closing_id",
                        column: x => x.closing_id,
                        principalSchema: "finance",
                        principalTable: "partner_period_closings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_advance_openings_app_contract",
                schema: "finance",
                table: "partner_advance_openings",
                columns: new[] { "app_id", "contract_external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_entries_account_id",
                schema: "finance",
                table: "partner_closing_entries",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_entries_closing_id",
                schema: "finance",
                table: "partner_closing_entries",
                column: "closing_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_entries_competence_account_id",
                schema: "finance",
                table: "partner_closing_entries",
                columns: new[] { "competence", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_closing_entries_contract_id",
                schema: "finance",
                table: "partner_closing_entries",
                column: "contract_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_advance_openings",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_closing_entries",
                schema: "finance");

            migrationBuilder.DropColumn(
                name: "auto_accepted",
                schema: "finance",
                table: "partner_period_closings");

            migrationBuilder.DropColumn(
                name: "decided_at",
                schema: "finance",
                table: "partner_period_closings");

            migrationBuilder.DropColumn(
                name: "decided_by",
                schema: "finance",
                table: "partner_period_closings");

            migrationBuilder.DropColumn(
                name: "inactive_contracts_confirmed",
                schema: "finance",
                table: "partner_period_closings");

            migrationBuilder.DropColumn(
                name: "rejection_reason",
                schema: "finance",
                table: "partner_period_closings");
        }
    }
}
