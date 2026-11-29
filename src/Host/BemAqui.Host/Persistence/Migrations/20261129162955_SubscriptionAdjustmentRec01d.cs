using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionAdjustmentRec01d : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // REC-01d (aditiva): as assinaturas existentes ficam com "sem deflação" ligado (padrão do PO) e os aditivos existentes como Change.
            migrationBuilder.AddColumn<bool>(
                name: "adjustment_no_deflation",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "commercial",
                table: "contract_amendments",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "Change");

            migrationBuilder.CreateTable(
                name: "index_values",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    index = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    reference_month = table.Column<DateOnly>(type: "date", nullable: false),
                    monthly_pct = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_index_values", x => x.id);
                    table.CheckConstraint("ck_index_values_month", "EXTRACT(DAY FROM reference_month) = 1");
                });

            migrationBuilder.CreateTable(
                name: "subscription_adjustments",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    anniversary = table.Column<DateOnly>(type: "date", nullable: false),
                    index = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    index_from = table.Column<DateOnly>(type: "date", nullable: true),
                    index_to = table.Column<DateOnly>(type: "date", nullable: true),
                    computed_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    applied_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    old_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    new_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    effective_competence = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    amendment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notice_error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_adjustments", x => x.id);
                    table.CheckConstraint("ck_subscription_adjustments_effective", "effective_competence IS NULL OR EXTRACT(DAY FROM effective_competence) = 1");
                    table.ForeignKey(
                        name: "fk_subscription_adjustments_contract_subscriptions_subscriptio",
                        column: x => x.subscription_id,
                        principalSchema: "commercial",
                        principalTable: "contract_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscription_adjustments_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "commercial",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_index_values_index_month",
                schema: "commercial",
                table: "index_values",
                columns: new[] { "index", "reference_month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_adjustments_contract_id",
                schema: "commercial",
                table: "subscription_adjustments",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_adjustments_status",
                schema: "commercial",
                table: "subscription_adjustments",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ux_subscription_adjustments_anniversary",
                schema: "commercial",
                table: "subscription_adjustments",
                columns: new[] { "subscription_id", "anniversary" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "index_values",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "subscription_adjustments",
                schema: "commercial");

            migrationBuilder.DropColumn(
                name: "adjustment_no_deflation",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "commercial",
                table: "contract_amendments");
        }
    }
}
