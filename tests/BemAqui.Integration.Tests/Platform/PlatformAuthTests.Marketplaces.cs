using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Marketplaces;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>
/// MKT-00b1 CA 3, 10 e 19: Plataforma → Canais de venda. Cadastro do aplicativo do ERP no canal (o segredo nunca volta nem vai à auditoria; a URL de retorno só
/// no host de integrações; sem PKCE no conector, ativo só com a exceção) e "Liberar vendedor" com motivo e 2FA.
/// </summary>
public partial class PlatformAuthTests
{
    private const string MarketplaceApps = "/api/v1/platform/marketplaces";
    private const string MarketplaceSecret = "SEGREDO-PLATAFORMA-CANARIO-7a2c";

    private WebApplicationFactory<Program> MarketplacesFactory => tenancy.Shared("mkt00b1-plataforma", b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new TestConnector("test", "partner_apps"));
        s.AddSingleton<IMarketplaceConnector>(new TestConnector("testnopkce", "partner_apps", "Canal de teste sem PKCE", pkce: false));
    }));

    private static object AppInput(string channel, string status, uint version, string? secret = MarketplaceSecret, string? reason = null, string? totp = null,
        string? redirect = null) => new
        {
            clientId = "cliente-" + channel,
            secret,
            redirectUri = redirect ?? "https://integracoes.bemaquiapp.com.br/oauth/" + channel + "/callback",
            status,
            pkceExceptionReason = reason,
            maxAccessLifetimeSeconds = (int?)null,
            maxRefreshLifetimeSeconds = (int?)null,
            totpCode = totp,
            version,
        };

    [Fact]
    public async Task Cadastro_do_aplicativo_do_canal_guarda_o_segredo_cifrado_e_nunca_o_devolve()
    {
        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: MarketplacesFactory), admin.Cookie);

        // URL de retorno fora do host de integrações: recusada antes do 2FA.
        var foreign = await client.PutAsJsonAsync(MarketplaceApps + "/apps/test", AppInput("test", "Draft", 0, redirect: "https://outro.example/oauth/test/callback"));
        foreign.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Sem o 2FA no ato, nada gravado.
        (await client.PutAsJsonAsync(MarketplaceApps + "/apps/test", AppInput("test", "Draft", 0))).StatusCode.Should().NotBe(HttpStatusCode.OK);

        var saved = await OkAsync(await client.PutAsJsonAsync(MarketplaceApps + "/apps/test", AppInput("test", "Active", 0, totp: await FreshCodeAsync(admin))));
        saved.GetRawText().Should().NotContain(MarketplaceSecret);
        saved.GetProperty("secretConfigured").GetBoolean().Should().BeTrue();
        var list = await client.GetStringAsync(MarketplaceApps + "/apps");
        list.Should().Contain("cliente-test").And.NotContain(MarketplaceSecret);

        var row = await MarketplacesCatalogAsync(db => db.MarketplaceApps.AsNoTracking().SingleAsync(a => a.Channel == "test"));
        row.CredentialsCipher.Should().NotBeNullOrEmpty().And.NotContain(MarketplaceSecret);
        row.Status.Should().Be(MarketplaceAppStatus.Active);
        var audit = await MarketplacesCatalogAsync(db => db.AuditEntries.AsNoTracking().Where(e => e.Entity == "MarketplaceApp" && e.EntityId == "test").ToListAsync());
        audit.Should().NotBeEmpty().And.OnlyContain(e => !e.Changes.Contains(MarketplaceSecret, StringComparison.Ordinal));

        // Conector sem PKCE: ativo só com a exceção registrada (motivo).
        var refused = await client.PutAsJsonAsync(MarketplaceApps + "/apps/testnopkce", AppInput("testnopkce", "Active", 0));
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(refused)).Should().Be("marketplace_app_not_ready");
        await OkAsync(await client.PutAsJsonAsync(MarketplaceApps + "/apps/testnopkce",
            AppInput("testnopkce", "Active", 0, reason: "O canal não oferece PKCE nesta API.", totp: await FreshCodeAsync(admin))));
    }

    [Fact]
    public async Task Liberar_vendedor_pede_motivo_e_2FA_solta_o_indice_e_desconecta_a_conta_antiga()
    {
        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: MarketplacesFactory), admin.Cookie);
        var seller = "L" + Guid.NewGuid().ToString("N")[..12];
        var tenantId = tenancy.TenantA.Id;

        // O TenantA é compartilhado com outros testes: este cria o seu próprio Proprietário, com e-mail conhecido, para o aviso não depender do estado alheio.
        var ownerEmail = "mkt00b1" + Guid.NewGuid().ToString("N")[..10] + "@teste.com";
        var (ownerId, _) = await tenancy.SeedUserAsync(tenancy.TenantA, ownerEmail);

        // Conta conectada no tenant A, com token, e a entrada no índice (como o "Conectar" deixa).
        var accountId = Guid.CreateVersion7();
        var info = (await MarketplacesFactory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenantId))!;
        await using (var scope = await MarketplacesFactory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var identity = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            identity.UserGroups.Add(new UserGroup { UserId = ownerId, GroupId = await identity.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await identity.SaveChangesAsync();
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.ChannelAccounts.Add(ChannelAccount.Connect("test", seller, "Loja Teste", null, now, "teste", accountId).Value!);
            db.ChannelAccountTokens.Add(ChannelAccountToken.Create(accountId, "cifrado", "cifrado", now.AddHours(6), null, null, now));
            await db.SaveChangesAsync();
        }

        await MarketplacesCatalogAsync(async db =>
        {
            db.MarketplaceSellerIndex.Add(new MarketplaceSellerIndexEntry
            {
                Channel = "test", SellerId = seller, TenantId = tenantId, AccountId = accountId, Status = MarketplaceSellerStatus.Active,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        var lookup = await OkAsync(await client.GetAsync($"{MarketplaceApps}/sellers?channel=test&sellerId={seller}"));
        lookup.GetProperty("tenantKey").GetString().Should().Be(tenancy.TenantA.Key);

        // Sem motivo: recusado antes do 2FA; sem 2FA: nada muda.
        (await client.PostAsJsonAsync(MarketplaceApps + "/sellers/release", new { channel = "test", sellerId = seller, reason = "curto", totpCode = (string?)null }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PostAsJsonAsync(MarketplaceApps + "/sellers/release", new { channel = "test", sellerId = seller, reason = "Pedido do titular pelo suporte.", totpCode = "000000" }))
            .StatusCode.Should().NotBe(HttpStatusCode.OK);
        await ResetStepUpFailuresAsync(admin.Email);
        (await MarketplacesCatalogAsync(db => db.MarketplaceSellerIndex.AnyAsync(s => s.SellerId == seller && s.Status == MarketplaceSellerStatus.Active))).Should().BeTrue();

        var released = await OkAsync(await client.PostAsJsonAsync(MarketplaceApps + "/sellers/release",
            new { channel = "test", sellerId = seller, reason = "Pedido do titular pelo suporte.", totpCode = await FreshCodeAsync(admin) }));
        released.GetProperty("accountReleased").GetBoolean().Should().BeTrue();
        (await MarketplacesCatalogAsync(db => db.MarketplaceSellerIndex.AnyAsync(s => s.SellerId == seller && s.Status == MarketplaceSellerStatus.Active))).Should().BeFalse();
        var audit = await MarketplacesCatalogAsync(db => db.AuditEntries.AsNoTracking().Where(e => e.Action == "MarketplaceSellerReleased" && e.EntityId == "test:" + seller).ToListAsync());
        audit.Should().ContainSingle().Which.Changes.Should().Contain("Pedido do titular");

        await using (var scope = await MarketplacesFactory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            (await db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId)).Status.Should().Be(ChannelAccountStatus.Disconnected);
            (await db.ChannelAccountTokens.AnyAsync(t => t.Id == accountId)).Should().BeFalse();
            (await db.EmailLogs.AsNoTracking().Where(m => m.Template == "marketplace-seller-released" && m.To == ownerEmail).Select(m => m.Model).ToListAsync())
                .Should().Contain(m => m.Contains("Loja Teste", StringComparison.Ordinal)).And.OnlyContain(m => !m.Contains("Pedido do titular", StringComparison.Ordinal));
        }
    }

    private async Task<T> MarketplacesCatalogAsync<T>(Func<CatalogDbContext, Task<T>> query)
    {
        await using var scope = MarketplacesFactory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
    }
}
