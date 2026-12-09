using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Parties.Contracts;

namespace BemAqui.Sales.Application;

/// <summary>
/// MKT-00o CA 3: o nome do comprador de canal (terceiro criado pelo módulo de canais) sai mascarado <b>da API</b> do pedido de venda — detalhe, lista e seletor de
/// cliente — para quem não tem <c>marketplaces.view_buyer_data</c>. O cliente comum continua com o nome inteiro (CA 1). O endereço de entrega já sai só com cidade
/// e UF (MKT-00i2); o completo fica nas rotas do módulo de canais, com a permissão e a leitura registrada.
/// </summary>
public sealed partial class SalesOrderService
{
    private bool? _seesBuyerData;

    private async ValueTask<bool> MasksBuyerAsync(PartySummary? party, CancellationToken cancellationToken) =>
        party is { ChannelBuyer: true } && !(_seesBuyerData ??= await permissions.HasPermissionAsync(BuyerDataMask.Module, BuyerDataMask.ViewAction, cancellationToken));

    private async ValueTask<string> ShownNameAsync(PartySummary? party, CancellationToken cancellationToken) =>
        await MasksBuyerAsync(party, cancellationToken) ? BuyerDataMask.Name(PartyName(party)) ?? "Comprador do canal" : PartyName(party);
}
