using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// A nota do pedido no Mercado Livre (MKT-01f): o que decide se o envio recebe a nota, a tradução das respostas e a tabela de recusas com mensagem segura. O XML
/// vai no recurso de dados fiscais do envio, com o envio em <c>ready_to_ship</c>/<c>invoice_pending</c>, nas logísticas que pedem a nota (F14; 07-achados §5).
/// Caminho, situações, campos e códigos vêm da documentação pública e <b>a confirmar na MKT-000b</b> com usuário de teste (<see cref="MercadoLivreLimits.Table"/>).
/// Funções puras: não chamam o canal, não gravam, não logam. A resposta do canal é entrada não confiável: só o código de situação e um código de erro curto são
/// lidos; o texto do canal nunca sai daqui (ele pode repetir nome, documento e endereço do comprador).
/// </summary>
public static class MercadoLivreInvoices
{
    /// <summary>Situação do envio que espera a nota (F14).</summary>
    public const string ReadyToShip = "ready_to_ship";

    /// <summary>Subsituação do envio que espera o XML (F14).</summary>
    public const string InvoicePending = "invoice_pending";

    /// <summary>Logísticas em que o canal pede o XML da NF-e (F14): agência, ponto de coleta, coleta e coleta no mesmo dia. As outras não recebem nota pelo sistema.</summary>
    public static IReadOnlySet<string> InvoiceLogistics { get; } = new HashSet<string>(StringComparer.Ordinal) { "drop_off", "xd_drop_off", "cross_docking", "xd_same_day" };

    /// <summary>Envio que já saiu, foi entregue ou cancelado: a nota não é mais necessária (CA 5). A confirmar.</summary>
    public static IReadOnlySet<string> FinishedStatuses { get; } = new HashSet<string>(StringComparer.Ordinal) { "shipped", "delivered", "not_delivered", "cancelled" };

    /// <summary>Envio ainda em preparação no canal (pagamento, separação): ainda não aceita a nota (CA 4). A confirmar.</summary>
    public static IReadOnlySet<string> PreparingStatuses { get; } = new HashSet<string>(StringComparer.Ordinal) { "pending", "handling" };

    /// <summary>
    /// Logísticas conhecidas que não recebem a nota pelo sistema (envio próprio do vendedor, a combinar, sem envio). A confirmar na MKT-000b. Logística fora desta
    /// lista e da <see cref="InvoiceLogistics"/> (ou não informada) é desconhecida: nunca libera a nota em silêncio (revisão de segurança B3).
    /// </summary>
    public static IReadOnlySet<string> NoInvoiceLogistics { get; } = new HashSet<string>(StringComparer.Ordinal) { "self_service", "custom", "not_specified" };

    /// <summary>Subsituações que dizem que o canal recusou a nota já enviada (CA 3). Sem fonte: a confirmar na MKT-000b.</summary>
    public static IReadOnlySet<string> RefusedSubstatuses { get; } = new HashSet<string>(StringComparer.Ordinal) { "invoice_rejected" };

    /// <summary>O que o conector faz com o envio relido, antes de mandar o XML.</summary>
    public enum ShipmentStep
    {
        /// <summary>Espera o XML: envia.</summary>
        Send,

        /// <summary>Já passou de "aguardando a nota" (a nota pode já estar lá): confere a nota do envio antes de enviar outra.</summary>
        Check,

        /// <summary>Ainda em preparação: espera e tenta de novo.</summary>
        NotReady,

        /// <summary>Já saiu, foi entregue, cancelado, do centro do canal ou de logística que não recebe a nota: nada vai.</summary>
        NotRequired,

        /// <summary>Logística ou situação fora das conhecidas: não envia nem libera; a base avisa na Saúde e espera, com o teto de esperas (revisão de segurança B3).</summary>
        Unknown,
    }

