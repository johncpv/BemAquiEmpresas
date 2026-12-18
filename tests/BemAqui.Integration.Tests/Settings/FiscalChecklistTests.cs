using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>
/// ITG-04, checklist guiado do fiscal: anotar e desfazer um passo de fora (com auditoria, histórico e reflexo na Central), passo de dentro, passo desconhecido
/// e data inválida recusados (422), anotações simultâneas sem 500 (409 ou a mesma anotação, nunca duas linhas) e quantos campos faltam conferir com a contadora.
/// </summary>
public class FiscalChecklistTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Overview = "/api/v1/settings/integrations/overview";
    private const string Steps = "/api/v1/settings/integrations/fiscal/outside-steps/";

    private sealed record Workspace(Tenant Tenant, string Host);

    private async Task<(Workspace Space, HttpClient Owner)> SpaceAsync()
    {
        var key = "itg04-" + Guid.NewGuid().ToString("N")[..8];
        var space = new Workspace(await tenancy.ProvisionAsync(key, "Fiscal " + key, key + ".localhost"), key + ".localhost");
        var (id, stamp) = await tenancy.SeedUserAsync(space.Tenant, "o" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(space))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var owner = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = owner });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = space.Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(space.Tenant.Id, space.Host, userId: id, stamp: stamp));
        return (space, client);
    }

    private async Task<AsyncServiceScope> ScopeAsync(Workspace space)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(space.Tenant.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, string step, DateOnly? doneOn) =>
        client.PutAsJsonAsync(Steps + step, new { doneOn = doneOn is { } d ? Iso(d) : null });

    private static async Task<JsonElement> FiscalAsync(HttpClient client)
    {
        var view = await client.GetFromJsonAsync<JsonElement>(Overview);
        return view.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("key").GetString() == IntegrationCatalog.Fiscal);
    }

    private static JsonElement Step(JsonElement card, string code) =>
        card.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("code").GetString() == code);

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    [Fact]
    public async Task Anotar_e_desfazer_com_auditoria_historico_e_reflexo_na_Central()
    {
        var (space, owner) = await SpaceAsync();
        var bought = Today.AddDays(-4);
        Step(await FiscalAsync(owner), IntegrationCatalog.FiscalCertificateBought).GetProperty("done").GetBoolean().Should().BeFalse();

        var marked = await MarkAsync(owner, IntegrationCatalog.FiscalCertificateBought, bought);

        marked.StatusCode.Should().Be(HttpStatusCode.OK, await marked.Content.ReadAsStringAsync());
        var step = Step(await FiscalAsync(owner), IntegrationCatalog.FiscalCertificateBought);
        step.GetProperty("done").GetBoolean().Should().BeTrue("a gravação invalida o cache da Central");
        step.GetProperty("doneOn").GetString().Should().Be(Iso(bought));
        (await MarkAsync(owner, IntegrationCatalog.FiscalCertificateBought, Today)).StatusCode.Should().Be(HttpStatusCode.OK, "corrigir a data atualiza a mesma anotação");

        (await owner.DeleteAsync(Steps + IntegrationCatalog.FiscalCertificateBought)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Step(await FiscalAsync(owner), IntegrationCatalog.FiscalCertificateBought).GetProperty("done").GetBoolean().Should().BeFalse();
        (await owner.DeleteAsync(Steps + IntegrationCatalog.FiscalCertificateBought)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = await ScopeAsync(space);
        var audit = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().AuditEntries.AsNoTracking()
            .Where(a => a.Entity == nameof(FiscalOutsideStep)).Select(a => a.EntityId).ToListAsync();
        audit.Should().HaveCount(3, "anotar, corrigir e desfazer ficam na auditoria");

        // O histórico da anotação responde (entidade registrada no módulo Configurações).
        var history = await owner.GetAsync($"/api/v1/audit/{nameof(FiscalOutsideStep)}/{audit[0]}");
        history.StatusCode.Should().Be(HttpStatusCode.OK, await history.Content.ReadAsStringAsync());
        (await history.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task Passo_de_dentro_desconhecido_e_data_invalida_sao_recusados()
    {
        var (space, owner) = await SpaceAsync();

        var inside = await MarkAsync(owner, "connection", Today);
        var unknown = await MarkAsync(owner, "qualquer", Today);
        var future = await MarkAsync(owner, IntegrationCatalog.FiscalCnae, Today.AddDays(1));
        var old = await MarkAsync(owner, IntegrationCatalog.FiscalCnae, Today.AddDays(-367));
        var missing = await MarkAsync(owner, IntegrationCatalog.FiscalCnae, null);

        inside.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        unknown.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.DeleteAsync(Steps + "first_invoice")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        future.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await future.Content.ReadAsStringAsync()).Should().Contain("A data não pode ser futura.");
        old.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        missing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await using var scope = await ScopeAsync(space);
        (await scope.ServiceProvider.GetRequiredService<TenantDbContext>().FiscalOutsideSteps.CountAsync()).Should().Be(0);
    }

    /// <summary>Duas telas anotando o mesmo passo ao mesmo tempo: nenhuma 500 (a perdedora recebe 409) e uma linha só (índice único).</summary>
    [Fact]
    public async Task Anotacoes_simultaneas_respondem_409_sem_duplicar()
    {
        var (space, owner) = await SpaceAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => MarkAsync(owner, IntegrationCatalog.FiscalCityHall, Today)));

        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.OK || s == HttpStatusCode.Conflict);
        foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            (await conflict.Content.ReadAsStringAsync()).Should().Contain("acabou de ser anotado ou desfeito em outra tela");
        }

        await using var scope = await ScopeAsync(space);
        (await scope.ServiceProvider.GetRequiredService<TenantDbContext>().FiscalOutsideSteps.CountAsync()).Should().Be(1);
    }

    /// <summary>CA 2: o passo da contadora e o dos campos conferidos dizem quantos campos faltam, pela mesma conferência de Configurações → Fiscal.</summary>
    [Fact]
    public async Task Passo_da_contadora_mostra_quantos_campos_faltam_conferir()
    {
        var (space, owner) = await SpaceAsync();
        var before = Step(await FiscalAsync(owner), IntegrationCatalog.FiscalAccountant);
        var pending = before.GetProperty("pending").GetInt32();
        pending.Should().BeGreaterThan(2).And.BeLessThanOrEqualTo(FiscalSettingKeys.All.Count, "empresa nova: quase nada conferido");
        before.GetProperty("done").GetBoolean().Should().BeFalse("sem anotação e com campos a conferir");
        Step(await FiscalAsync(owner), "emitter_key").GetProperty("who").GetString().Should().Be(IntegrationCatalog.BemAquiSupport);

        var confirmed = await owner.PostAsJsonAsync("/api/v1/fiscal/settings/confirmations", new { keys = new[] { "regime", "crt" } });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        await using (var scope = await ScopeAsync(space))
        {
            scope.ServiceProvider.GetRequiredService<IIntegrationOverviewCache>().Invalidate(space.Tenant.Id);
        }

        var card = await FiscalAsync(owner);
        Step(card, IntegrationCatalog.FiscalAccountant).GetProperty("pending").GetInt32().Should().Be(pending - 2);
        var fields = Step(card, "settings_confirmed");
        fields.GetProperty("done").GetBoolean().Should().BeFalse();
        fields.GetProperty("note").GetString().Should().StartWith("Faltam " + (pending - 2).ToString(CultureInfo.InvariantCulture) + " campos a conferir com a contadora");
    }
}
