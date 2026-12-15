using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Contas puras da prévia de publicar (MKT-06d CA 2, 3 e 6, P6-06): quanto sobra por unidade, a versão da prévia e a conferência da execução contra a prévia vista.
/// Quanto sobra é <b>estimativa</b> (R-12): nunca vira lançamento; a tarifa real vem do pedido.
/// </summary>
public static class ListingPublishRules
{
    /// <summary>Teto de tipos de anúncio comparados na prévia (e de estimativas aceitas do canal numa leitura).</summary>
    public const int MaxListingTypes = 10;

    /// <summary>Atrasos das conferências do "Conferindo no canal" a partir da criação incerta (CA 7): 1, 5, 15 e 60 minutos.</summary>
    public static readonly IReadOnlyList<TimeSpan> CheckOffsets = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60)];

    /// <summary>Quanto tempo a publicação espera as fotos chegarem ao canal antes de desistir com "Não publicado: erro".</summary>
    public static readonly TimeSpan PicturesWait = TimeSpan.FromMinutes(30);

    /// <summary>
    /// "Publicando" sem andar há mais que isto (revisão M1 da 06d: conta desconectada com o pedido na fila, pedido perdido): a conferência diária põe a publicação
    /// na fila de novo. A marca da criação (R-05) continua valendo: quem achar a marca vai para "Conferindo no canal".
    /// </summary>
    public static readonly TimeSpan StuckPublishing = TimeSpan.FromHours(2);

    /// <summary>
    /// Teto do "Conferindo no canal" com possível anúncio em dobro (revisão B2 da 06d): passados estes dias desde a tentativa, a ficha vai a "Não publicado: erro"
    /// com o motivo, e o alerta de dobro fica aberto até alguém conferir.
    /// </summary>
    public static readonly TimeSpan DuplicateCeiling = TimeSpan.FromDays(3);

    /// <summary>O motivo da ficha que passou do teto do "em dobro" (B2).</summary>
    public const string DuplicateNote = "Possível anúncio em dobro: confira no canal antes de usar Tentar de novo.";

    /// <summary>
    /// A espera da tentativa atual passou do teto (M2): conta a partir do início <b>desta</b> tentativa (<paramref name="attemptAt"/>), e só na falta dele (ficha de
    /// antes da coluna) do início do ciclo.
    /// </summary>
    public static bool AttemptWaited(DateTimeOffset? attemptAt, DateTimeOffset? startedAt, DateTimeOffset now, TimeSpan wait) =>
        (attemptAt ?? startedAt) is { } since && now - since > wait;

    /// <summary>
    /// Quanto sobra por unidade (glossário): preço − tarifa estimada − custo − imposto estimado. Sem custo, nulo ("Sem acesso ao custo" ou "Sem custo"). Sem
    /// imposto ("Sem imposto: falta a nota"), o imposto não entra. Dinheiro em decimal, 2 casas.
    /// </summary>
    public static decimal? Leftover(decimal price, decimal? fee, decimal? cost, decimal? tax) =>
        cost is { } c && fee is { } f ? Math.Round(price - f - c - (tax ?? 0m), 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>Quanto sobra ÷ preço, em %, 1 casa; nulo sem sobra ou sem preço.</summary>
    public static decimal? LeftoverPercent(decimal? leftover, decimal price) =>
        leftover is { } l && price > 0m ? Math.Round(l / price * 100m, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>Imposto estimado pela alíquota da conta (MKT-00n, U-5), em centavos; sem alíquota, nulo.</summary>
    public static decimal? Tax(decimal price, decimal? percent) => percent is { } p ? Math.Round(price * p / 100m, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>A tarifa que o canal estimou é aceitável: não negativa, até o preço e com até 2 casas (entrada não confiável).</summary>
    public static bool IsFeeReadable(decimal fee, decimal price) => fee >= 0m && fee <= price && decimal.Round(fee, 2) == fee;

    /// <summary>
    /// Versão da prévia (CA 3): muda quando muda o que a pessoa viu (preço, mínimo, quantidade, a ficha, o perfil da conta). Confirmar com outra versão = 409.
    /// </summary>
    public static string PreviewVersion(uint draftVersion, decimal price, decimal minimum, int quantity, DateTimeOffset? profileReadAt, string? contentFingerprint) =>
        Hash(string.Join('|', draftVersion.ToString(CultureInfo.InvariantCulture), price.ToString("0.00", CultureInfo.InvariantCulture),
            minimum.ToString("0.000000", CultureInfo.InvariantCulture), quantity.ToString(CultureInfo.InvariantCulture),
            profileReadAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "-", contentFingerprint ?? "-"))[..24];

    /// <summary>
    /// A execução contra a prévia confirmada (CA 6): preço diferente do visto ou quantidade menor param a publicação (a pessoa confere de novo). Nulo = segue.
    /// </summary>
    public static string? WorseThanPreview(decimal price, int quantity, decimal? previewPrice, int? previewQuantity)
    {
        if (previewPrice is { } seen && price != seen)
        {
            return "A publicação parou: o preço mudou desde a prévia. Confira a prévia de novo.";
        }

        return previewQuantity is { } shown && quantity < shown ? "A publicação parou: o estoque para publicar ficou menor que o da prévia. Confira a prévia de novo." : null;
    }

    /// <summary>Impressão digital do conteúdo enviado ao canal (CA 5, usada pela 06f para saber o que mudou).</summary>
    public static string ContentHash(IEnumerable<string?> parts) => Hash(string.Join('\n', parts.Select(p => p ?? "-")));

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
