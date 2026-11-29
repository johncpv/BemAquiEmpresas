using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionInvoicesRec01b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "subscription_invoices",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    billing_error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notice_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notice_sent_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_invoices", x => x.id);
                    table.CheckConstraint("ck_subscription_invoices_amount", "amount >= 0");
                    table.CheckConstraint("ck_subscription_invoices_competence", "EXTRACT(DAY FROM competence) = 1");
                    table.ForeignKey(
                        name: "fk_subscription_invoices_receivables_receivable_id",
                        column: x => x.receivable_id,
                        principalSchema: "finance",
                        principalTable: "receivables",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_receivables_subscription_invoice",
                schema: "finance",
                table: "receivables",
                column: "origin_id",
                unique: true,
                filter: "origin = 'Subscription'");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoices_competence_party_id",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "competence", "party_id" });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoices_pending",
                schema: "finance",
                table: "subscription_invoices",
                column: "status",
                filter: "status = 'BillingPending'");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoices_receivable_id",
                schema: "finance",
                table: "subscription_invoices",
                column: "receivable_id");

            migrationBuilder.CreateIndex(
                name: "ux_subscription_invoices_competence",
                schema: "finance",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "competence", "kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subscription_invoices",
                schema: "finance");

            migrationBuilder.DropIndex(
                name: "ux_receivables_subscription_invoice",
                schema: "finance",
                table: "receivables");
        }
    }
}
