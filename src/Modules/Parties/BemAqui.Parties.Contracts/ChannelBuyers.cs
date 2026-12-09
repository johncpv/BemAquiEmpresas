using BemAqui.SharedKernel;

namespace BemAqui.Parties.Contracts;

/// <summary>
/// Comprador provisório do canal (MKT-00j1 CA 11 e 18): o Vendas exige cliente, e o pedido do canal chega sem cadastro. O módulo Marketplaces pede aqui um terceiro
/// <b>sem dado pessoal</b> (nome de rótulo "Comprador do canal", papel cliente, origem <c>marketplace</c>, canal e id do comprador no canal), reaproveitado pelo
/// único (canal, id). Nome, documento e endereço do comprador nunca passam por este contrato (a MKT-00j2 completa o cadastro).
/// </summary>
public interface IChannelBuyers
{
    /// <summary>Id do terceiro provisório do comprador; cria na primeira vez. Grava sozinho (fora de transação de quem chama).</summary>
    Task<Result<Guid>> EnsureProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// O terceiro do canal (MKT-00l CA 8): a empresa do canal, devedora do título contra o canal. Pessoa jurídica sem documento, papel cliente, origem
    /// <c>marketplace</c>, um por canal (único (canal, <see cref="ChannelBuyerLabels.ChannelPartyKey"/>)); cria na primeira vez com o nome do canal. Grava sozinho.
    /// </summary>
    Task<Result<Guid>> EnsureChannelAsync(string channel, string legalName, CancellationToken cancellationToken = default);
}

public static class ChannelBuyerLabels
{
    public const string LegalName = "Comprador do canal";
    public const string Origin = "marketplace";

    /// <summary>Id externo do terceiro do canal (o próprio canal), fora do formato dos ids de comprador (o "#" nunca passa no saneamento do id do canal).</summary>
    public const string ChannelPartyKey = "#canal";
}
