using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionInvoiceCompetenceRec01b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_billed_competence",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "competence" },
                unique: true,
                filter: "kind IN ('Regular', 'Prorated')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_subscription_invoices_billed_competence",
                schema: "finance",
                table: "subscription_invoices");
        }
    }
}
