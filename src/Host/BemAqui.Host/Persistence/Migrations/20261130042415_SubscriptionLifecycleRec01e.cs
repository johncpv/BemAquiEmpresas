using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionLifecycleRec01e : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices");

            migrationBuilder.AddColumn<bool>(
                name: "auto_renew",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "cancel_reason",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "cancel_requested_on",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cancelled_by",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ends_on",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "fee_amount",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "fee_waived_by",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "fidelity_from",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "suspend_after_days",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "integer",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<bool>(
                name: "suspend_on_overdue",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "suspend_reason",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "suspended_at",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "subscription_changes",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    on = table.Column<DateOnly>(type: "date", nullable: true),
                    from_status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    from_ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                    from_billing_start = table.Column<DateOnly>(type: "date", nullable: true),
                    to_ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                    from_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_plan_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    to_plan_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    from_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    to_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    to_fidelity_months = table.Column<int>(type: "integer", nullable: true),
                    restart_fidelity = table.Column<bool>(type: "boolean", nullable: false),
                    to_auto_renew = table.Column<bool>(type: "boolean", nullable: true),
                    charge_difference = table.Column<bool>(type: "boolean", nullable: false),
                    effective_competence = table.Column<DateOnly>(type: "date", nullable: true),
                    difference_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    amendment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    computed_fee = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    fee_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    cancelled_charges = table.Column<int>(type: "integer", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_changes", x => x.id);
                    table.CheckConstraint("ck_subscription_changes_effective", "effective_competence IS NULL OR EXTRACT(DAY FROM effective_competence) = 1");
                    table.ForeignKey(
                        name: "fk_subscription_changes_contract_amendments_amendment_id",
                        column: x => x.amendment_id,
                        principalSchema: "commercial",
                        principalTable: "contract_amendments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscription_changes_contract_subscriptions_subscription_id",
                        column: x => x.subscription_id,
                        principalSchema: "commercial",
                        principalTable: "contract_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscription_changes_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "commercial",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "competence" },
                unique: true,
                filter: "kind NOT IN ('Fee', 'Difference') AND status <> 'Unlinked'");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_changes_amendment_id",
                schema: "commercial",
                table: "subscription_changes",
                column: "amendment_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_changes_contract_id",
                schema: "commercial",
                table: "subscription_changes",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_changes_subscription_id_created_at",
                schema: "commercial",
                table: "subscription_changes",
                columns: new[] { "subscription_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_subscription_changes_pending",
                schema: "commercial",
                table: "subscription_changes",
                column: "subscription_id",
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subscription_changes",
                schema: "commercial");

            migrationBuilder.DropIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "auto_renew",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "cancel_reason",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "cancel_requested_on",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "cancelled_by",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "ends_on",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "fee_amount",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "fee_waived_by",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "fidelity_from",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "suspend_after_days",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "suspend_on_overdue",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "suspend_reason",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "suspended_at",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "competence" },
                unique: true,
                filter: "kind <> 'Fee' AND status <> 'Unlinked'");
        }
    }
}
