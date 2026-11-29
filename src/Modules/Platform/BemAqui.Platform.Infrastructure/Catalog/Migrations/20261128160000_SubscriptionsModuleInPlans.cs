using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <summary>
    /// REC-01a (ADR 0056): as Assinaturas (<c>subscriptions</c>) entram em todos os planos e são liberadas já nos tenants existentes, como a Precificação: o
    /// módulo está nos perfis Fábrica e Serviços, e a liberação herdada é "no plano E no perfil" (fora desses perfis, o menu o esconde). Para a Konebras nada
    /// aparece: o módulo fica fora do menu até existir a primeira assinatura. Só acréscimo (<c>ON CONFLICT DO NOTHING</c> preserva exceção manual); sem
    /// mudança de modelo.
    /// </summary>
    [DbContext(typeof(CatalogDbContext))]
    [Migration("20261128160000_SubscriptionsModuleInPlans")]
    public partial class SubscriptionsModuleInPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "INSERT INTO catalog.plan_modules (id, plan_id, module_code) SELECT gen_random_uuid(), p.id, 'subscriptions' FROM catalog.plans p ON CONFLICT DO NOTHING;");
            migrationBuilder.Sql(
                "INSERT INTO catalog.tenant_modules (id, tenant_id, module_code, enabled, is_exception, released_at, updated_at) "
                + "SELECT gen_random_uuid(), t.id, 'subscriptions', true, false, now(), now() FROM catalog.tenants t "
                + "JOIN catalog.plan_modules pm ON pm.plan_id = t.plan_id AND pm.module_code = 'subscriptions' "
                + "WHERE EXISTS (SELECT 1 FROM catalog.tenant_profiles tp WHERE tp.tenant_id = t.id AND tp.removed_at IS NULL AND tp.profile_code IN ('factory', 'services')) "
                + "OR NOT EXISTS (SELECT 1 FROM catalog.tenant_profiles tp WHERE tp.tenant_id = t.id AND tp.removed_at IS NULL) ON CONFLICT DO NOTHING;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM catalog.tenant_modules WHERE module_code = 'subscriptions' AND NOT is_exception;");
            migrationBuilder.Sql("DELETE FROM catalog.plan_modules WHERE module_code = 'subscriptions';");
        }
    }
}
