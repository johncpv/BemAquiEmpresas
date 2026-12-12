using System.Security.Cryptography;
using System.Text;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Até quando vale a recusa de estoque do canal (MKT-00g2 CA 18 e MKT-01d, revisões M4 e B1). A recusa comum vale enquanto o anúncio não mudar (a impressão do
/// anúncio). A recusa por falta da origem, ou por origem que não está no anúncio, vale também só enquanto a origem escolhida na conta não mudar: a impressão
/// guardada leva a origem, e escolher outra solta a recusa na próxima conferência, sem gravar nada nos anúncios na hora.
/// </summary>
public static class StockRejection
{
    public static string Hash(string listingHash, string? code, string? accountSettings)
    {
        ArgumentNullException.ThrowIfNull(listingHash);
        if (!ConnectorStockCodes.IsOriginRefusal(code))
        {
            return listingHash;
        }

        var origin = ConnectorSettingKeys.Read(accountSettings, ConnectorSettingKeys.StockOriginId) ?? string.Empty;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(listingHash + "|origin=" + origin)));
    }

    /// <summary>A recusa ainda vale: não repete o envio (só "Reenviar estoque" passa por cima).</summary>
    public static bool Holds(PublishedState? state, string listingHash, string? accountSettings) =>
        state is { StockStatus: PublishedStockStatus.RejectedByChannel, StockRejectedHash: { } hash } && hash == Hash(listingHash, state.StockRejectCode, accountSettings);
}
