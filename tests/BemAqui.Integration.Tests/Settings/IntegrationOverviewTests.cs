using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>
/// ITG-02, Central de integrações (<c>GET /api/v1/settings/integrations/overview</c>): situação calculada do dado (Inter vencendo em primeiro), sem segredo,
/// ação só para quem edita (CA 6), módulo no perfil e fora do plano com cadeado e oculto fora (CA 1, ADR 0046), falha parcial de uma fonte e o item na pauta (CA 7).
/// Cada teste usa um tenant próprio.
/// </summary>
public class IntegrationOverviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Overview = "/api/v1/settings/integrations/overview";
    private const string Secret = "cifra-de-teste-nao-sai";
    private const string Subject = "CN=Titular Secreto";

    private sealed record Workspace(Tenant Tenant, string Host);

    private async Task<(Workspace Space, HttpClient Owner)> SpaceAsync()
    {
        var key = "central-" + Guid.NewGuid().ToString("N")[..8];
        var space = new Workspace(await tenancy.ProvisionAsync(key, "Central " + key, key + ".localhost"), key + ".localhost");
        var owner = await ActorAsync(space, Group.OwnerSeedKey);
        return (space, owner);
    }

    private async Task<AsyncServiceScope> ScopeAsync(Workspace space)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(space.Tenant.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>Usuário num grupo do seed ou num grupo próprio com a leitura das Configurações e, se pedido, a leitura de outros módulos (habilitados no grupo).</summary>
    private async Task<HttpClient> ActorAsync(Workspace space, string? seedKey, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? factory = null,
        bool canEdit = false, params string[] viewModules)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(space.Tenant, "c" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(space))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (seedKey is not null)
            {
                groupId = await db.Groups.Where(g => g.SeedKey == seedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var custom = new Group { Name = "Só vê configurações " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(custom);
                db.GroupModules.Add(new GroupModule { GroupId = custom.Id, ModuleCode = "settings", Enabled = true });
                db.GroupPermissions.Add(new GroupGrant { GroupId = custom.Id, ModuleCode = "settings", Action = "view" });
                if (canEdit)
                {
                    db.GroupPermissions.Add(new GroupGrant { GroupId = custom.Id, ModuleCode = "settings", Action = "edit" });
                }

                foreach (var module in viewModules)
                {
                    db.GroupModules.Add(new GroupModule { GroupId = custom.Id, ModuleCode = module, Enabled = true });
                    db.GroupPermissions.Add(new GroupGrant { GroupId = custom.Id, ModuleCode = module, Action = "view" });
                }

                groupId = custom.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = (factory ?? tenancy.Factory).CreateClient();
        client.DefaultRequestHeaders.Host = space.Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(space.Tenant.Id, space.Host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Conta 077 em Produção, testada, com o certificado vencendo em <paramref name="certificateDays"/> dias.</summary>
    private async Task SeedInterAsync(Workspace space, int certificateDays)
    {
        await using var scope = await ScopeAsync(space);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var now = DateTimeOffset.UtcNow;
        var account = new BankAccount { Name = "Inter Matriz", Kind = BankAccountKind.Bank, BankCode = "077", IsActive = true, CreatedAt = now };
        db.Set<BankAccount>().Add(account);
        var bank = BankIntegration.For(account.Id);
        bank.Environment = BankEnvironment.Production;
        bank.Configure(new BankIntegrationSecrets(Secret, "fim9", Secret, Secret, Secret, null), new BankCertificateInfo(BankCertificateFormat.Pem, now.AddDays(certificateDays).AddHours(1), "ab12", Subject),
            null, null, now);
        db.Set<BankIntegration>().Add(bank);
        await db.SaveChangesAsync();
    }

    private static async Task<JsonElement> OverviewAsync(HttpClient client)
    {
        var response = await client.GetAsync(Overview);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl?.NoStore.Should().BeTrue();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<JsonElement> Cards(JsonElement view) => [.. view.GetProperty("cards").EnumerateArray()];

    private static JsonElement? Card(JsonElement view, string key) =>
        Cards(view).Where(c => c.GetProperty("key").GetString() == key).Select(c => (JsonElement?)c).FirstOrDefault();

    [Fact]
    public async Task Inter_vencendo_vem_primeiro_sem_segredo_com_acao_e_entra_na_pauta()
    {
        var (space, owner) = await SpaceAsync();
        await SeedInterAsync(space, certificateDays: 10);

        var view = await OverviewAsync(owner);

        var raw = view.GetRawText();
        raw.Should().NotContain(Secret).And.NotContain(Subject).And.NotContain("fim9").And.NotContain("ab12");
        view.GetProperty("canAct").GetBoolean().Should().BeTrue();
        var inter = Cards(view)[0];
        inter.GetProperty("key").GetString().Should().Be(IntegrationCatalog.Inter, "o alerta vem antes do que ainda não começou");
        inter.GetProperty("tone").GetString().Should().Be("Warning");
        inter.GetProperty("label").GetString().Should().Be("Certificado vence em 10 dias");
        inter.GetProperty("summary").GetString().Should().Be("1 conta · 1 vencendo");
        inter.GetProperty("action").GetProperty("label").GetString().Should().Be("Trocar credenciais");
        inter.GetProperty("action").GetProperty("link").GetString().Should().EndWith("?acao=trocar");
        Card(view, IntegrationCatalog.Fiscal)!.Value.GetProperty("tone").GetString().Should().Be("NotStarted");
        Card(view, IntegrationCatalog.Conecta).Should().BeNull("o Conecta está fora de todos os perfis: oculto, nem com cadeado");

        var agenda = await owner.GetFromJsonAsync<JsonElement>("/api/v1/me/agenda");
        var stalled = agenda.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("category").GetString() == "settings.integrations_stalled");
        stalled.GetProperty("count").GetInt32().Should().Be(1);
        stalled.GetProperty("entries")[0].GetProperty("link").GetString().Should().EndWith("?acao=trocar");
        agenda.GetProperty("failures").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Quem_so_ve_configuracoes_ve_a_situacao_sem_botao_nem_pauta()
    {
        var (space, _) = await SpaceAsync();
        await SeedInterAsync(space, certificateDays: -1);
        var viewer = await ActorAsync(space, null, null, false, "finance");

        var view = await OverviewAsync(viewer);

        view.GetProperty("canAct").GetBoolean().Should().BeFalse();
        var inter = Card(view, IntegrationCatalog.Inter)!.Value;
        inter.GetProperty("tone").GetString().Should().Be("Critical");
        inter.GetProperty("action").ValueKind.Should().Be(JsonValueKind.Null, "CA 6: ação só de quem edita as Configurações");
        var agenda = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/me/agenda");
        agenda.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("category").GetString() == "settings.integrations_stalled");
    }

    /// <summary>
    /// Camada 2 por cartão (revisão de segurança): <c>settings.view</c> sem o Financeiro em nenhum grupo não recebe o cartão do Inter, nem depois de o
    /// Proprietário ter enchido o cache do tenant (o filtro por usuário roda depois do cache).
    /// </summary>
    [Fact]
    public async Task Settings_view_sem_o_modulo_financeiro_no_grupo_nao_recebe_o_cartao_do_Inter()
    {
        var (space, owner) = await SpaceAsync();
        await SeedInterAsync(space, certificateDays: 10);
        Card(await OverviewAsync(owner), IntegrationCatalog.Inter).Should().NotBeNull("o Proprietário vê e o resultado do Inter fica no cache do tenant");
        var viewer = await ActorAsync(space, null);

        var view = await OverviewAsync(viewer);

        Card(view, IntegrationCatalog.Inter).Should().BeNull("o módulo finance não está habilitado em nenhum grupo do usuário");
        Card(view, IntegrationCatalog.Fiscal).Should().BeNull("o módulo fiscal também não");
        Card(view, IntegrationCatalog.Events)!.Value.GetProperty("state").GetString().Should().Be("Ready", "o cartão das Configurações continua");
    }

    [Fact]
    public async Task Modulo_fora_do_plano_vira_cadeado_e_uma_fonte_que_falha_nao_derruba_as_outras()
    {
        var (space, _) = await SpaceAsync();
        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().TenantModules.Where(m => m.TenantId == space.Tenant.Id && m.ModuleCode == "fiscal")
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Enabled, false));
        }

        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        await using var factory = tenancy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            var events = s.Single(d => d.ServiceType == typeof(IIntegrationStatusSource) && d.ImplementationType == typeof(WebhookIntegrationStatusSource));
            s.Remove(events);
            s.AddScoped<IIntegrationStatusSource, BrokenEventsSource>();
        }));
        var owner = await ActorAsync(space, Group.OwnerSeedKey, factory);

        var view = await OverviewAsync(owner);

        var fiscal = Card(view, IntegrationCatalog.Fiscal)!.Value;
        fiscal.GetProperty("state").GetString().Should().Be("Locked");
        fiscal.GetProperty("nextStep").GetString().Should().Be("Funcionalidade não liberada nessa versão do sistema.");
        Cards(view)[^1].GetProperty("key").GetString().Should().Be(IntegrationCatalog.Fiscal, "o cadeado vem por último");
        var events = Card(view, IntegrationCatalog.Events)!.Value;
        events.GetProperty("state").GetString().Should().Be("Failed");
        events.GetProperty("nextStep").GetString().Should().Be(IntegrationOverviewRules.FailureMessage("Eventos recebidos"));
        Card(view, IntegrationCatalog.Inter)!.Value.GetProperty("state").GetString().Should().Be("Ready", "as outras fontes respondem");
    }

    private sealed class BrokenEventsSource : IIntegrationStatusSource
    {
        public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.Events];

        public Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("fonte de teste fora do ar");
    }

    [Fact]
    public async Task Modulo_oculto_nao_gera_cartao_nenhum()
    {
        var (_, owner) = await SpaceAsync();

        var view = await OverviewAsync(owner);

        foreach (var key in new[] { IntegrationCatalog.Conecta, IntegrationCatalog.WhatsApp, IntegrationCatalog.PartnerApps, IntegrationCatalog.Channels })
        {
            Card(view, key).Should().BeNull("módulo fora de todos os perfis do tenant fica oculto: nem cartão, nem cadeado (ADR 0046)");
        }
    }

    [Fact]
    public async Task Quem_nao_tem_a_leitura_propria_do_cartao_nao_o_ve()
    {
        var (space, owner) = await SpaceAsync();
        // O cartão dos canais pede marketplaces.view; o Proprietário tem, quem só lê as Configurações não.
        await ReleaseAsync(space, "marketplaces");
        var viewer = await ActorAsync(space, null);

        Card(await OverviewAsync(owner), IntegrationCatalog.Channels).Should().NotBeNull("o Proprietário tem marketplaces.view");
        Card(await OverviewAsync(viewer), IntegrationCatalog.Channels).Should().BeNull("sem marketplaces.view o cartão nem chega à resposta");
    }

    private async Task ReleaseAsync(Workspace space, string module)
    {
        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(space.Tenant.Id, [new ModuleReleaseChange(module, true)], null, null)).IsSuccess.Should().BeTrue();
        }

        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    [Fact]
    public async Task Abrir_a_central_nao_cria_a_linha_do_conecta()
    {
        var (space, owner) = await SpaceAsync();
        await ReleaseAsync(space, ModuleCatalog.ConectaCode);
        var conecta = tenancy.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Integration.IAppDefinitions>().Conecta.ClientId;
        await using (var scope = await ScopeAsync(space))
        {
            await scope.ServiceProvider.GetRequiredService<TenantDbContext>().Set<ConnectedApp>().Where(a => a.ClientId == conecta).ExecuteDeleteAsync();
        }

        var card = Card(await OverviewAsync(owner), IntegrationCatalog.Conecta);

        card.Should().NotBeNull("o Conecta está liberado e o Proprietário o lê");
        card!.Value.GetProperty("label").GetString().Should().Be("Não conectado");
        await using var check = await ScopeAsync(space);
        (await check.ServiceProvider.GetRequiredService<TenantDbContext>().Set<ConnectedApp>().CountAsync(a => a.ClientId == conecta)).Should().Be(0, "GET nunca grava");
    }

    private WebApplicationFactory<Program> FactoryWithReleaseAction() => tenancy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.RemoveAll<IIntegrationStatusSource>();
        s.AddScoped<IIntegrationStatusSource, ReleaseActionSource>();
    }));

    private static JsonElement InterCard(JsonElement view) => Card(view, IntegrationCatalog.Inter)!.Value;

    [Fact]
    public async Task Pedir_liberacao_e_so_do_proprietario()
    {
        var (space, _) = await SpaceAsync();
        await using var factory = FactoryWithReleaseAction();
        var owner = await ActorAsync(space, Group.OwnerSeedKey, factory);
        var editor = await ActorAsync(space, null, factory, true, "finance");

        var asOwner = InterCard(await OverviewAsync(owner));
        var asEditor = InterCard(await OverviewAsync(editor));

        asOwner.GetProperty("action").GetProperty("label").GetString().Should().Be("Pedir liberação");
        (await OverviewAsync(editor)).GetProperty("canAct").GetBoolean().Should().BeTrue();
        asEditor.GetProperty("action").ValueKind.Should().Be(JsonValueKind.Null, "tem settings.edit, mas pedir liberação é só do Proprietário");
    }

    [Fact]
    public async Task Empresa_de_teste_nao_recebe_o_pedido_de_liberacao()
    {
        const string Suffix = "sandbox.localhost";
        var factory = tenancy.Shared("itg02-sandbox", b => b
            .UseSetting("Platform:Sandbox:Enabled", "true")
            .UseSetting("Platform:Sandbox:HostSuffix", Suffix)
            .UseSetting("Platform:Sandbox:MaxTenants", "200")
            .ConfigureTestServices(s =>
            {
                s.RemoveAll<IIntegrationStatusSource>();
                s.AddScoped<IIntegrationStatusSource, ReleaseActionSource>();
            }));
        var key = "sbx-" + Guid.NewGuid().ToString("N")[..10];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Provisioning.ProvisioningService>()
                .ProvisionAsync(new BemAqui.Platform.Application.Provisioning.ProvisionRequest(key, "Parceiro X", null, string.Empty, "dev@parceiro.test", null, Sandbox: true));
            result.Success.Should().BeTrue(result.Error);
        }

        var space = new Workspace(await tenancy.FindAsync(key), key + "." + Suffix);
        var owner = await ActorAsync(space, Group.OwnerSeedKey, factory);

        var view = await OverviewAsync(owner);

        view.GetProperty("simulated").GetBoolean().Should().BeTrue();
        InterCard(view).GetProperty("action").ValueKind.Should().Be(JsonValueKind.Null, "empresa de teste não pede liberação");
    }

    private sealed class ReleaseActionSource : IIntegrationStatusSource
    {
        public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.Inter];

        public Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IntegrationStatus>>([new IntegrationStatus(IntegrationCatalog.Inter, IntegrationTone.Info, "Aguardando liberação", "Peça a liberação.", null,
                new IntegrationAction("Pedir liberação", "/app/configuracoes/integracoes/inter", OwnerOnly: true, RequestsRelease: true), [], [], [])]);
    }
}
