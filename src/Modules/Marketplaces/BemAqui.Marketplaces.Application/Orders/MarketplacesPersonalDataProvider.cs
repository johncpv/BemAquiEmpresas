using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Dado pessoal do comprador no espelho do pedido do canal (MKT-00j1 CA 18): o id e o apelido no canal, ligados ao terceiro provisório. A exportação mostra o número do
/// pedido e o apelido; a anonimização troca o apelido pelo marcador (o pedido e os valores continuam, são documento de venda). Retenção e o dado completo do
/// comprador: MKT-00o. MKT-00j2: o dado fiscal que o canal informou no pedido (nome, documento e endereço; cidade, UF e IBGE ficam) também é exportado e anonimizado.
/// </summary>
[PersonalDataCovers(typeof(ChannelOrder))]
public sealed class MarketplacesPersonalDataProvider(IMarketplacesDb db) : IPersonalDataProvider
{
    public string Module => "marketplaces";

    public string Title => "Pedidos dos canais de venda";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } partyId)
        {
            return null;
        }

        // Revisão M7: o comprador "sem-id" é um cadastro só para todos os pedidos sem id do comprador; esses pedidos não são de uma pessoa e não entram.
        var orders = await db.ChannelOrders.AsNoTracking().Where(o => o.BuyerPartyId == partyId && o.BuyerExternalId != null).OrderBy(o => o.OrderedAt)
            .Select(o => new
            {
                o.Channel, o.ExternalId, o.BuyerNickname, o.OrderedAt, o.BuyerName, o.BuyerDocument, o.BuyerAddressZip, o.BuyerAddressStreet, o.BuyerAddressNumber,
                o.BuyerAddressComplement, o.BuyerAddressDistrict, o.BuyerAddressCity, o.BuyerAddressState,
            }).ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return null;
        }

        var records = orders.Select(o => PersonalDataRecord.Of(o.OrderedAt, ("Pedido no canal", o.ExternalId), ("Apelido no canal", o.BuyerNickname),
            ("Nome informado pelo canal", o.BuyerName), ("Documento informado pelo canal", o.BuyerDocument), ("CEP", o.BuyerAddressZip),
            ("Logradouro", o.BuyerAddressStreet), ("Número", o.BuyerAddressNumber), ("Complemento", o.BuyerAddressComplement), ("Bairro", o.BuyerAddressDistrict),
            ("Cidade", o.BuyerAddressCity), ("UF", o.BuyerAddressState))).ToList();
        return new PersonalDataSection(Module, Title, [new PersonalDataBlock("Pedidos dos canais", "marketplaces.channel_orders", records)]);
    }

    public Task<PersonalDataAnonymizationPlan?> PlanAnonymizationAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, false, cancellationToken);

    public Task<PersonalDataAnonymizationPlan?> AnonymizeAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, true, cancellationToken);

    private async Task<PersonalDataAnonymizationPlan?> RunAsync(PersonalDataAnonymizationContext context, bool apply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } partyId)
        {
            return null;
        }

        var query = db.ChannelOrders.Where(o => o.BuyerPartyId == partyId && o.BuyerAnonymizedAt == null && (o.BuyerNickname != null || o.BuyerExternalId != null || o.BuyerDocument != null || o.BuyerName != null));
        var orders = await (apply ? query : query.AsNoTracking()).ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return null;
        }

        // MKT-00o CA 12: pedido com nota guarda nome, documento e endereço fiscal pela regra de identificação (guarda fiscal); sem nota, sai tudo pela regra do contato.
        var decision = context.Decide(context.ContactGroup);
        var identity = context.Decide(context.IdentityGroup);
        var invoiced = orders.Count(BuyerDataRetention.KeepsFiscal);
        if (apply && !decision.Retained)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var order in orders)
            {
                if (BuyerDataRetention.KeepsFiscal(order) && identity.Retained)
                {
                    // Revisão M7: só o contato do canal sai aqui; a entrega e o dado fiscal seguem para o consumidor do SubjectAnonymized e o purgador.
                    order.AnonymizeBuyerContact(context.Marker, now);
                }
                else
                {
                    order.AnonymizeBuyer(context.Marker);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var plan = new PersonalDataPlanBuilder(Module, Title).Fields(decision, "Id, apelido e dado fiscal do comprador nos pedidos dos canais sem nota", "marketplaces.channel_orders", orders.Count - invoiced);
        if (invoiced > 0)
        {
            plan = plan.Fields(decision, "Id e apelido do comprador nos pedidos dos canais com nota", "marketplaces.channel_orders", invoiced)
                .Fields(identity, "Nome, documento e endereço fiscal do comprador nos pedidos dos canais com nota", "marketplaces.channel_orders", invoiced);
        }

        return plan.Build();
    }
}
