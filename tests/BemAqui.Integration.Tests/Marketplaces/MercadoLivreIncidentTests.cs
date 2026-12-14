using System.Globalization;
using System.Text.Json.Nodes;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01i com o conector real do Mercado Livre sobre o servidor HTTP falso e as ocorrências da base (MKT-00k): a varredura traz a reclamação e a devolução,
/// a releitura atualiza a mesma linha sem duplicar e a devolução a caminho pede "Receber a devolução" (CA 2, 3, 5 e 7); carrinho com a reclamação num dos pedidos
/// (CA 4); pedido de outra conta e duas empresas (CA 9); texto do comprador fora de tabela, saúde e outbox, e nenhum efeito fiscal, financeiro ou de estoque, só
/// leitura no canal (CA 8 e 11); tipo desconhecido na Saúde (CA 6).
/// </summary>
public class MercadoLivreIncidentTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Channel = MercadoLivreConnector.ChannelCode;

    private readonly ChannelOrderHarness _h = new(tenancy);

    private MercadoLivreOrderHostState State => tenancy.State<MercadoLivreOrderHostState>();

    private FakeMercadoLivre Fake => State.Channel;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Iso(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private async Task<(Guid Account, string Seller, string Listing)> AccountAsync(Tenant tenant)
    {
        await _h.ReadyAsync(tenant);
        await State.Gate.WaitAsync();
        try
        {
            if (State.Released.Add(tenant.Id))
            {
                await using var scope = _h.Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
                    .SaveAsync(tenant.Id, [new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, true)], null, null)).IsSuccess.Should().BeTrue();
                _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            }
        }
        finally
        {
            State.Gate.Release();
        }

        var (account, seller, _) = await _h.AccountAsync(tenant, Channel, seller: FakeMercadoLivre.NewSeller());
        var (product, _) = await _h.ProductAsync(tenant, 20m);
        var listing = FakeMercadoLivre.NewListingId();
        await _h.LinkAsync(tenant, account, listing, product);
        return (account, seller, listing);
    }

    /// <summary>Pedido pago agora (dentro da janela da varredura), importado; devolve o id.</summary>
    private async Task<long> ImportedOrderAsync(Tenant tenant, Guid account, string seller, string listing, long? pack = null, long? shipment = null, bool fetch = true)
    {
        var id = FakeMercadoLivre.NewOrderId();
        var ship = shipment ?? FakeMercadoLivre.NewOrderId();
        var payment = FakeMercadoLivre.Payment(100m);
        payment["date_approved"] = Iso(_h.Clock.GetUtcNow().AddMinutes(-4));
        Fake.Orders[Key(id)] = FakeMercadoLivre.OrderJson(id, seller, [FakeMercadoLivre.OrderItem(listing, 1, 100m)], pack: pack, shipment: ship, payments: [payment],
            created: _h.Clock.GetUtcNow().AddMinutes(-5));
        Fake.Shipments.TryAdd(Key(ship), FakeMercadoLivre.ShipmentJson(ship));
        Fake.Billings[Key(id)] = FakeMercadoLivre.BillingJson(BuyerDocs.Cpf());
        if (fetch)
        {
            await _h.FetchAsync(tenant, account, Key(id));
        }

        return id;
    }

    private JsonObject AddClaim(long order, string seller, string type = "mediations", bool withReturn = false, DateTimeOffset? due = null)
    {
        var claim = FakeMercadoLivre.ClaimJson(FakeMercadoLivre.NewOrderId(), order, seller, type, created: _h.Clock.GetUtcNow().AddMinutes(-1), due: due, withReturn: withReturn);
        Fake.Claims.GetOrAdd(Key(order), _ => []).Add(claim);
        return claim;
    }

    /// <summary>A varredura periódica (o job de 30 minutos) e a fila da conta.</summary>
    private async Task SweepAsync(Tenant tenant, Guid account)
    {
        await ActivatorUtilities.CreateInstance<OrdersSweepJob>(_h.Factory.Services).ExecuteAsync(tenant.Id, new OrdersSweepArgs(), CancellationToken.None);
        await _h.RunAsync(tenant, account);
    }

    private Task<List<ChannelOrderIncident>> IncidentsAsync(Tenant tenant, Guid account) =>
        _h.WithDbAsync(tenant, db => db.ChannelOrderIncidents.AsNoTracking().Where(i => i.AccountId == account).ToListAsync());

    [Fact]
    public async Task Varredura_traz_reclamacao_e_devolucao_e_a_releitura_atualiza_a_mesma_linha_sem_efeito_fiscal_financeiro_ou_de_estoque()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var order = await ImportedOrderAsync(A, account, seller, listing);
        var due = _h.Clock.GetUtcNow().AddDays(2);
        var claim = AddClaim(order, seller, due: due);
        var devolution = AddClaim(order, seller, withReturn: true);
        Fake.Returns[devolution["id"]!.ToString()] = FakeMercadoLivre.ReturnJson("shipped");
        var effects = await EffectsAsync(A);

        await SweepAsync(A, account);

        var rows = await IncidentsAsync(A, account);
        rows.Should().HaveCount(2);
        var c = rows.Single(i => i.ExternalId == claim["id"]!.ToString());
        (c.Kind, c.Status, c.RespondBy, c.ReasonCode, c.TaskKind, c.Amount).Should()
            .Be((ChannelIncidentKinds.Claim, ChannelIncidentStatus.Open, due, "PDD9939", ChannelIncidentTask.RespondInChannel, (decimal?)null), "nenhum valor é inventado");
        var r = rows.Single(i => i.ExternalId == devolution["id"]!.ToString());
        (r.Kind, r.Outcome, r.TaskKind).Should().Be((ChannelIncidentKinds.Return, "return_shipped", ChannelIncidentTask.ReceiveReturn));

        // CA 5: prazo novo e reclamação fechada; a releitura (pelo pedido) atualiza a mesma linha.
        claim["players"]![1]!["available_actions"]![0]!["due_date"] = Iso(due.AddDays(1));
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(A, account);
        (await IncidentsAsync(A, account)).Single(i => i.ExternalId == claim["id"]!.ToString()).RespondBy.Should().Be(due.AddDays(1));
        claim["status"] = "closed";
        claim["resolution"] = new JsonObject { ["reason"] = "payment_refunded", ["date_created"] = Iso(_h.Clock.GetUtcNow()) };
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(A, account);
        rows = await IncidentsAsync(A, account);
        rows.Should().HaveCount(2, "sem duplicar");
        (rows.Single(i => i.ExternalId == claim["id"]!.ToString()).Status, rows.Single(i => i.ExternalId == claim["id"]!.ToString()).Outcome)
            .Should().Be((ChannelIncidentStatus.Closed, "payment_refunded"));

        // CA 11 e 8: nada fiscal, financeiro ou de estoque; só leitura no canal; o texto do comprador não está em tabela, saúde nem outbox.
        (await EffectsAsync(A)).Should().Be(effects);
        Fake.Calls.Should().OnlyContain(call => call.Method == HttpMethod.Get);
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Select(o => o.Payload).ToListAsync())).Should().NotContain(p => p.Contains(FakeMercadoLivre.ClaimTextCanary));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Select(e => e.Message + e.Reference).ToListAsync())).Should().NotContain(p => p.Contains(FakeMercadoLivre.ClaimTextCanary));

        // CA 13: a tela recebe o motivo e o andamento em português.
        var (_, owner) = await _h.OwnerAsync(A);
        var mirror = (await _h.MirrorAsync(A, account, Key(order)))!;
        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/orders/" + mirror.Id + "/incidents"));
        view.ToString().Should().Contain("Mercadoria a caminho").And.NotContain(FakeMercadoLivre.ClaimTextCanary);
    }

    [Fact]
    public async Task Carrinho_le_todos_os_pedidos_e_liga_a_reclamacao_ao_mesmo_pedido_e_o_tipo_desconhecido_vai_a_saude()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var pack = FakeMercadoLivre.NewOrderId();
        var shipment = FakeMercadoLivre.NewOrderId();
        var first = await ImportedOrderAsync(A, account, seller, listing, pack, shipment, fetch: false);
        var second = await ImportedOrderAsync(A, account, seller, listing, pack, shipment, fetch: false);
        var third = await ImportedOrderAsync(A, account, seller, listing, pack, shipment, fetch: false);
        Fake.Packs[Key(pack)] = FakeMercadoLivre.PackJson(pack, first, second, third);
        await _h.FetchAsync(A, account, Key(first));
        AddClaim(second, seller, type: "tipo_inventado");
        // Revisão B3: o canal nega a leitura de um pedido do carrinho; os outros seguem, com registro na Saúde.
        Fake.ClaimsForbidden[Key(third)] = true;

        await _h.EnqueueAsync(A, account, OrderSyncKinds.Incidents, "pack-" + pack);
        await _h.RunAsync(A, account);

        var cart = (await _h.MirrorAsync(A, account, "pack-" + pack))!;
        var row = (await IncidentsAsync(A, account)).Should().ContainSingle().Subject;
        (row.ChannelOrderId, row.Kind, row.Status, row.ReasonCode).Should().Be((cart.Id, ChannelIncidentKinds.Claim, ChannelIncidentStatus.Open, "other"));
        Fake.Calls.Count(c => c.Uri.AbsolutePath == "/post-purchase/v1/claims/search" && (c.Uri.Query.Contains(Key(first)) || c.Uri.Query.Contains(Key(second))))
            .Should().Be(2, "os pedidos do carrinho são lidos");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(e => e.AccountId == account && e.Kind == HealthKinds.IncidentUnknown && e.Reference == "tipo_inventado")))
            .Should().Be(1);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(e => e.AccountId == account && e.Kind == HealthKinds.IncidentRejected && e.Reference == "pack-" + pack)))
            .Should().Be(1, "o pedido negado fica de fora com registro");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reclamacao_que_vira_mediacao_ou_devolucao_fecha_a_linha_anterior_e_sai_da_varredura(bool toReturn)
    {
        var (account, seller, listing) = await AccountAsync(A);
        var order = await ImportedOrderAsync(A, account, seller, listing);
        var claim = AddClaim(order, seller, due: _h.Clock.GetUtcNow().AddDays(2));
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(A, account);

        // Revisão M1: o mesmo id volta com outro tipo (disputa ou devolução relacionada).
        if (toReturn)
        {
            claim["related_entities"] = new JsonArray("return");
        }
        else
        {
            claim["stage"] = "dispute";
        }

        await _h.EnqueueAsync(A, account, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(A, account);

        var rows = await IncidentsAsync(A, account);
        var id = claim["id"]!.ToString();
        var old = rows.Single(i => i.ExternalId == id && i.Kind == ChannelIncidentKinds.Claim);
        (old.Status, old.Outcome, old.AwaitingYou).Should().Be((ChannelIncidentStatus.Closed, ChannelIncidentKinds.Superseded, false));
        rows.Single(i => i.ExternalId == id && i.Kind != ChannelIncidentKinds.Claim).Kind.Should()
            .Be(toReturn ? ChannelIncidentKinds.Return : ChannelIncidentKinds.Mediation);
        rows.Count(i => i.Status == ChannelIncidentStatus.Open).Should().Be(1, "só a linha atual fica aberta");
    }

    [Fact]
    public async Task Pedido_de_outra_conta_nao_e_lido_e_a_ocorrencia_de_uma_empresa_nunca_aparece_na_outra()
    {
        var (accountA, sellerA, listingA) = await AccountAsync(A);
        var (accountB, _, _) = await AccountAsync(B);
        var order = await ImportedOrderAsync(A, accountA, sellerA, listingA);
        AddClaim(order, sellerA, due: _h.Clock.GetUtcNow().AddDays(2));

        // A conta da empresa B pede as ocorrências do pedido da A: não há espelho dela, nada é lido nem gravado.
        var before = Fake.Calls.Count(c => c.Uri.Query.Contains(Key(order)) && c.Uri.AbsolutePath.StartsWith("/post-purchase/", StringComparison.Ordinal));
        await _h.EnqueueAsync(B, accountB, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(B, accountB);
        Fake.Calls.Count(c => c.Uri.Query.Contains(Key(order)) && c.Uri.AbsolutePath.StartsWith("/post-purchase/", StringComparison.Ordinal)).Should().Be(before);
        (await _h.WithDbAsync(B, db => db.ChannelOrderIncidents.CountAsync())).Should().Be(0);

        // O canal diz que o pedido não é da conta (403 na busca): NotFound e nada gravado.
        Fake.Forced["/post-purchase/v1/claims/search"] = (System.Net.HttpStatusCode.Forbidden, """{"message":"forbidden","status":403}""");
        try
        {
            await _h.EnqueueAsync(A, accountA, OrderSyncKinds.Incidents, Key(order));
            await _h.RunAsync(A, accountA);
            (await IncidentsAsync(A, accountA)).Should().BeEmpty();
        }
        finally
        {
            Fake.Forced.TryRemove("/post-purchase/v1/claims/search", out _);
        }

        await _h.EnqueueAsync(A, accountA, OrderSyncKinds.Incidents, Key(order));
        await _h.RunAsync(A, accountA);
        (await IncidentsAsync(A, accountA)).Should().ContainSingle();
        (await _h.WithDbAsync(B, db => db.ChannelOrderIncidents.CountAsync())).Should().Be(0, "a ocorrência da A nunca aparece na B");
    }

    /// <summary>Movimentos de estoque, títulos e notas fora do rascunho (o rascunho da nota da venda nasce da importação, pela fila do outbox, e não conta).</summary>
    private Task<(int Movements, int Receivables, int Invoices)> EffectsAsync(Tenant tenant) => _h.WithDbAsync(tenant, async db => (
        await db.StockMovements.AsNoTracking().CountAsync(), await db.Receivables.AsNoTracking().CountAsync(),
        await db.OutgoingInvoices.AsNoTracking().CountAsync(i => i.Status != BemAqui.Fiscal.Domain.OutgoingInvoiceStatus.Draft)));
}
