using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionsRec01a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_recurring",
                schema: "inventory",
                table: "items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "contract_subscriptions",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quote_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    plan_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    monthly_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    due_day = table.Column<int>(type: "integer", nullable: false),
                    start_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    trigger_event = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    trigger_stage_code = table.Column<string>(type: "character(1)", fixedLength: true, maxLength: 1, nullable: true),
                    fidelity_months = table.Column<int>(type: "integer", nullable: false),
                    free_months = table.Column<int>(type: "integer", nullable: false),
                    first_month_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    adjustment_index = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    adjustment_fixed_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    early_cancel_fee_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    notice_days = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    started_on = table.Column<DateOnly>(type: "date", nullable: true),
                    adjustment_base_date = table.Column<DateOnly>(type: "date", nullable: true),
                    source = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contract_subscriptions", x => x.id);
                    table.CheckConstraint("ck_contract_subscriptions_due_day", "due_day BETWEEN 1 AND 28");
                    table.CheckConstraint("ck_contract_subscriptions_trigger_stage_code", "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");
                    table.ForeignKey(
                        name: "fk_contract_subscriptions_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "commercial",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "quote_subscriptions",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    monthly_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    due_day = table.Column<int>(type: "integer", nullable: false),
                    start_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    trigger_event = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    trigger_stage_code = table.Column<string>(type: "character(1)", fixedLength: true, maxLength: 1, nullable: true),
                    fidelity_months = table.Column<int>(type: "integer", nullable: false),
                    free_months = table.Column<int>(type: "integer", nullable: false),
                    first_month_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    adjustment_index = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    adjustment_fixed_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    early_cancel_fee_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    notice_days = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quote_subscriptions", x => x.id);
                    table.CheckConstraint("ck_quote_subscriptions_due_day", "due_day BETWEEN 1 AND 28");
                    table.CheckConstraint("ck_quote_subscriptions_trigger_stage_code", "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");
                    table.ForeignKey(
                        name: "fk_quote_subscriptions_quote_items_quote_item_id",
                        column: x => x.quote_item_id,
                        principalSchema: "commercial",
                        principalTable: "quote_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_quote_subscriptions_quotes_quote_id",
                        column: x => x.quote_id,
                        principalSchema: "commercial",
                        principalTable: "quotes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_contract_subscriptions_contract_id",
                schema: "commercial",
                table: "contract_subscriptions",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_contract_subscriptions_party_id",
                schema: "commercial",
                table: "contract_subscriptions",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_contract_subscriptions_status",
                schema: "commercial",
                table: "contract_subscriptions",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_quote_subscriptions_quote_id",
                schema: "commercial",
                table: "quote_subscriptions",
                column: "quote_id");

            migrationBuilder.CreateIndex(
                name: "ix_quote_subscriptions_quote_item_id",
                schema: "commercial",
                table: "quote_subscriptions",
                column: "quote_item_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contract_subscriptions",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "quote_subscriptions",
                schema: "commercial");

            migrationBuilder.DropColumn(
                name: "is_recurring",
                schema: "inventory",
                table: "items");
        }
    }
}
