using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <summary>
    /// REC-01c: migração dos títulos lançados à mão para a assinatura. Só acréscimo: o piso da cobrança na assinatura, o "não enviar nada" da competência
    /// migrada e as travas de dupla cobrança (competência coberta por qualquer tipo menos multa; título migrado em uma só assinatura). Nada muda nos dados
    /// existentes (as colunas novas nascem nulas ou falsas).
    /// </summary>
    public partial class SubscriptionMigrationRec01c : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "collect_manually",
                schema: "finance",
                table: "subscription_invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "billing_start_competence",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "competence" },
                unique: true,
                filter: "kind <> 'Fee' AND status <> 'Unlinked'");

            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_migrated_receivable",
                schema: "finance",
                table: "subscription_invoices",
                column: "receivable_id",
                unique: true,
                filter: "kind = 'Migrated' AND status = 'Migrated'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contract_subscriptions_billing_start",
                schema: "commercial",
                table: "contract_subscriptions",
                sql: "billing_start_competence IS NULL OR EXTRACT(DAY FROM billing_start_competence) = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_subscription_invoices_covered_competence",
                schema: "finance",
                table: "subscription_invoices");

            migrationBuilder.DropIndex(
                name: "ux_subscription_invoices_migrated_receivable",
                schema: "finance",
                table: "subscription_invoices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contract_subscriptions_billing_start",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "collect_manually",
                schema: "finance",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "billing_start_competence",
                schema: "commercial",
                table: "contract_subscriptions");
        }
    }
}
