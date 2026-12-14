using System.Globalization;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura das reclamações e devoluções do Mercado Livre (MKT-01i): a busca de reclamações do pedido (<c>/post-purchase/v1/claims/search</c>) e a devolução de uma
/// reclamação (<c>/post-purchase/v2/claims/{id}/returns</c>), traduzidas para <see cref="ChannelIncidentData"/>. Caminhos, campos, tipos, etapas, situações e
/// motivos vêm da documentação pública de pós-venda e do benchmark §4, <b>a confirmar na MKT-000b</b> (<see cref="MercadoLivreLimits.Table"/>). Funções puras: não
/// chamam o canal, não gravam, não logam. Só são lidos ids, códigos e datas: o texto do comprador, as mensagens da conversa e os anexos <b>nunca são lidos</b>
/// (CA 8). Nenhum valor em dinheiro é lido (o canal não informa o valor em disputa na reclamação; o efeito no dinheiro aparece no repasse).
/// </summary>
public static class MercadoLivreIncidents
{
    /// <summary>Reclamações por página da busca (teto da resposta aceita; regra do ERP, a confirmar).</summary>
    public const int SearchPageSize = 30;

    /// <summary>Leituras de devolução por pedido, no máximo (regra do ERP): além disso, a devolução entra sem o andamento, e a próxima releitura completa.</summary>
    public const int MaxReturnReads = 5;

    /// <summary>Motivo em código da ocorrência de tipo ou situação desconhecidos (CA 6): nunca o texto do canal.</summary>
    public const string OtherReason = "other";

    /// <summary>Etapa da reclamação em que o canal media a disputa: vira <see cref="ChannelIncidentKinds.Mediation"/>.</summary>
    public const string DisputeStage = "dispute";

    /// <summary>Entidade relacionada que marca a reclamação com devolução de mercadoria.</summary>
    public const string ReturnEntity = "return";

    /// <summary>Tipos de reclamação conhecidos → tipo neutro (a etapa <c>dispute</c> vira mediação; com devolução relacionada, devolução).</summary>
    public static IReadOnlyDictionary<string, string> Types { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["mediations"] = ChannelIncidentKinds.Claim,
        ["return"] = ChannelIncidentKinds.Return,
        ["returns"] = ChannelIncidentKinds.Return,
        ["fulfillment"] = ChannelIncidentKinds.Claim,
        ["ml_case"] = ChannelIncidentKinds.Claim,
        ["change"] = ChannelIncidentKinds.Claim,
        ["service"] = ChannelIncidentKinds.Claim,
        ["cancel_purchase"] = ChannelIncidentKinds.Claim,
        ["cancel_sale"] = ChannelIncidentKinds.Claim,
    };

    /// <summary>Situações da reclamação → situação neutra; outra vira aberta com aviso (CA 6), nunca fechada.</summary>
    public static IReadOnlyDictionary<string, string> Statuses { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["opened"] = "Open",
        ["closed"] = "Closed",
    };

    /// <summary>
    /// Andamento da devolução → código neutro do andamento e se a mercadoria volta (pede "Receber a devolução" na base). <c>delivered</c> num depósito do canal vira
    /// <see cref="ReceivedByChannel"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, (string Code, bool Coming)> ReturnStatuses { get; } = new Dictionary<string, (string, bool)>(StringComparer.Ordinal)
    {
        ["pending"] = ("return_pending", false),
        ["label_generated"] = ("return_label_generated", true),
        ["shipped"] = ("return_shipped", true),
        ["delivered"] = ("return_delivered", true),
        ["not_delivered"] = ("return_not_delivered", false),
        ["cancelled"] = ("return_cancelled", false),
        ["expired"] = ("return_expired", false),
        ["failed"] = ("return_failed", false),
        ["closed"] = ("return_closed", false),
    };

    public const string ReceivedByChannel = "return_received_by_channel";

    /// <summary>Destino da devolução que é depósito do canal (a mercadoria fica com o canal, não volta à loja sozinha).</summary>
    public const string ChannelWarehouse = "warehouse";

    /// <summary>Nome em português do andamento da devolução e do resultado da reclamação fechada (CA 13). Código fora da lista: a tela mostra o código.</summary>
    public static IReadOnlyDictionary<string, string> OutcomeNames { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["return_pending"] = "Devolução aguardando o comprador",
        ["return_label_generated"] = "Etiqueta de devolução gerada",
        ["return_shipped"] = "Mercadoria a caminho",
        ["return_delivered"] = "Mercadoria entregue na loja",
        [ReceivedByChannel] = "Mercadoria recebida pelo Mercado Livre",
        ["return_not_delivered"] = "Mercadoria não entregue",
        ["return_cancelled"] = "Devolução cancelada",
        ["return_expired"] = "Devolução vencida",
        ["return_failed"] = "Devolução com falha",
        ["return_closed"] = "Devolução encerrada",
        ["payment_refunded"] = "Dinheiro devolvido ao comprador",
        ["partial_refunded"] = "Parte do dinheiro devolvida ao comprador",
        ["item_returned"] = "Produto devolvido",
        ["prefered_to_keep_product"] = "Comprador ficou com o produto",
        ["coverage_decision"] = "Decisão de cobertura do Mercado Livre",
        ["buyer_cancelled"] = "Cancelada pelo comprador",
        [OtherReason] = "Outro",
        [ChannelIncidentKinds.Superseded] = "Mudou de tipo no canal",
    };

