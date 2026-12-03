using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <summary>
    /// INT-06b CA 19 (regra B2, ADR 0058 §3): <c>catalog.partner_apps</c> ganha dois gatilhos, para o <c>client_id</c> nunca ser trocado nem reaproveitado por
    /// outro aplicativo (uma conexão antiga de <c>identity.connected_apps</c> nunca passa a outro). Só acréscimo de gatilhos: nenhuma coluna, nenhum dado
    /// muda, e a regra não toca nenhuma tabela de tenant.
    /// </summary>
    [DbContext(typeof(CatalogDbContext))]
    [Migration("20261203120000_PartnerAppsClientIdGuards")]
    public partial class PartnerAppsClientIdGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CatalogNotifySql.InstallPartnerAppGuards);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CatalogNotifySql.UninstallPartnerAppGuards);
        }
    }
}