    /// <summary>
    /// O passo pelo envio (CA 4, 5 e 8). Centro do canal (Full) e logística conhecida que não recebe a nota: não precisa (D-15). Envio que espera o XML, ou que
    /// teve a nota recusada (a nota corrigida vai de novo; revisão de segurança M2): envia. Em preparação: espera. Logística ou situação desconhecida: desconhecido
    /// (a base avisa e espera; nunca libera em silêncio).
    /// </summary>
    public static ShipmentStep StepOf(MercadoLivreOrders.ShipmentBody shipment)
    {
        ArgumentNullException.ThrowIfNull(shipment);
        if (shipment.Mode is { } known && (known == MercadoLivreOrders.ChannelLogistic || NoInvoiceLogistics.Contains(known)))
        {
            return ShipmentStep.NotRequired;
        }

        if (shipment.Mode is null || !InvoiceLogistics.Contains(shipment.Mode))
        {
            return ShipmentStep.Unknown;
        }

        if (shipment.Status is { } finished && FinishedStatuses.Contains(finished))
        {
            return ShipmentStep.NotRequired;
        }

        if (IsRefused(shipment))
        {
            return ShipmentStep.Send;
        }

        if (shipment.Status == ReadyToShip)
        {
            return shipment.Substatus == InvoicePending ? ShipmentStep.Send : ShipmentStep.Check;
        }

        return shipment.Status is { } preparing && PreparingStatuses.Contains(preparing) ? ShipmentStep.NotReady : ShipmentStep.Unknown;
    }

    /// <summary>O envio diz que a nota foi recusada (subsituação da lista): a conferência nunca devolve sucesso para ele (revisão de segurança M2).</summary>
    public static bool IsRefused(MercadoLivreOrders.ShipmentBody shipment) =>
        shipment?.Substatus is { } sub && RefusedSubstatuses.Contains(sub);

    /// <summary>
    /// CA 3: a situação da nota no envio relido com o pedido. Só nas logísticas que recebem a nota: aguardando o XML, recusada (subsituação da lista) ou aceita (o
    /// envio passou de "aguardando a nota"). Nulo: o canal não diz nada sobre a nota deste envio. A base só usa com a nota entregue e aguardando.
    /// </summary>
    public static ChannelInvoiceState? StateOf(MercadoLivreOrders.ShipmentBody? shipment)
    {
        if (shipment?.Mode is not { } mode || !InvoiceLogistics.Contains(mode) || shipment.Status is null or "cancelled")
        {
            return null;
        }

        if (shipment.Substatus is { } sub && RefusedSubstatuses.Contains(sub))
        {
            return ChannelInvoiceState.Refused;
        }

        return shipment.Status switch
        {
            ReadyToShip when shipment.Substatus == InvoicePending => ChannelInvoiceState.Awaiting,
            ReadyToShip or "shipped" or "delivered" or "not_delivered" => ChannelInvoiceState.Accepted,
            _ => null,
        };
    }

    /// <summary>O envio relido para a nota: id, situação, subsituação, logística e o vendedor dono (quando o canal informa).</summary>
    public sealed record InvoiceShipment(MercadoLivreOrders.ShipmentBody Body, string? SenderId);

    /// <summary>Lê <c>/shipments/{id}</c> para a nota: o id precisa ser o pedido; <c>sender_id</c>, quando vem, é o vendedor. O endereço nunca é lido. Nulo: fora da forma.</summary>
    public static InvoiceShipment? ReadShipment(JsonElement root, string shipmentId)
    {
        if (root.ValueKind != JsonValueKind.Object || Id(root, "id") != shipmentId || MercadoLivreOrders.ReadShipment(root) is not { } body)
        {
            return null;
        }

        return new InvoiceShipment(body, Id(root, "sender_id"));
    }

    /// <summary>O carrinho para a nota: os pedidos (1 a N) e o envio do carrinho, quando o canal o informa (F15: 0 ou 1 envio).</summary>
    public sealed record InvoicePack(IReadOnlyList<string> Orders, string? ShipmentId);

    /// <summary>Lê <c>/packs/{id}</c> para a nota. Nulo: fora da forma.</summary>
    public static InvoicePack? ReadPack(JsonElement root, string packId)
    {
        if (MercadoLivreOrders.ReadPack(root, packId) is not { } orders)
        {
            return null;
        }

        string? shipment = null;
        if (root.TryGetProperty("shipment", out var node) && node.ValueKind == JsonValueKind.Object)
        {
            shipment = Id(node, "id");
        }

        return new InvoicePack(orders, shipment);
    }

    /// <summary>A nota que o envio já tem (<c>GET</c> do recurso fiscal): a chave de acesso (44 dígitos), quando o canal a informa. Nulo: fora da forma.</summary>
    public sealed record InvoiceData(string? AccessKey);

    /// <summary>Campos em que o canal pode devolver a chave da nota do envio (a confirmar na MKT-000b).</summary>
    public static IReadOnlyList<string> AccessKeyFields { get; } = ["fiscal_key", "invoice_key", "access_key"];

