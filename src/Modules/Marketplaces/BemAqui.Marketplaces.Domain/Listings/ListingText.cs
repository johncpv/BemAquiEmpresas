using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Situação do anúncio no canal (modelo §2.2). Gravada como texto; o conector traduz a situação do canal para estas quatro.</summary>
public enum ListingStatus
{
    Active,
    Paused,
    Closed,
    UnderReview,
}

/// <summary>Quem guarda e despacha: <c>Channel</c> é o estoque no centro do canal (D-15) e nunca recebe estoque do ERP.</summary>
public enum ListingFulfillment
{
    Seller,
    Channel,
}

/// <summary>Tamanhos das colunas de anúncio (MKT-00e1 CA 6): tudo que vem do canal é cortado a estes tamanhos antes de gravar.</summary>
public static class ListingLimits
{
    public const int TitleMax = 200;
    public const int SkuMax = 80;
    public const int BarcodeMax = 20;
    public const int PermalinkMax = 300;
    public const int AttributeNameMax = 80;
    public const int AttributeValueMax = 200;
    public const int ConnectorDataMax = 2000;

    /// <summary>Teto de numeração: <c>numeric(18,2)</c> e <c>numeric(18,4)</c> guardam até 10^16 e 10^14.</summary>
    public const decimal PriceMax = 9_999_999_999_999_999m;
    public const decimal QuantityMax = 99_999_999_999_999m;
}

/// <summary>
/// Regras de texto dos dados de anúncio vindos do canal (MKT-00e1 CA 6 e 7, S-11): entrada não confiável. Texto sem caractere de controle nem invisível de
/// formatação e cortado no tamanho da coluna; o link só vale se for <c>https</c> e de um host do endereço do canal.
/// </summary>
public static class ListingText
{
    /// <summary>
    /// Troca caractere de controle (quebra de linha, tabulação) por espaço, tira os invisíveis de formatação (U+202E, U+200B), junta espaços repetidos e corta no
    /// tamanho da coluna sem partir um par substituto. Vazio vira <c>null</c>.
    /// </summary>
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(value.Length, max + 2));
        var lastSpace = true;
        foreach (var c in value)
        {
            var category = char.GetUnicodeCategory(c);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }

            var space = char.IsControl(c) || char.IsWhiteSpace(c) || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            if (space)
            {
                if (!lastSpace)
                {
                    builder.Append(' ');
                }

                lastSpace = true;
                continue;
            }

            builder.Append(c);
            lastSpace = false;
            if (builder.Length >= max + 1)
            {
                break;
            }
        }

        var text = builder.ToString().TrimEnd();
        if (text.Length > max)
        {
            text = text[..max];
        }

        if (text.Length > 0 && char.IsHighSurrogate(text[^1]))
        {
            text = text[..^1];
        }

        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Endereço do anúncio no canal (S-11): só <c>https</c>, sem usuário e senha, na porta padrão e de um host do <paramref name="channelHosts"/> (o próprio host
    /// ou um subdomínio dele; "host parecido" não vale). Qualquer outro caso é <c>null</c>: o anúncio fica sem link.
    /// </summary>
    public static string? SafeLink(string? url, IReadOnlyCollection<string> channelHosts)
    {
        ArgumentNullException.ThrowIfNull(channelHosts);
        if (string.IsNullOrWhiteSpace(url) || url.Length > ListingLimits.PermalinkMax || url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        if (!channelHosts.Any(h => !string.IsNullOrWhiteSpace(h) && (host == h || host.EndsWith("." + h, StringComparison.Ordinal))))
        {
            return null;
        }

        var normalized = uri.AbsoluteUri;
        return normalized.Length <= ListingLimits.PermalinkMax ? normalized : null;
    }

    /// <summary>Dado livre do conector (<c>connector_data</c>): só vale se for um objeto JSON de até 2000 caracteres; senão é descartado.</summary>
    public static string? SafeJsonObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > ListingLimits.ConnectorDataMax)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.GetRawText() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Preço ou quantidade do canal: negativo ou acima do teto da coluna recusa o item; nulo (o canal não informou) é aceito.</summary>
    public static bool IsValidAmount(decimal? value, decimal max) => value is null || (value >= 0 && value <= max);

    internal static string Hash(string canonical) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
}
