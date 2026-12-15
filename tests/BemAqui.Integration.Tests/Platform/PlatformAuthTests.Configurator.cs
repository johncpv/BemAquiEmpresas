using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>CFG-01a CA 1 a 5 (S-10): o módulo <c>configurator</c> nasce desligado, fora de perfis e de planos, e só a exceção manual o libera.</summary>
public partial class PlatformAuthTests
{
    private static readonly string[] ConfiguratorActions = ["configurator.view", "configurator.create", "configurator.edit", "configurator.approve", "configurator.delete", "configurator.configure"];

    private static async Task<string[]> PermissionsOfAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions")).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToArray();

    [Fact]
    public async Task Configurator_esta_no_catalogo_e_o_seed_o_grava_com_as_seis_acoes_e_e_idempotente()
    {
        var definition = ModuleCatalog.Find("configurator")!;
        definition.Name.Should().Be("Configurador de produto");
        definition.Area.Should().Be(ModuleAreas.Factory);
        definition.Standard.Should().BeEquivalentTo([StandardActions.View, StandardActions.Create, StandardActions.Edit, StandardActions.Approve, StandardActions.Delete]);
        definition.Specific.Should().ContainSingle().Which.Should().Match<ModuleAction>(a =>
            a.Code == "configure" && a.Label == "Configurar" && a.Description == "Responder às perguntas de um configurador e calcular o memorial, sem alterar as regras.");
        definition.ApproveMeaning.Should().Be("liberar a revisão do configurador e validar o memorial de cálculo");
        definition.ManualOnly.Should().BeTrue();
        ModuleCatalog.AllPermissions.Where(p => p.StartsWith("configurator.", StringComparison.Ordinal)).Should().BeEquivalentTo(ConfiguratorActions);

        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        for (var run = 0; run < 2; run++)
        {
            await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
            foreach (var seeder in scope.ServiceProvider.GetServices<ITenantSeeder>())
            {
                await seeder.SeedAsync(scope.ServiceProvider, CancellationToken.None);
            }
        }

        await using var check = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        var db = check.ServiceProvider.GetRequiredService<IIdentityDb>();
        (await db.CatalogModules.SingleAsync(m => m.Code == "configurator")).ApproveMeaning.Should().Be("liberar a revisão do configurador e validar o memorial de cálculo");
        var actions = await db.CatalogModuleActions.Where(a => a.ModuleCode == "configurator").ToListAsync();
        actions.Select(a => a.ModuleCode + "." + a.Action).Should().BeEquivalentTo(ConfiguratorActions);
        actions.Single(a => a.Action == "configure").IsStandard.Should().BeFalse();
    }

    [Fact]
    public void Nenhum_perfil_de_negocio_cita_o_configurator()
    {
        BusinessProfileCatalog.All.Should().HaveCount(4);
        BusinessProfileCatalog.All.SelectMany(p => p.Modules).Should().NotContain("configurator");
    }

    [Fact]
    public async Task Configurator_fora_de_plano_e_de_perfil()
    {
        // Plano novo (como o provisionamento o cria) não recebe o módulo.
        var tenant = await tenancy.ProvisionAsync("config-fora", "Fábrica Configurador Fora Ltda", "config-fora.localhost");
        await CatalogScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<CatalogDbContext>();
            var planId = (await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenant.Id)).PlanId;
            (await db.PlanModules.AsNoTracking().Where(p => p.PlanId == planId).Select(p => p.ModuleCode).ToListAsync()).Should().NotContain("configurator");
            (await db.PlanModules.AsNoTracking().Where(p => p.ModuleCode == "configurator").CountAsync()).Should().Be(0, "nenhum plano o traz");

            var service = sp.GetRequiredService<TenantModuleService>();
            var row = (await service.GetAsync(tenant.Id)).Value.Single(m => m.Code == "configurator");
            row.Released.Should().BeFalse();
            row.InPlan.Should().BeFalse();
            row.InProfile.Should().BeFalse();
            row.IsException.Should().BeFalse();
            (await db.TenantModules.AsNoTracking().AnyAsync(m => m.TenantId == tenant.Id && m.ModuleCode == "configurator" && m.Enabled)).Should().BeFalse();