    public static InvoiceData? ReadInvoiceData(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var field in AccessKeyFields)
        {
            if (root.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } key)
            {
                return IsAccessKey(key) ? new InvoiceData(key) : null;
            }
        }

        return new InvoiceData(null);
    }

    /// <summary>Chave de acesso da NF-e: 44 dígitos.</summary>
    public static bool IsAccessKey(string? value) => value is { Length: 44 } && value.All(char.IsAsciiDigit);

    /// <summary>
    /// A resposta do envio do XML (2xx): por padrão, aceita (premissa da história: sem informação de aceitação, "enviada com sucesso" conta como aceita). Se o canal
    /// devolver uma situação da lista de pendentes, fica "aguardando"; chave diferente da nossa: recusada (a nota do envio é outra). Corpo vazio ou não JSON: aceita.
    /// </summary>
    public static ConnectorResult<ChannelInvoiceReceipt> ReadUpload(byte[] body, string accessKey)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length == 0)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true));
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.OrderJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true));
            }

            if (ReadInvoiceData(root) is { AccessKey: { } key } && key != accessKey)
            {
                return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(OtherInvoiceCode, Messages[OtherInvoiceCode]));
            }

            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(status is null || !PendingUploadStatuses.Contains(status)));
        }
        catch (JsonException)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true));
        }
    }

    /// <summary>Situações da resposta do envio que dizem que o canal ainda está processando a nota (a confirmar).</summary>
    public static IReadOnlySet<string> PendingUploadStatuses { get; } = new HashSet<string>(StringComparer.Ordinal) { "pending", "processing" };

    // ---- recusas (CA 6): código do canal → código neutro → mensagem segura, de uma tabela fixa

    public const string InvalidFileCode = "invoice_invalid_file";
    public const string IssuerMismatchCode = "invoice_issuer_mismatch";
    public const string AmountMismatchCode = "invoice_amount_mismatch";
    public const string ReceiverMismatchCode = "invoice_receiver_mismatch";
    public const string OtherInvoiceCode = "invoice_other_in_channel";
    public const string ForbiddenCode = "invoice_forbidden";
    public const string RefusedCode = "invoice_refused";
    public const string RefusedInChannelCode = "invoice_rejected_in_channel";
    public const string MultipleShipmentsCode = ChannelInvoiceCodes.SendInChannel;

    /// <summary>A mensagem segura de cada código neutro: é o que a base guarda e a tela mostra. Nunca o texto do canal.</summary>
    public static IReadOnlyDictionary<string, string> Messages { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [InvalidFileCode] = "O Mercado Livre recusou o arquivo da nota (XML inválido ou fora do padrão). Confira a nota no Fiscal e reenvie.",
        [IssuerMismatchCode] = "O emitente da nota não é o vendedor desta conta do Mercado Livre. Confira o CNPJ da empresa e da conta.",
        [AmountMismatchCode] = "O valor da nota não confere com o pedido no Mercado Livre. Confira os valores e reenvie.",
        [ReceiverMismatchCode] = "O destinatário da nota não confere com o comprador do pedido no Mercado Livre. Confira o cadastro do comprador e reenvie.",
        [OtherInvoiceCode] = "O envio já tem outra nota no Mercado Livre. Confira o pedido no Mercado Livre (abre em outra aba).",
        [ForbiddenCode] = "O Mercado Livre negou o envio da nota para este envio. Confira o pedido no Mercado Livre (abre em outra aba).",
        [RefusedCode] = "O canal recusou a nota.",
        [RefusedInChannelCode] = "O Mercado Livre recusou esta nota no envio. Corrija a nota no Fiscal e envie a nota corrigida.",
        [MultipleShipmentsCode] = "Pedido com mais de um envio: envie a nota no Mercado Livre (abre em outra aba).",
    };

    /// <summary>
    /// Código de erro do canal (campo <c>error</c> ou <c>cause[].code</c>, só com a forma de id) → desfecho. A confirmar na MKT-000b: os nomes são os prováveis da
    /// documentação pública; o código fora da tabela vira "O canal recusou a nota", com o código guardado para a Saúde.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Table { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["invalid_xml"] = InvalidFileCode,
        ["invalid_file"] = InvalidFileCode,
        ["invalid_invoice"] = InvalidFileCode,
        ["invalid_fiscal_document"] = InvalidFileCode,
        ["invalid_issuer"] = IssuerMismatchCode,
        ["issuer_mismatch"] = IssuerMismatchCode,
        ["invalid_seller_document"] = IssuerMismatchCode,
        ["invalid_amount"] = AmountMismatchCode,
        ["amount_mismatch"] = AmountMismatchCode,
        ["invalid_receiver"] = ReceiverMismatchCode,
        ["receiver_mismatch"] = ReceiverMismatchCode,
        ["invalid_buyer_document"] = ReceiverMismatchCode,
    };

    /// <summary>
    /// Códigos do canal que dizem "já existe nota para este envio" (CA 4). A confirmar. Nunca vira sucesso direto: o conector confere a chave da nota do envio
    /// antes (revisão de segurança M1).
    /// </summary>
    public static IReadOnlySet<string> AlreadyExists { get; } = new HashSet<string>(StringComparer.Ordinal) { "invoice_already_exists", "already_exists", "duplicated_invoice" };

    /// <summary>Códigos do canal que dizem "o envio ainda não aceita nota": espera e tenta de novo (CA 4). A confirmar.</summary>
    public static IReadOnlySet<string> NotReadyCodes { get; } = new HashSet<string>(StringComparer.Ordinal) { "invalid_shipment_status", "shipment_not_ready", "invoice_not_allowed" };

    /// <summary>Prefixo do código neutro guardado para a Saúde quando o código do canal não está na tabela.</summary>
    public const string UnknownPrefix = "ml_";

    /// <summary>
    /// Tradução de uma resposta de erro do envio do XML (400, 409, 422 e afins; 401, 429, 5xx e redirecionamento passam antes pelo mapa comum). Só os códigos curtos
    /// do corpo são lidos; o resto do corpo é descartado.
    /// </summary>
    public static ConnectorError FromUploadError(int status, ReadOnlySpan<byte> body)
    {
        // Revisão de segurança M1: a tabela de recusas vem antes do 409 (um 409 com emitente diferente é recusa, não "já existe").
        var codes = Codes(body);
        foreach (var code in codes)
        {
            if (Table.TryGetValue(code, out var neutral))
            {
                return ConnectorError.Rejected(neutral, Messages[neutral]);
            }
        }

        if (codes.Any(NotReadyCodes.Contains))
        {
            return ConnectorError.Conflict(ChannelInvoiceCodes.NotReady);
        }

        if (status == 409 || codes.Any(AlreadyExists.Contains))
        {
            return ConnectorError.Conflict(ChannelInvoiceCodes.AlreadySent);
        }

        if (status == 403)
        {
            return ConnectorError.Rejected(ForbiddenCode, Messages[ForbiddenCode]);
        }

        var unknown = codes.Count > 0 ? codes[0] : null;
        return ConnectorError.Rejected(unknown is null ? RefusedCode : UnknownPrefix + unknown, Messages[RefusedCode]);
    }

    /// <summary>Teto de códigos lidos de <c>cause[]</c>.</summary>
    public const int MaxCauses = 10;

    /// <summary>
    /// Os códigos curtos do corpo de erro: <c>error</c> e <c>cause[].code</c>, cada um com até 40 caracteres em minúsculas, dígitos e sublinhado (o resto é
    /// descartado: um texto livre do canal nunca vira código). Corpo fora da forma: nenhum código.
    /// </summary>
    public static IReadOnlyList<string> Codes(ReadOnlySpan<byte> body)
    {
        var codes = new List<string>();
        if (body.IsEmpty)
        {
            return codes;
        }

        try
        {
            var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 16 });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return codes;
            }

            Add(root, "error");
            if (root.TryGetProperty("cause", out var causes) && causes.ValueKind == JsonValueKind.Array)
            {
                foreach (var cause in causes.EnumerateArray().Take(MaxCauses))
                {
                    if (cause.ValueKind == JsonValueKind.Object)
                    {
                        Add(cause, "code");
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Corpo que não é JSON: sem código.
        }

        return codes.Distinct(StringComparer.Ordinal).ToList();

        void Add(JsonElement parent, string name)
        {
            if (parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 40 } code
                && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
            {
                codes.Add(code);
            }
        }
    }

    private static string? Id(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) && n > 0 => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonValueKind.String => value.GetString(),
            _ => null,
        };
        return MercadoLivreOrders.IsNumericId(text) ? text : null;
    }
}
