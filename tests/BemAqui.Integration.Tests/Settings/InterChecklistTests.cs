using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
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
/// ITG-03, checklist guiado do Banco Inter: anotar e desfazer um passo de fora (com auditoria e refletido na Central), data futura e passo de dentro
/// recusados (422), conta que não é do Inter ou de outro tenant (404, IDOR) e a anotação "sem conta" adotada pela primeira conta do Inter.
/// </summary>
public class InterChecklistTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Overview = "/api/v1/settings/integrations/overview";
    private const string Steps = "/api/v1/settings/integrations/inter/outside-steps/";

    private sealed record Workspace(Tenant Tenant, string Host);

    private async Task<(Workspace Space, HttpClient Owner)> SpaceAsync()
    {
        var key = "itg03-" + Guid.NewGuid().ToString("N")[..8];
        var space = new Workspace(await tenancy.ProvisionAsync(key, "Checklist " + key, key + ".localhost"), key + ".localhost");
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

    private async Task<Guid> AccountAsync(Workspace space, string bankCode = "077", string name = "Inter Matriz")
    {
        await using var scope = await ScopeAsync(space);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var account = new BankAccount { Name = name, Kind = BankAccountKind.Bank, BankCode = bankCode, IsActive = true, CreatedAt = DateTimeOffset.UtcNow };
        db.Set<BankAccount>().Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, string step, Guid? account, DateOnly doneOn) =>
        client.PutAsJsonAsync(Steps + step, new { bankAccountId = account, doneOn = doneOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });

    private static async Task<JsonElement> InterAsync(HttpClient client)
    {
        var view = await client.GetFromJsonAsync<JsonElement>(Overview);
        return view.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("key").GetString() == IntegrationCatalog.Inter);
    }

    private static JsonElement Step(JsonElement steps, string code) => steps.EnumerateArray().Single(s => s.GetProperty("code").GetString() == code);

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    [Fact]
    public async Task Anotar_e_desfazer_o_pedido_com_auditoria_e_reflexo_na_Central()
    {
        var (space, owner) = await SpaceAsync();
        var account = await AccountAsync(space);
        var requested = Today.AddDays(-3);

        var marked = await MarkAsync(owner, IntegrationCatalog.InterBankRequest, account, requested);

        marked.StatusCode.Should().Be(HttpStatusCode.OK, await marked.Content.ReadAsStringAsync());
        var card = await InterAsync(owner);
        var item = card.GetProperty("items")[0];
        item.GetProperty("subjectId").GetGuid().Should().Be(account);
        var steps = card.GetProperty("steps");
        Step(steps, IntegrationCatalog.InterBankRequest).GetProperty("doneOn").GetString().Should().Be(requested.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Step(steps, IntegrationCatalog.InterBankApproval).GetProperty("wait").GetProperty("limit").GetInt32().Should().Be(30);
        card.GetProperty("label").GetString().Should().Be("Aguardando o Inter", "a gravação invalida o cache da Central");

        (await owner.DeleteAsync(Steps + IntegrationCatalog.InterBankRequest + "?bankAccountId=" + account)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Step((await InterAsync(owner)).GetProperty("steps"), IntegrationCatalog.InterBankRequest).GetProperty("done").GetBoolean().Should().BeFalse();
        (await owner.DeleteAsync(Steps + IntegrationCatalog.InterBankRequest + "?bankAccountId=" + account)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = await ScopeAsync(space);
        var audit = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().AuditEntries.AsNoTracking()
            .Where(a => a.Entity == nameof(IntegrationOutsideStep)).Select(a => new { a.Action, a.EntityId }).ToListAsync();
        audit.Should().HaveCount(2, "anotar e desfazer ficam na auditoria");

        // O histórico da anotação responde (entidade registrada no módulo Configurações), com anotar e desfazer.
        var history = await owner.GetAsync($"/api/v1/audit/{nameof(IntegrationOutsideStep)}/{audit[0].EntityId}");
        history.StatusCode.Should().Be(HttpStatusCode.OK, await history.Content.ReadAsStringAsync());
        (await history.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Data_futura_e_passo_de_dentro_sao_recusados()
    {
        var (space, owner) = await SpaceAsync();
        var account = await AccountAsync(space);

        var future = await MarkAsync(owner, IntegrationCatalog.InterBankRequest, account, Today.AddDays(1));
        var inside = await MarkAsync(owner, "credentials", account, Today);
        var unknown = await MarkAsync(owner, "qualquer", account, Today);

        future.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await future.Content.ReadAsStringAsync()).Should().Contain("A data não pode ser futura.");
        inside.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        unknown.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await MarkAsync(owner, IntegrationCatalog.InterBankRequest, null, Today)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "com conta do Inter cadastrada, a anotação é por conta");
    }

    /// <summary>IDOR: conta de outro banco do mesmo tenant e conta 077 de outro tenant respondem 404, sem gravar nada.</summary>
    [Fact]
    public async Task Conta_que_nao_e_do_Inter_ou_de_outro_tenant_responde_404()
    {
        var (space, owner) = await SpaceAsync();
        var (other, _) = await SpaceAsync();
        var otherBank = await AccountAsync(space, "001", "Outro banco");
        var foreign = await AccountAsync(other);

        (await MarkAsync(owner, IntegrationCatalog.InterBankRequest, otherBank, Today)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MarkAsync(owner, IntegrationCatalog.InterBankRequest, foreign, Today)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync(Steps + IntegrationCatalog.InterBankRequest + "?bankAccountId=" + foreign)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = await ScopeAsync(space);
        (await scope.ServiceProvider.GetRequiredService<TenantDbContext>().IntegrationOutsideSteps.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Anotacao_sem_conta_e_adotada_pela_primeira_conta_do_Inter()
    {
        var (space, owner) = await SpaceAsync();
        var requested = Today.AddDays(-2);

        (await MarkAsync(owner, IntegrationCatalog.InterBankRequest, null, requested)).StatusCode.Should().Be(HttpStatusCode.OK);
        var empty = await InterAsync(owner);
        empty.GetProperty("label").GetString().Should().Be("Sem conta do Inter");
        Step(empty.GetProperty("steps"), IntegrationCatalog.InterBankRequest).GetProperty("done").GetBoolean().Should().BeTrue();

        var account = await AccountAsync(space);
        await AccountAsync(space, name: "Inter Filial");
        await using (var scope = await ScopeAsync(space))
        {
            scope.ServiceProvider.GetRequiredService<IIntegrationOverviewCache>().Invalidate(space.Tenant.Id);
        }

        var card = await InterAsync(owner);
        var first = card.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("subjectId").GetGuid() == account);
        Step(first.GetProperty("steps"), IntegrationCatalog.InterBankRequest).GetProperty("doneOn").GetString()
            .Should().Be(requested.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "a primeira conta do Inter adota a anotação");
        var second = card.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("subjectId").GetGuid() != account);
        Step(second.GetProperty("steps"), IntegrationCatalog.InterBankRequest).GetProperty("done").GetBoolean().Should().BeFalse();

        (await MarkAsync(owner, IntegrationCatalog.InterBankApproval, account, Today)).StatusCode.Should().Be(HttpStatusCode.OK);
        await using var check = await ScopeAsync(space);
        (await check.ServiceProvider.GetRequiredService<TenantDbContext>().IntegrationOutsideSteps.CountAsync(s => s.BankAccountId == null))
            .Should().Be(0, "a gravação por conta grava a adoção");
    }
}
