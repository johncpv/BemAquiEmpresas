using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura dos avisos do Mercado Livre (MKT-01b CA 2, 3 e 11): o mapa tópico do canal → tópico neutro e o formato do recurso de cada tópico (F2, seção 2.1 do
/// 07-achados), <b>a confirmar na documentação oficial</b> na MKT-000b com usuário de teste. Do corpo saem só vendedor, aplicativo, tópico, id do recurso e
/// instante de envio; o resto é ignorado. O recurso nunca é usado como endereço: só o id extraído com a expressão do tópico segue adiante.
/// </summary>
public static partial class MercadoLivreNotices
{
    /// <summary>Tópicos do canal que viram tópico neutro com reconsulta ou registro próprio. Tópico fora daqui é <see cref="ChannelNoticeTopics.Other"/>.</summary>
    public static IReadOnlyDictionary<string, string> Topics { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["orders_v2"] = ChannelNoticeTopics.Order,
        ["items"] = ChannelNoticeTopics.Listing,
        ["shipments"] = ChannelNoticeTopics.Shipment,
        ["payments"] = ChannelNoticeTopics.Payment,
        ["questions"] = ChannelNoticeTopics.Question,
    };

    /// <summary>
    /// Tópicos lidos na lista de avisos perdidos, um por chamada (F2: "um tópico por vez"): só os que pedem reconsulta. <c>items</c> exige o site na consulta.
    /// </summary>
    public static IReadOnlyList<string> MissedTopics { get; } = ["orders_v2", "items", "shipments"];

    /// <summary>Formato do id do recurso por tópico neutro (conferido pelo núcleo depois da extração).</summary>
    public static IReadOnlyDictionary<string, string> ResourceFormats { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ChannelNoticeTopics.Order] = "^[0-9]{1,20}$",
        [ChannelNoticeTopics.Listing] = "^" + MercadoLivreLimits.BrazilSite + "[0-9]{1,20}$",
        [ChannelNoticeTopics.Shipment] = "^[0-9]{1,20}$",
        [ChannelNoticeTopics.Payment] = "^[0-9]{1,20}$",
        [ChannelNoticeTopics.Question] = "^[0-9]{1,20}$",
        [ChannelNoticeTopics.Other] = "^[A-Za-z0-9_-]{1,64}$",
    };

    /// <summary>Teto do texto do recurso e do tópico lidos do corpo (acima disso, ilegível sem olhar o resto).</summary>
    public const int ResourceTextMax = 200;

    public const int TopicTextMax = 64;

    /// <summary>Lê o aviso do corpo cru. Nulo: ilegível (JSON quebrado, campo ausente, tipo errado, recurso fora do formato do tópico).</summary>
    public static ChannelNotice? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Lê um aviso (o do corpo ou um item da lista de perdidos). Campos a mais são ignorados.</summary>
    public static ChannelNotice? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("topic", out var topicValue) || topicValue.ValueKind != JsonValueKind.String || topicValue.GetString() is not { Length: > 0 and <= TopicTextMax } topic
            || !root.TryGetProperty("resource", out var resourceValue) || resourceValue.ValueKind != JsonValueKind.String
            || resourceValue.GetString() is not { Length: > 0 and <= ResourceTextMax } resource
            || Seller(root) is not { } seller)
        {
            return null;
        }

        var neutral = Topics.GetValueOrDefault(topic, ChannelNoticeTopics.Other);
        if (ResourceId(neutral, resource) is not { } id)
        {
            return null;
        }

        string? app = null;
        if (root.TryGetProperty("application_id", out var appValue))
        {
            app = appValue.ValueKind switch
            {
                JsonValueKind.Number when appValue.TryGetInt64(out var n) && n > 0 => n.ToString(CultureInfo.InvariantCulture),
                JsonValueKind.String when appValue.GetString() is { Length: > 0 and <= 40 } s && s.All(char.IsAsciiDigit) => s,
                _ => null,
            };
            if (app is null)
            {
                return null;
            }
        }

        DateTimeOffset? sent = null;
        if (root.TryGetProperty("sent", out var sentValue) && sentValue.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(sentValue.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            sent = at.ToUniversalTime();
        }

        return new ChannelNotice(seller, app, neutral, id, sent);
    }

    /// <summary>O vendedor: número inteiro positivo, ou texto só de dígitos (o tópico de perguntas manda texto).</summary>
    private static string? Seller(JsonElement root)
    {
        if (!root.TryGetProperty("user_id", out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) && n > 0 => n.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String when value.GetString() is { Length: > 0 and <= 20 } s && s.All(char.IsAsciiDigit) && s[0] != '0' => s,
            _ => null,
        };
    }

    /// <summary>
    /// O id do recurso, extraído pelo formato exato do tópico (<c>/orders/{id}</c>, <c>/items/{id}</c>...). Endereço completo, <c>..</c>, barra a mais ou texto
    /// fora do formato: nulo. Tópico não usado: só o último trecho, se for um id.
    /// </summary>
    public static string? ResourceId(string neutralTopic, string resource)
    {
        var match = neutralTopic switch
        {
            ChannelNoticeTopics.Order => OrderResource().Match(resource),
            ChannelNoticeTopics.Listing => ItemResource().Match(resource),
            ChannelNoticeTopics.Shipment => ShipmentResource().Match(resource),
            ChannelNoticeTopics.Payment => PaymentResource().Match(resource),
            ChannelNoticeTopics.Question => QuestionResource().Match(resource),
            _ => OtherResource().Match(resource),
        };
        return match.Success ? match.Groups["id"].Value : null;
    }

    [GeneratedRegex(@"^/orders/(?<id>[0-9]{1,20})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex OrderResource();

    [GeneratedRegex(@"^/items/(?<id>MLB[0-9]{1,20})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex ItemResource();

    [GeneratedRegex(@"^/shipments/(?<id>[0-9]{1,20})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex ShipmentResource();

    [GeneratedRegex(@"^/(?:collections|payments)/(?<id>[0-9]{1,20})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex PaymentResource();

    [GeneratedRegex(@"^/questions/(?<id>[0-9]{1,20})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex QuestionResource();

    /// <summary>Tópico não usado: o recurso pode ser um código solto (mensagens) ou um caminho; vale só o último trecho, e só se for um id.</summary>
    [GeneratedRegex(@"^/?(?:[A-Za-z0-9_-]{1,64}/){0,6}(?<id>[A-Za-z0-9_-]{1,64})$", RegexOptions.CultureInvariant, 50)]
    private static partial Regex OtherResource();

    // ---- avisos perdidos

    /// <summary>Cursor da lista de perdidos: "{índice do tópico}:{deslocamento}". Fora da forma: nulo (a chamada é recusada sem sair).</summary>
    public static (int Topic, int Offset)? ParseCursor(string? cursor)
    {
        if (cursor is null)
        {
            return (0, 0);
        }

        var parts = cursor.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var topic) && topic >= 0 && topic < MissedTopics.Count
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset is >= 0 and <= MercadoLivreLimits.MissedNoticeMaxOffset
            ? (topic, offset)
            : null;
    }

    /// <summary>O próximo cursor: a próxima página do mesmo tópico se esta veio cheia; senão, o próximo tópico; depois do último, nulo.</summary>
    public static string? NextCursor(int topic, int offset, int read, int pageSize)
    {
        if (read >= pageSize && offset + pageSize <= MercadoLivreLimits.MissedNoticeMaxOffset)
        {
            return topic.ToString(CultureInfo.InvariantCulture) + ":" + (offset + pageSize).ToString(CultureInfo.InvariantCulture);
        }

        return topic + 1 < MissedTopics.Count ? (topic + 1).ToString(CultureInfo.InvariantCulture) + ":0" : null;
    }

    /// <summary>
    /// Resposta da lista de perdidos: objeto com <c>messages</c> (lista). Cada item é lido como aviso; o que não for legível fica de fora (o núcleo confere de novo).
    /// Sem a lista: nulo (resposta recusada inteira). <b>Lista com itens e nenhum legível</b> também é nulo (revisão de segurança B2): o formato mudou, e "ok com
    /// zero" fecharia a conferência sem ler nada. O id do aviso (<c>_id</c>) é lido quando vem no formato de id (B1). Formato da resposta e nome do id: a
    /// confirmar na documentação oficial.
    /// </summary>
    public static IReadOnlyList<ChannelNotice>? ReadMissed(byte[] body, out int read)
    {
        read = 0;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("messages", out var messages)
                || messages.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var notices = new List<ChannelNotice>();
            foreach (var item in messages.EnumerateArray())
            {
                read++;
                if (Parse(item) is { } notice)
                {
                    notices.Add(NoticeId(item) is { } id ? notice with { NoticeId = id } : notice);
                }
            }

            return read > 0 && notices.Count == 0 ? null : notices;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>O id do aviso na lista de perdidos (<c>_id</c>, a confirmar): só texto no formato de id do canal; fora disso, nulo (a impressão digital usa o resto).</summary>
    private static string? NoticeId(JsonElement item) =>
        item.TryGetProperty("_id", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } id && ChannelValues.IsExternalId(id) ? id : null;
}
