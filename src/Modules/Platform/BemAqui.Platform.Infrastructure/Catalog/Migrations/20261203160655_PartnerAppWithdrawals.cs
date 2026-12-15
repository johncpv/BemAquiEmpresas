using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class PartnerAppWithdrawals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // INT-11 T12: só aditiva. O xmin de partner_apps (versão de concorrência, CA 11) é coluna de sistema do PostgreSQL: não se cria nem se apaga.
            migrationBuilder.CreateTable(
                name: "partner_app_withdrawals",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    withdrawn_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_app_withdrawals", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_app_withdrawals_partner_apps_partner_app_id",
                        column: x => x.partner_app_id,
                        principalSchema: "catalog",
                        principalTable: "partner_apps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_partner_app_withdrawals_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "catalog",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_app_withdrawals_confirmed_at",
                schema: "catalog",
                table: "partner_app_withdrawals",
                column: "confirmed_at");

            migrationBuilder.CreateIndex(
                name: "ix_partner_app_withdrawals_partner_app_id_tenant_id",
                schema: "catalog",
                table: "partner_app_withdrawals",
                columns: new[] { "partner_app_id", "tenant_id" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_app_withdrawals_tenant_id",
                schema: "catalog",
                table: "partner_app_withdrawals",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_app_withdrawals",
                schema: "catalog");
        }
    }
}