            // Tenant sem perfil: para ele vale só o plano, e o módulo continua não liberado.
            await db.TenantProfiles.Where(p => p.TenantId == tenant.Id).ExecuteDeleteAsync();
            await service.ApplyPlanAsync(tenant.Id, planId);
            (await service.GetAsync(tenant.Id)).Value.Single(m => m.Code == "configurator").Released.Should().BeFalse("sem perfil, vale só o plano, e o plano não o traz");
            (await db.TenantModules.AsNoTracking().AnyAsync(m => m.TenantId == tenant.Id && m.ModuleCode == "configurator" && m.Enabled)).Should().BeFalse();
            sp.GetRequiredService<ITenantResolver>().Invalidate();
            return 0;
        });
    }

    [Fact]
    public async Task Fabrica_ve_o_configurator_oculto_e_a_rota_direta_segue_barrada_pela_camada_1()
    {
        const string host = "config-oculto.localhost";
        var tenant = await tenancy.ProvisionAsync("config-oculto", "Fábrica Configurador Oculto Ltda", host);
        var owner = await ActorAsync(tenant, host, Group.OwnerSeedKey);

        var modules = await ModulesOfAsync(owner);
        modules["configurator"].GetProperty("hidden").GetBoolean().Should().BeTrue("fora de todos os perfis do tenant (ADR 0046)");
        modules["configurator"].GetProperty("released").GetBoolean().Should().BeFalse();
        (await PermissionsOfAsync(owner)).Should().NotContain(p => p.StartsWith("configurator.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Excecao_manual_libera_o_configurator_e_so_o_Proprietario_recebe_as_seis_acoes()
    {
        const string host = "config-excecao.localhost";
        var tenant = await tenancy.ProvisionAsync("config-excecao", "Fábrica Configurador Exceção Ltda", host);
        var groups = await SeedGroupsAsync(tenant);
        var actors = new Dictionary<string, HttpClient>();
        foreach (var group in groups)
        {
            actors[group] = await ActorAsync(tenant, host, group);
        }

        actors.Should().ContainKey(Group.OwnerSeedKey);
        foreach (var client in actors.Values)
        {
            (await PermissionsOfAsync(client)).Should().NotContain(p => p.StartsWith("configurator.", StringComparison.Ordinal), "antes da exceção ninguém tem o módulo");
        }

        await CatalogScopeAsync(async sp =>
        {
            (await sp.GetRequiredService<TenantModuleService>().SaveAsync(tenant.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
            sp.GetRequiredService<ITenantResolver>().Invalidate();
            return 0;
        });

        var released = (await CatalogScopeAsync(sp => sp.GetRequiredService<TenantModuleService>().GetAsync(tenant.Id))).Value.Single(m => m.Code == "configurator");
        released.Should().Match<ModuleRelease>(m => m.Released && m.IsException && !m.InPlan && !m.InProfile);

        (await PermissionsOfAsync(actors[Group.OwnerSeedKey])).Where(p => p.StartsWith("configurator.", StringComparison.Ordinal)).Should().BeEquivalentTo(ConfiguratorActions);
        var ownerModules = await ModulesOfAsync(actors[Group.OwnerSeedKey]);
        ownerModules["configurator"].GetProperty("released").GetBoolean().Should().BeTrue();
        ownerModules["configurator"].GetProperty("hidden").GetBoolean().Should().BeFalse("a exceção manual faz o módulo aparecer");
        foreach (var (group, client) in actors.Where(a => a.Key != Group.OwnerSeedKey))
        {
            (await PermissionsOfAsync(client)).Should().NotContain(p => p.StartsWith("configurator.", StringComparison.Ordinal), $"o grupo {group} não recebe nada do módulo novo");
        }

        // Reaplicar o plano não desfaz a exceção, e o módulo continua fora do plano.
        await CatalogScopeAsync(async sp =>
        {
            var planId = (await sp.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().SingleAsync(t => t.Id == tenant.Id)).PlanId;
            await sp.GetRequiredService<TenantModuleService>().ApplyPlanAsync(tenant.Id, planId);
            return 0;
        });
        (await CatalogScopeAsync(sp => sp.GetRequiredService<TenantModuleService>().GetAsync(tenant.Id))).Value.Single(m => m.Code == "configurator").Released.Should().BeTrue();
    }
}
