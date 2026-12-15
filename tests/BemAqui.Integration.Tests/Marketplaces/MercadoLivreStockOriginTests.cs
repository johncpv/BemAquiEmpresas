using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Estado da classe: módulo do canal liberado só na empresa A, uma vez por fixture.</summary>
public sealed class MercadoLivreStockOriginState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool Ready { get; set; }
}

/// <summary>
/// MKT-01d com o banco real: o parâmetro "Origem do estoque" da conta (CA 5 e 14). Aparece só com anúncio de estoque por origem; a forma é conferida pelo conector;
/// vazio tira; versão velha é 409; canal desligado é só leitura; escolher a origem pede a conferência da conta e solta só a recusa por falta da origem.
/// </summary>
public class MercadoLivreStockOriginTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private MercadoLivreStockOriginState State => tenancy.State<MercadoLivreStockOriginState>();

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(MercadoLivreStockOriginTests), _ => { });

    private async Task ReadyAsync()
    {
        await State.Gate.WaitAsync();
        try
        {
            if (State.Ready)
            {
                return;
            }

            foreach (var (tenant, channel) in new[] { (A, true), (B, false) })
            {
                await using var scope = Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(
                    tenant.Id, [new ModuleReleaseChange("marketplaces", true), new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, channel)], null, null)).IsSuccess.Should().BeTrue();
            }

            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            State.Ready = true;
        }
        finally
        {
            State.Gate.Release();
        }
    }

    private async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> WithDbAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task<T> WithServiceAsync<T>(Tenant tenant, Func<ChannelAccountService, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<ChannelAccountService>());
    }

    private async Task<Guid> AccountAsync(Tenant tenant, bool publishStock = false)
    {
        await ReadyAsync();
        return await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(MercadoLivreConnector.ChannelCode, FakeMercadoLivre.NewSeller(), "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            db.ChannelAccounts.Add(account);
            if (publishStock)
            {
                db.Entry(account).Property(a => a.ImportOrdersEnabled).CurrentValue = true;
                db.Entry(account).Property(a => a.PublishStockEnabled).CurrentValue = true;
            }

            await db.SaveChangesAsync();
            return account.Id;
        });
    }

    /// <summary>
    /// Anúncio vinculado com o estoque recusado pelo canal com <paramref name="code"/> (falta da origem, por padrão); <paramref name="byOrigin"/> marca o estoque por
    /// origem (como a importação grava).
    /// </summary>
    private Task<Guid> RejectedLinkAsync(Tenant tenant, Guid accountId, bool byOrigin, string code = MercadoLivreWrites.StockOriginRequiredCode) => WithDbAsync(tenant, async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var external = FakeMercadoLivre.NewListingId();
        var data = byOrigin ? "{\"stock_by_origin\":true,\"user_product_id\":\"MLBU2000000101\"}" : "{\"logistic_type\":\"drop_off\"}";
        var listing = Listing.Create(accountId, new ListingSnapshot(external, "Anúncio " + external, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m,
            3m, null, data, []), "h" + external, false, now);
        db.Listings.Add(listing);
        var link = ListingLink.Confirm(accountId, listing.Id, null, Guid.NewGuid(), 1, ListingLinkSource.Manual, Guid.NewGuid(), now);
        db.ListingLinks.Add(link);
        var state = PublishedState.For(link.Id);
        state.Reject(MercadoLivreWrites.Messages[code], StockRejection.Hash("h" + external, code, null), code);
        db.PublishedStates.Add(state);
        await db.SaveChangesAsync();
        return link.Id;
    });

    [Fact]
    public async Task Campo_aparece_so_com_anuncio_de_estoque_por_origem_e_a_origem_e_conferida_pelo_conector()
    {
        var account = await AccountAsync(A);
        var detail = (await WithServiceAsync(A, s => s.GetAsync(account))).Value;
        detail.StockOriginSupported.Should().BeTrue();
        detail.HasStockByOrigin.Should().BeFalse("sem anúncio de estoque por origem o campo não aparece");

        await RejectedLinkAsync(A, account, byOrigin: true);
        detail = (await WithServiceAsync(A, s => s.GetAsync(account))).Value;
        detail.HasStockByOrigin.Should().BeTrue();

        var invalid = await WithServiceAsync(A, s => s.UpdateStockOriginAsync(account, new ChannelAccountStockOriginInput("<b>55501</b>", detail.Version)));
        invalid.IsFailure.Should().BeTrue();
        invalid.Error!.Type.Should().Be(ErrorType.Validation);
        invalid.Error.Fields.Should().ContainKey("stockOriginId");

        var saved = (await WithServiceAsync(A, s => s.UpdateStockOriginAsync(account, new ChannelAccountStockOriginInput(" 55501 ", detail.Version)))).Value;
        saved.StockOriginId.Should().Be("55501");
        (await WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).ConnectorSettings.Should().Contain("\"stock_origin_id\"").And.Contain("\"55501\"");

        var stale = await WithServiceAsync(A, s => s.UpdateStockOriginAsync(account, new ChannelAccountStockOriginInput("55502", detail.Version)));
        stale.Error!.Type.Should().Be(ErrorType.Conflict, "versão velha não sobrescreve");

        var cleared = (await WithServiceAsync(A, s => s.UpdateStockOriginAsync(account, new ChannelAccountStockOriginInput(null, saved.Version)))).Value;
        cleared.StockOriginId.Should().BeNull();
        (await WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).ConnectorSettings.Should().BeNull();
    }

    [Fact]
    public async Task Com_o_canal_desligado_a_conta_fica_so_leitura()
    {
        var account = await AccountAsync(B);
        var version = (await WithDbAsync(B, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).Version;

        var result = await WithServiceAsync(B, s => s.UpdateStockOriginAsync(account, new ChannelAccountStockOriginInput("55501", version)));

        result.Error!.Code.Should().Be(Error.Codes.ModuleNotReleased);
        (await WithDbAsync(B, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).ConnectorSettings.Should().BeNull();
    }

    [Fact]
    public async Task Escolher_a_origem_pede_a_conferencia_e_solta_so_a_recusa_por_falta_da_origem()
    {
        var account = await AccountAsync(A, publishStock: true);
        var missing = await RejectedLinkAsync(A, account, byOrigin: true);
        var refused = await RejectedLinkAsync(A, account, byOrigin: true, MercadoLivreWrites.StockRefusedCode);
        var off = await AccountAsync(A);
        await RejectedLinkAsync(A, off, byOrigin: true);

        foreach (var id in new[] { account, off })
        {
            var version = (await WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == id))).Version;
            (await WithServiceAsync(A, s => s.UpdateStockOriginAsync(id, new ChannelAccountStockOriginInput("55501", version)))).IsSuccess.Should().BeTrue();
        }

        // Revisão M4: nada é gravado nos anúncios na hora; a conferência da conta (pela fila) reenvia. Com "Enviar estoque" desligada, nada vai para a fila (B2).
        var requests = await WithDbAsync(A, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == account || r.AccountId == off).ToListAsync());
        requests.Should().Contain(r => r.AccountId == account && r.Kind == StockSyncKinds.Sweep);
        requests.Should().NotContain(r => r.AccountId == off || r.Kind == StockSyncKinds.Publish);

        // Revisão B1: a recusa por falta da origem deixa de valer com a origem nova; a recusa por outro motivo continua até o anúncio mudar.
        var settings = (await WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).ConnectorSettings;
        var rows = await WithDbAsync(A, db => (
            from state in db.PublishedStates.AsNoTracking()
            join link in db.ListingLinks on state.LinkId equals link.Id
            join listing in db.Listings on link.ListingId equals listing.Id
            where state.LinkId == missing || state.LinkId == refused
            select new { state, listing.RawHash }).ToListAsync());
        rows.Should().OnlyContain(r => r.state.StockStatus == PublishedStockStatus.RejectedByChannel);
        StockRejection.Holds(rows.Single(r => r.state.LinkId == missing).state, rows.Single(r => r.state.LinkId == missing).RawHash, settings).Should().BeFalse();
        StockRejection.Holds(rows.Single(r => r.state.LinkId == refused).state, rows.Single(r => r.state.LinkId == refused).RawHash, settings).Should().BeTrue();
    }
}
