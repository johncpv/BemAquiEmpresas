using BemAqui.BuildingBlocks.Privacy;
using BemAqui.SharedKernel;

namespace BemAqui.Parties.Application;

/// <summary>
/// MKT-00o CA 3 (ADR 0037, adendo S-7): o comprador criado pelo módulo de canais (origem <c>marketplace</c>) sai mascarado <b>da API</b> de Cadastros para quem
/// não tem <c>marketplaces.view_buyer_data</c> — detalhe, lista, exportação (CSV e PDF usam a lista), busca da topbar e conferência de documento. Nome reduzido,
/// documento com os 2 últimos dígitos, CEP parcial, sem logradouro, número, complemento, bairro, e-mail, telefone e observações; cidade e UF ficam. O terceiro
/// comum (sem a origem) continua como sempre, mesmo de PF (CA 1).
/// </summary>
public sealed partial class PartyService
{
    public const string ProtectedCode = "buyer_data_protected";

    public static Error Protected() => Error.Forbidden(ProtectedCode, BuyerDataMask.ProtectedText + ".");

    private bool? _seesBuyerData;

    /// <summary>Quem chama vê o comprador inteiro (a ação conta só com o módulo liberado; uma consulta por requisição).</summary>
    private async ValueTask<bool> SeesBuyerDataAsync(CancellationToken cancellationToken) =>
        _seesBuyerData ??= await permissions.HasPermissionAsync(BuyerDataMask.Module, BuyerDataMask.ViewAction, cancellationToken);

    private async ValueTask<bool> MasksBuyerAsync(string? origin, string? originExternalId, CancellationToken cancellationToken) =>
        PartiesContract.ChannelBuyerOf(origin, originExternalId) && !await SeesBuyerDataAsync(cancellationToken);

    private async ValueTask<string> ShownNameAsync(string name, string? origin, string? originExternalId, CancellationToken cancellationToken) =>
        await MasksBuyerAsync(origin, originExternalId, cancellationToken) ? BuyerDataMask.Name(name) ?? "Comprador do canal" : name;

    internal static PartyDetail MaskBuyer(PartyDetail detail) => detail with
    {
        LegalName = BuyerDataMask.Name(detail.LegalName) ?? "Comprador do canal",
        TradeName = null,
        Document = BuyerDataMask.Document(detail.Document),
        Email = null,
        Phone = null,
        Notes = null,
        Addresses = [.. detail.Addresses.Select(a => a with { ZipCode = BuyerDataMask.Zip(a.ZipCode) ?? string.Empty, Street = string.Empty, Number = string.Empty, Complement = null, District = string.Empty })],
        BuyerDataProtected = true,
    };

    /// <summary>Linha mascarada; o documento vem do valor gravado (a lista já o mostra mascarado de outro jeito), por quem chama.</summary>
    internal static PartyListItem MaskBuyer(PartyListItem item) => item with
    {
        LegalName = BuyerDataMask.Name(item.LegalName) ?? "Comprador do canal",
        TradeName = null,
        BuyerDataProtected = true,
    };
}
