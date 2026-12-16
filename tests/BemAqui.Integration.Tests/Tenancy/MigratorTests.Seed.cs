using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Pos.Application;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// Reparo de 16/12: a CLI não compunha Commercial e Pos, e o tenant do Comércio provisionado por ela ficou sem a loja do PDV. O <c>tenant seed</c>
/// aplica pela CLI os pacotes que faltam e, na segunda vez, não grava nada.
/// </summary>
public partial class MigratorTests
{
    [Fact]
    public async Task Tenant_seed_aplica_pela_CLI_o_pacote_do_PDV_que_faltou_e_e_idempotente()
    {
        var tenant = await tenancy.ProvisionAsync("empresa-seed", "Empresa Seed", "seed.localhost");
        await using (var platform = tenancy.Factory.Services.CreateAsyncScope())
        {
            // Só grava o perfil, sem rodar os pacotes: o mesmo estado de um tenant provisionado pela CLI antes da correção.
            var service = platform.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
            (await service.ApplyProfileAsync(tenant.Id, BusinessProfileCatalog.Retail, "supermarket", null)).IsSuccess.Should().BeTrue();
        }

        var first = new StringWriter();
        var second = new StringWriter();
        (await RunCliAsync(first, "tenant", "seed", "--key", "empresa-seed")).Should().Be(0, first.ToString());
        (await RunCliAsync(second, "tenant", "seed", "--key", "empresa-seed")).Should().Be(0, second.ToString());

        first.ToString().Should().MatchRegex(@"APLICADO +pos\.retail");
        second.ToString().Should().MatchRegex(@"JÁ EXISTIA +pos\.retail").And.NotContain("APLICADO").And.NotContain("SEM PACOTE");
        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        (await scope.ServiceProvider.GetRequiredService<IPosDb>().Stores.CountAsync(s => s.Code == "LOJA")).Should().Be(1);
        (await RunCliAsync(new StringWriter(), "tenant", "seed", "--key", "nao-existe")).Should().Be(1);
    }
}
