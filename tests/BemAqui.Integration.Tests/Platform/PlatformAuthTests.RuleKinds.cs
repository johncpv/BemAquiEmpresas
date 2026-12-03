using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Application.Modules;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>CFG-01c CA 30: <c>GET /configurator/rule-kinds</c> é conteúdo estático do produto atrás do módulo liberado e de <c>configurator.view</c>.</summary>
public partial class PlatformAuthTests
{
    [Fact]
    public async Task Rule_kinds_so_responde_com_o_modulo_liberado_e_traz_a_descricao_estatica_com_cache()
    {
        const string host = "config-regras.localhost";
        var tenant = await tenancy.ProvisionAsync("config-regras", "Fábrica Configurador Regras Ltda", host);
        var owner = await ActorAsync(tenant, host, Group.OwnerSeedKey);

        // Módulo não liberado: 403 module_not_released, sem vazar a descrição.
        var blocked = await owner.GetAsync("/api/v1/configurator/rule-kinds");
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("module_not_released");

        await CatalogScopeAsync(async sp =>
        {
            (await sp.GetRequiredService<TenantModuleService>().SaveAsync(tenant.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
            sp.GetRequiredService<ITenantResolver>().Invalidate();
            return 0;
        });

        var response = await owner.GetAsync("/api/v1/configurator/rule-kinds");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.MaxAge.Should().BeGreaterThan(TimeSpan.Zero);
        response.Headers.CacheControl.Private.Should().BeTrue();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var sites = body.GetProperty("sites").EnumerateArray().ToDictionary(s => s.GetProperty("site").GetString()!, s => s.GetProperty("kinds"));
        sites.Keys.Should().Equal("calculation", "quantity", "item", "product", "condition", "check");
        var quantity = sites["quantity"].EnumerateArray().First(k => k.GetProperty("kind").GetString() == "PerUnit");
        quantity.GetProperty("version").GetInt32().Should().Be(1);
        quantity.GetProperty("name").GetString().Should().Be("Uma por…");
        quantity.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("base", "multiplier");

        // Sem nenhum dado do tenant: o corpo é o mesmo para qualquer um.
        var again = await (await owner.GetAsync("/api/v1/configurator/rule-kinds")).Content.ReadAsStringAsync();
        again.Should().Be(await response.Content.ReadAsStringAsync());
    }
}
