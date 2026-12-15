using System.Globalization;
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

/// <summary>Canal falso do Mercado Livre da importação de pedidos (um por fixture).</summary>
public sealed class MercadoLivreOrderHostState
{
    internal FakeMercadoLivre Channel { get; } = new();

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public HashSet<Guid> Released { get; } = [];
}

/// <summary>
/// MKT-01e com o conector real do Mercado Livre sobre o servidor HTTP falso e a importação da base (MKT-00j): pedido simples até o pedido de venda, com o
/// faturamento do comprador e o selo, o link e o modo de envio na tela (CA 2, 6, 13, 20 e 23); carrinho de três pedidos com avisos fora de ordem e em paralelo, e
/// pedido avulso com o mesmo número do carrinho (CA 8, 10 e 11); vendedor trocado e duas empresas (CA 18); canário de dado pessoal no outbox e na saúde (CA 21);
/// situação desconhecida na saúde (CA 3).
/// </summary>
public class MercadoLivreOrderTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Channel = MercadoLivreConnector.ChannelCode;

    private readonly ChannelOrderHarness _h = new(tenancy);

    private MercadoLivreOrderHostState State => tenancy.State<MercadoLivreOrderHostState>();

    private FakeMercadoLivre Fake => State.Channel;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>A empresa pronta (perfil Comércio, canais de venda) e com o módulo do Mercado Livre liberado.</summary>
    private async Task ReadyAsync(Tenant tenant)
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
    }

    /// <summary>Conta do Mercado Livre com "Importar pedidos" ligada, um anúncio vinculado a um produto com saldo; devolve a conta, o vendedor e o anúncio.</summary>
    private async Task<(Guid Account, string Seller, string Listing)> AccountAsync(Tenant tenant)
    {
        await ReadyAsync(tenant);
        var (account, seller, _) = await _h.AccountAsync(tenant, Channel, seller: FakeMercadoLivre.NewSeller());
        var (product, _) = await _h.ProductAsync(tenant, 20m);
        var listing = FakeMercadoLivre.NewListingId();
        await _h.LinkAsync(tenant, account, listing, product);
        return (account, seller, listing);
    }

    /// <summary>Pedido montado no canal falso, com envio e faturamento de pessoa (CPF gerado); devolve o id.</summary>
    private long Order(string seller, string listing, int quantity = 1, long? pack = null, long? shipment = null, string? cpf = null, decimal shipping = 0m, string status = "paid")
    {
        var id = FakeMercadoLivre.NewOrderId();
        var ship = shipment ?? FakeMercadoLivre.NewOrderId();
        Fake.Orders[Key(id)] = FakeMercadoLivre.OrderJson(id, seller, [FakeMercadoLivre.OrderItem(listing, quantity, 100m)], status, shipping, pack, ship,
            created: _h.Clock.GetUtcNow().AddMinutes(-5));
        Fake.Shipments.TryAdd(Key(ship), FakeMercadoLivre.ShipmentJson(ship));
        Fake.Billings[Key(id)] = FakeMercadoLivre.BillingJson(cpf ?? BuyerDocs.Cpf());
        return id;
    }

    [Fact]
    public async Task Pedido_simples_vira_pedido_de_venda_com_o_faturamento_e_a_tela_mostra_selo_link_e_envio_sem_vazar_dado_pessoal()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var cpf = BuyerDocs.Cpf();
        var id = Order(seller, listing, quantity: 2, cpf: cpf, shipping: 15m);

        await _h.FetchAsync(A, account, Key(id));

        var sales = (await _h.SalesOrderAsync(A, "mercadolivre:" + seller + ":" + id))!;
        sales.Should().NotBeNull("o pedido vira pedido de venda com a chave do canal, da conta e do pedido");
        var mirror = (await _h.MirrorAsync(A, account, Key(id)))!;
        (mirror.ImportState, mirror.Status, mirror.Total, mirror.ShippingAmount, mirror.BuyerDocument).Should()
            .Be((ChannelOrderImportState.Imported, ChannelOrderStatus.ReadyToShip, 215m, 15m, cpf), "pago e com a etiqueta pronta no canal, o envio refina a situação");
        mirror.Pendings.Should().NotContain(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing && p.ResolvedAt == null);

        var (_, owner) = await _h.OwnerAsync(A);
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/orders/" + mirror.Id));
        (detail.GetProperty("channelShortName").GetString(), detail.GetProperty("channelNumber").GetString(), detail.GetProperty("shipmentModeName").GetString())
            .Should().Be(("ML", Key(id), "Mercado Envios (agência)"));
        detail.GetProperty("panelUrl").GetString().Should().Be("https://www.mercadolivre.com.br/vendas/" + id + "/detalhe");

        // CA 21 e 15: o outbox e a saúde não têm nome, documento, endereço, telefone nem e-mail do comprador; o espelho não guarda telefone nem e-mail.
        string[] secrets = [cpf, "Fulano", "Rua Fiscal de Exemplo", FakeMercadoLivre.EmailCanary, FakeMercadoLivre.PhoneCanary, "Rua da Entrega Canario"];
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Select(o => o.Payload).ToListAsync())).Should().NotContain(p => secrets.Any(p.Contains));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Select(e => e.Message + " " + e.Reference).ToListAsync())).Should().NotContain(p => secrets.Any(p.Contains));
        (mirror.BuyerName, mirror.BuyerAddressStreet).Should().Be(("Fulano De Tal", "Rua Fiscal de Exemplo"), "o dado fiscal vai só às colunas marcadas do espelho");

        // CA 22: só leitura no canal.
        Fake.Calls.Should().OnlyContain(c => c.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task Carrinho_de_tres_pedidos_com_avisos_fora_de_ordem_e_em_paralelo_vira_um_pedido_e_nao_colide_com_pedido_de_mesmo_numero()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var pack = FakeMercadoLivre.NewOrderId();
        var shipment = FakeMercadoLivre.NewOrderId();
        var members = Enumerable.Range(0, 3).Select(_ => Order(seller, listing, pack: pack, shipment: shipment, shipping: 12m)).ToArray();
        Fake.Packs[Key(pack)] = FakeMercadoLivre.PackJson(pack, members);

        await Task.WhenAll(members.Reverse().Select(m => _h.EnqueueAsync(A, account, OrderSyncKinds.Fetch, Key(m), SyncRequestOrigin.System)));
        await _h.RunAsync(A, account);

        var cart = (await _h.MirrorAsync(A, account, "pack-" + pack))!;
        cart.Should().NotBeNull();
        (cart.Lines.Count, cart.Members.Count, cart.ShippingAmount, cart.Total).Should().Be((3, 3, 12m, 312m), "linhas de todos e o frete uma vez só");
        (await _h.WithDbAsync(A, db => db.ChannelOrders.CountAsync(o => o.AccountId == account))).Should().Be(1, "nenhum membro vira pedido separado");
        (await _h.SalesOrderAsync(A, "mercadolivre:" + seller + ":pack-" + pack)).Should().NotBeNull();

        // Um pedido avulso com o mesmo número do carrinho é outro pedido de venda (CA 10).
        Fake.Orders[Key(pack)] = FakeMercadoLivre.OrderJson(pack, seller, [FakeMercadoLivre.OrderItem(listing, 1, 100m)], shipment: shipment, created: _h.Clock.GetUtcNow().AddMinutes(-5));
        Fake.Billings[Key(pack)] = FakeMercadoLivre.BillingJson(BuyerDocs.Cpf());
        await _h.FetchAsync(A, account, Key(pack));
        (await _h.SalesOrderAsync(A, "mercadolivre:" + seller + ":" + pack)).Should().NotBeNull();
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalId!.StartsWith("mercadolivre:" + seller + ":")))).Should().Be(2);
    }

    [Fact]
    public async Task Pedido_de_outro_vendedor_nao_entra_e_o_pedido_de_uma_empresa_nunca_aparece_na_outra()
    {
        var (accountA, sellerA, listingA) = await AccountAsync(A);
        var (accountB, _, _) = await AccountAsync(B);
        var id = Order(sellerA, listingA);

        // A conta da empresa B pede o pedido da conta da A (aviso com o vendedor trocado): o canal devolve o pedido de outro vendedor e nada é gravado.
        await _h.FetchAsync(B, accountB, Key(id));
        (await _h.WithDbAsync(B, db => db.ChannelOrders.CountAsync(o => o.ExternalId == Key(id)))).Should().Be(0);
        (await _h.WithDbAsync(B, db => db.SalesOrders.CountAsync(o => o.ExternalId!.Contains(Key(id))))).Should().Be(0);

        await _h.FetchAsync(A, accountA, Key(id));
        (await _h.MirrorAsync(A, accountA, Key(id))).Should().NotBeNull();
        (await _h.WithDbAsync(B, db => db.ChannelOrders.CountAsync(o => o.ExternalId == Key(id)))).Should().Be(0, "o pedido da A nunca aparece na B");
    }

    [Fact]
    public async Task Situacao_desconhecida_entra_como_nao_paga_com_aviso_na_saude()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var id = Order(seller, listing, status: "situacao_nova");

        await _h.FetchAsync(A, account, Key(id));

        var mirror = (await _h.MirrorAsync(A, account, Key(id)))!;
        mirror.Status.Should().Be(ChannelOrderStatus.PendingPayment);
        mirror.SalesOrderPaid.Should().BeFalse();
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderUnknownStatus && e.Reference == "situacao_nova")))
            .Should().Be(1);
    }

    [Fact]
    public async Task Sem_faturamento_o_pedido_entra_com_a_pendencia_e_o_alerta_e_a_releitura_volta_ate_o_limite()
    {
        var (account, seller, listing) = await AccountAsync(A);
        var id = Order(seller, listing);
        Fake.Billings.TryRemove(Key(id), out _);

        await _h.FetchAsync(A, account, Key(id));

        var mirror = (await _h.MirrorAsync(A, account, Key(id)))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported, "CA 14: a importação não é barrada");
        mirror.Pendings.Should().Contain(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing && p.ResolvedAt == null);
        (await RetriesAsync(account, id)).Should().Be((1, 1), "o alerta conta a primeira leitura e a releitura fica agendada");

        for (var round = 0; round < FetchOrderExecutor.BillingRetries + 1; round++)
        {
            _h.Clock.Advance(FetchOrderExecutor.BillingRetryDelay + TimeSpan.FromMinutes(1));
            await _h.RunAsync(A, account);
        }

        (await RetriesAsync(account, id)).Should().Be((FetchOrderExecutor.BillingRetries + 1, 0), "depois do limite, nada mais é agendado");

        Fake.Billings[Key(id)] = FakeMercadoLivre.BillingJson(BuyerDocs.Cpf());
        await _h.FetchAsync(A, account, Key(id));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderBillingMissing && e.ResolvedAt == null)))
            .Should().BeFalse("com o faturamento lido, o alerta fecha");
    }

    /// <summary>Quantas leituras o alerta de faturamento contou e quantas releituras do pedido estão agendadas.</summary>
    private async Task<(int Occurrences, int Scheduled)> RetriesAsync(Guid account, long id)
    {
        var occurrences = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking()
            .Where(e => e.AccountId == account && e.Kind == HealthKinds.OrderBillingMissing && e.Reference == Key(id) && e.ResolvedAt == null)
            .Select(e => e.Occurrences).FirstOrDefaultAsync());
        var scheduled = (await _h.RequestsAsync(A, account)).Count(r => r.Kind == OrderSyncKinds.Fetch && r.Key == Key(id) && r.Status == SyncRequestStatus.Pending);
        return (occurrences, scheduled);
    }
}