    /// <summary>Prefixo do motivo (<c>reason_id</c>) → nome em português (CA 13). Outro prefixo: a tela mostra o código.</summary>
    public static IReadOnlyDictionary<string, string> ReasonPrefixes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PNR"] = "Produto não recebido",
        ["PDD"] = "Produto diferente ou com defeito",
        ["CS"] = "Cancelamento da compra",
    };

    public static string? ReasonName(string? code)
    {
        if (code is null)
        {
            return null;
        }

        if (code == OtherReason)
        {
            return "Outro motivo";
        }

        return ReasonPrefixes.Where(p => code.StartsWith(p.Key, StringComparison.Ordinal)).Select(p => p.Value).FirstOrDefault();
    }

    public static string? OutcomeName(string? code) => code is not null && OutcomeNames.TryGetValue(code, out var name) ? name : null;

    /// <summary>Uma reclamação lida: a ocorrência neutra, se a devolução precisa ser lida (<see cref="ReturnClaimId"/>) e a observação de desconhecido.</summary>
    public sealed record ClaimRead(ChannelIncidentData Data, string? ReturnClaimId, ChannelOrderNote? Note);

    /// <summary>
    /// Lê a busca de reclamações do pedido (CA 2 a 6): <c>data[]</c> com <c>id</c>, <c>resource_id</c>, <c>type</c>, <c>stage</c>, <c>status</c>, <c>reason_id</c>,
    /// <c>date_created</c>, <c>last_updated</c>, <c>resolution.reason</c>, <c>resolution.date_created</c>, <c>related_entities[]</c> e <c>players[]</c> (<c>role</c>,
    /// <c>user_id</c>, <c>available_actions[].due_date</c>). Reclamação sem <c>resource_id</c>, de outro pedido, ou em que o vendedor não é o reclamado, fica de fora (CA 9). Mais
    /// reclamações que a página, ou corpo fora da forma: nulo (a resposta inteira é recusada). Id e data fora da forma seguem como estão, para a base recusar com
    /// registro na Saúde (CA 10).
    /// </summary>
    public static IReadOnlyList<ClaimRead>? ReadSearch(JsonElement root, string orderId, string sellerId)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data))
        {
            return null;
        }

        if (data.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > SearchPageSize)
        {
            return null;
        }

        var claims = new List<ClaimRead>();
        foreach (var claim in data.EnumerateArray())
        {
            if (claim.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // Revisão B5: só a reclamação deste pedido; sem resource_id válido, fica de fora (nunca liga a reclamação ao pedido errado).
            if (Id(claim, "resource_id") != orderId)
            {
                continue;
            }

            if (!SellerIsRespondent(claim, sellerId))
            {
                continue;
            }

            claims.Add(ReadClaim(claim, sellerId));
        }

        return claims;
    }

    private static ClaimRead ReadClaim(JsonElement claim, string sellerId)
    {
        var id = RawId(claim, "id");
        var type = Text(claim, "type");
        var statusCode = Text(claim, "status");
        ChannelOrderNote? note = null;
        string? reason = Text(claim, "reason_id");

        var related = claim.TryGetProperty("related_entities", out var entities) && entities.ValueKind == JsonValueKind.Array
            && entities.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && e.GetString() == ReturnEntity);
        string kind;
        if (type is not null && Types.TryGetValue(type, out var known))
        {
            kind = related ? ChannelIncidentKinds.Return : known;
        }
        else
        {
            // CA 6: tipo desconhecido entra como reclamação, com o motivo "outro" e a observação; nunca descartado.
            kind = related ? ChannelIncidentKinds.Return : ChannelIncidentKinds.Claim;
            reason = OtherReason;
            note = new ChannelOrderNote(ChannelOrderNoteKinds.UnknownIncident, type);
        }

        if (kind == ChannelIncidentKinds.Claim && Text(claim, "stage") == DisputeStage)
        {
            kind = ChannelIncidentKinds.Mediation;
        }

        string status;
        if (statusCode is not null && Statuses.TryGetValue(statusCode, out var mapped))
        {
            status = mapped;
        }
        else
        {
            // CA 6: situação desconhecida nunca é dada como resolvida.
            status = "Open";
            reason = OtherReason;
            note ??= new ChannelOrderNote(ChannelOrderNoteKinds.UnknownIncident, statusCode);
        }

        var opened = Date(claim, "date_created");
        DateTimeOffset? closed = null;
        string? outcome = null;
        if (status == "Closed")
        {
            var resolution = Child(claim, "resolution");
            outcome = resolution is { } r ? Text(r, "reason") : null;
            closed = (resolution is { } rd ? Date(rd, "date_created") : null) ?? Date(claim, "last_updated") ?? opened;
        }

        var respondBy = status == "Open" ? RespondBy(claim, sellerId) : null;
        var data = new ChannelIncidentData(kind, id, status, outcome, null, opened, closed, respondBy, reason);
        return new ClaimRead(data, kind == ChannelIncidentKinds.Return && id is not null && MercadoLivreOrders.IsNumericId(id) ? id : null, note);
    }

    /// <summary>
    /// Lê a devolução (CA 3): <c>status</c> e <c>shipments[].destination.name</c>. Devolve o código do andamento e se a mercadoria volta à loja (etiqueta gerada, a
    /// caminho ou entregue); entregue num depósito do canal vira "recebida pelo canal". Situação desconhecida: o código <c>other</c>, sem pedir a tarefa. Nulo:
    /// fora da forma.
    /// </summary>
    public static (string Code, bool Coming, bool Unknown)? ReadReturn(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            // A resposta pode vir como lista: vale a primeira devolução.
            root = root.EnumerateArray().FirstOrDefault();
        }

        if (root.ValueKind != JsonValueKind.Object || Text(root, "status") is not { Length: > 0 and <= 40 } status)
        {
            return null;
        }

        if (!ReturnStatuses.TryGetValue(status, out var found))
        {
            return (OtherReason, false, true);
        }

        var toChannel = root.TryGetProperty("shipments", out var shipments) && shipments.ValueKind == JsonValueKind.Array
            && shipments.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.Object && Child(s, "destination") is { } d && Text(d, "name") == ChannelWarehouse);
        return status == "delivered" && toChannel ? (ReceivedByChannel, true, false) : (found.Code, found.Coming, false);
    }

    /// <summary>
    /// CA 9: sem lista de participantes, a busca feita com o token da conta já é da conta; com a lista, o vendedor precisa ser o reclamado (<c>respondent</c>) ou
    /// participante de tipo vendedor.
    /// </summary>
    private static bool SellerIsRespondent(JsonElement claim, string sellerId)
    {
        if (!claim.TryGetProperty("players", out var players) || players.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var withUser = players.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && Id(p, "user_id") is not null).ToList();
        return withUser.Count == 0 || withUser.Any(p => Id(p, "user_id") == sellerId && (Text(p, "role") is "respondent" || Text(p, "type") is "seller"));
    }

    /// <summary>O prazo de resposta (CA 2): o menor <c>due_date</c> das ações do vendedor, as obrigatórias primeiro.</summary>
    private static DateTimeOffset? RespondBy(JsonElement claim, string sellerId)
    {
        if (!claim.TryGetProperty("players", out var players) || players.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var actions = players.EnumerateArray()
            .Where(p => p.ValueKind == JsonValueKind.Object && (Id(p, "user_id") == sellerId || Text(p, "role") == "respondent"))
            .SelectMany(p => p.TryGetProperty("available_actions", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Take(20).ToList() : [])
            .Where(a => a.ValueKind == JsonValueKind.Object)
            .Select(a => (Due: Date(a, "due_date"), Mandatory: a.TryGetProperty("mandatory", out var m) && m.ValueKind == JsonValueKind.True))
            .Where(a => a.Due is not null).ToList();
        var pick = actions.Any(a => a.Mandatory) ? actions.Where(a => a.Mandatory) : actions;
        return pick.Select(a => a.Due).Min();
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Id numérico conferido (inteiro positivo ou texto de dígitos); fora disso, nulo.</summary>
    private static string? Id(JsonElement parent, string name) => RawId(parent, name) is { } id && MercadoLivreOrders.IsNumericId(id) ? id : null;

    /// <summary>O id como o canal mandou, cortado a 64 (a base confere a forma e recusa com registro).</summary>
    private static string? RawId(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.Number => "invalido",
            JsonValueKind.String => value.GetString(),
            _ => null,
        };
        return text is { Length: > 64 } ? text[..64] : text;
    }

    private static DateTimeOffset? Date(JsonElement parent, string name) =>
        Text(parent, name) is { Length: > 0 and <= 40 } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            && at.Year is >= 2000 and <= 2100 ? at : null;
}
