using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <summary>
    /// PRC-01 (ADR 0055): a Precificação (<c>pricing</c>) entra em todos os planos e, diferente do <c>catalog</c> e do <c>pos</c>, é liberada já nos
    /// tenants existentes: ela está em todos os perfis (a Fábrica inclusive), então a liberação herdada é "no plano E no perfil" = sim, e o
    /// <c>tenant_modules</c> não se recalcula sozinho. Para a Konebras nada aparece: o módulo fica "aguardando configuração" até alguém gravar a
    /// política. Só acréscimo (<c>ON CONFLICT DO NOTHING</c> preserva exceção manual já gravada); sem mudança de modelo.
    /// </summary>
    [DbContext(typeof(CatalogDbContext))]
    [Migration("20261128120000_PricingModuleInPlans")]
    public partial class PricingModuleInPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "INSERT INTO catalog.plan_modules (id, plan_id, module_code) SELECT gen_random_uuid(), p.id, 'pricing' FROM catalog.plans p ON CONFLICT DO NOTHING;");
            migrationBuilder.Sql(
                "INSERT INTO catalog.tenant_modules (id, tenant_id, module_code, enabled, is_exception, released_at, updated_at) "
                + "SELECT gen_random_uuid(), t.id, 'pricing', true, false, now(), now() FROM catalog.tenants t "
                + "JOIN catalog.plan_modules pm ON pm.plan_id = t.plan_id AND pm.module_code = 'pricing' ON CONFLICT DO NOTHING;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM catalog.tenant_modules WHERE module_code = 'pricing' AND NOT is_exception;");
            migrationBuilder.Sql("DELETE FROM catalog.plan_modules WHERE module_code = 'pricing';");
        }
    }
}
