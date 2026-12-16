using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Orçamento da conta na janela de um minuto e a pausa por "muitas chamadas" (<c>marketplaces.channel_throttle</c>, modelo §2.3). Uma linha por conta. As
/// contagens mudam por <c>UPDATE</c> atômico da fila (dois trabalhadores nunca passam do limite), por isso não são auditadas. <c>QueuedUntil</c> é a reserva do
/// job da conta: só um job por conta está na fila do Hangfire por vez (rodízio, CA 9).
/// </summary>
public sealed class ChannelThrottle : Entity
{
    public Guid AccountId { get; private set; }

    public DateTimeOffset WindowStart { get; private set; }

    public int CallsUsed { get; private set; }

    public int NoticeCallsUsed { get; private set; }

    public DateTimeOffset? PausedUntil { get; private set; }

    public DateTimeOffset? QueuedUntil { get; private set; }

    /// <summary>
    /// Lote do preço no caminho do evento (MKT-00h2 CA 2): início da janela curta e quantas quedas de preço por aviso de produto já foram reservadas nela, na
    /// conta. Só a contagem, nenhum valor.
    /// </summary>
    public DateTimeOffset? PriceDropWindowStart { get; private set; }

    public int PriceDropsInWindow { get; private set; }

    /// <summary>Quedas reservadas na janela anterior (revisão B1): pesam na contagem deslizante pelo que falta dela dentro da janela móvel.</summary>
    public int PriceDropsPrevWindow { get; private set; }

    public static ChannelThrottle Create(Guid accountId, DateTimeOffset window) => new() { AccountId = accountId, WindowStart = window };
}

/// <summary>Gravidade do evento de saúde na tela da MKT-00d2 (chip de estado).</summary>
public enum HealthSeverity
{
    Info,
    Warning,
    Critical,
}

/// <summary>
/// Evento de saúde da integração (<c>marketplaces.health_events</c>, modelo §2.6): o mesmo problema soma <c>Occurrences</c> na linha aberta (único parcial por
/// conta, tipo e referência) e a linha fecha quando a causa some (CA 19). Só ids, tipo e mensagem neutra; nunca resposta do canal, token nem dado pessoal.
/// </summary>
public sealed class HealthEvent : Entity
{
    public const string OpenIndex = "ux_health_events_open";
    public const int MessageMax = 300;

    public Guid AccountId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string Reference { get; private set; } = string.Empty;

    public HealthSeverity Severity { get; private set; }

    public string Message { get; private set; } = string.Empty;

    public int Occurrences { get; private set; }

    public DateTimeOffset FirstAt { get; private set; }

    public DateTimeOffset LastAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>Quando o e-mail de evento urgente que levou este evento saiu (MKT-00d2); nulo enquanto não saiu. Só os tipos urgentes usam.</summary>
    public DateTimeOffset? EmailedAt { get; private set; }

    public static HealthEvent Open(Guid accountId, string kind, string reference, HealthSeverity severity, string message, DateTimeOffset now) =>
        new() { AccountId = accountId, Kind = kind, Reference = reference, Severity = severity, Message = Cut(message), Occurrences = 1, FirstAt = now, LastAt = now };

    public void Repeat(string message, DateTimeOffset now)
    {
        Occurrences++;
        Message = Cut(message);
        LastAt = now;
    }

    public void Resolve(DateTimeOffset now) => ResolvedAt = now;

    public void MarkEmailed(DateTimeOffset now) => EmailedAt = now;

    private static string Cut(string text) => text.Length <= MessageMax ? text : text[..MessageMax];
}

/// <summary>Tipos de evento de saúde desta história (a tela é da MKT-00d2).</summary>
public static class HealthKinds
{
    public const string CallFailed = "call_failed";
    public const string CallRejected = "call_rejected";
    public const string TooManyNotices = "too_many_notices";

    /// <summary>A conferência achou o canal diferente do publicado e corrigiu (MKT-00g2 CA 13); soma <c>occurrences</c> para o mesmo anúncio. Referência: o vínculo.</summary>
    public const string StockDivergenceFixed = "stock_divergence_fixed";

    /// <summary>Envios de estoque retidos pelo disjuntor (MKT-00g2 CA 15 e 16): "N envios de estoque retidos: confira antes de publicar". Referência: <c>held</c>.</summary>
    public const string StockPublishHeld = "stock_publish_held";

    /// <summary>O estoque demora mais que o alvo para chegar ao canal (MKT-00g2 CA 8): "Envio de estoque atrasado". Referência: <c>latency</c>.</summary>
    public const string StockPublishLate = "stock_publish_late";

    /// <summary>O canal devolveu uma quantidade fora da forma (MKT-00g2 CA 20): o anúncio não é corrigido naquela rodada. Referência: o vínculo.</summary>
    public const string StockUnreadable = "stock_unreadable";

    /// <summary>A fila da conta encheu durante a conferência do estoque (MKT-00g2, revisão B4): o resto fica para a próxima. Referência: <c>sweep</c>.</summary>
    public const string StockSweepQueueFull = "stock_sweep_queue_full";

    /// <summary>Preços da tabela abaixo do mínimo (MKT-00h CA 10): o canal não foi atualizado. Agrupado por conta ("N anúncios"). Referência: <c>below_minimum</c>.</summary>
    public const string PriceBelowMinimum = "price_below_minimum";

    /// <summary>Anúncios cujo produto não tem preço mínimo (MKT-00h CA 11, S-4): o preço não é publicado. Agrupado por conta. Referência: <c>no_minimum</c>.</summary>
    public const string PriceWithoutMinimum = "price_without_minimum";

    /// <summary>Anúncios cujo produto não tem preço em tabela alguma (MKT-00h CA 12). Agrupado por conta. Referência: <c>no_price</c>.</summary>
    public const string PriceWithoutList = "price_without_list";

    /// <summary>Envios de preço retidos pelo disjuntor (MKT-00h CA 16 e 17): "N preços retidos: confira antes de publicar". Referência: <c>held</c>.</summary>
    public const string PricePublishHeld = "price_publish_held";

    /// <summary>A tabela de preço da conta foi desativada (MKT-00h CA 5): "Enviar preço" desligou sozinha. Referência: a tabela.</summary>
    public const string PriceListDeactivated = "price_list_deactivated";

    /// <summary>O canal devolveu um preço fora da forma (MKT-00h CA 20): descartado com registro. Referência: o vínculo.</summary>
    public const string PriceUnreadable = "price_unreadable";

    /// <summary>MKT-00h, revisão M4: o preço que está no canal (publicado ou lido) ficou abaixo do mínimo, mesmo com "Enviar preço" desligada.</summary>
    public const string PricePublishedBelowMinimum = "price_published_below_minimum";

    /// <summary>MKT-00h, revisão M5: anúncios com o preço recusado pelo canal (informativo, agrupado); a recusa vale 24 h e depois tenta de novo.</summary>
    public const string PriceRejected = "price_rejected";

    /// <summary>
    /// A conferência dos avisos perdidos recuperou avisos que o canal não conseguiu entregar (MKT-01b CA 10). A mensagem traz a contagem; a linha fecha na
    /// conferência seguinte que não recuperar nada. Informativo: não é falha da integração (o que faltava já foi pedido de novo), não muda o chip da conta.
    /// </summary>
    public const string WebhookGap = "webhook_gap";

    /// <summary>O canal recusou a credencial do aplicativo para esta conta, sem corroboração das outras empresas: tratado como erro da conta (CA 12, I-2).</summary>
    public const string AppRefused = "app_refused";

    /// <summary>Importação de um pedido esgotou as tentativas (MKT-00j1 CA 16): crítico, "Não foi possível importar o pedido {número}". Referência: o número no canal.</summary>
    public const string OrderImportFailed = "order_import_failed";

    /// <summary>O canal devolveu um pedido que não passou no saneamento (MKT-00j1 CA 19): nada foi gravado. Referência: o número no canal.</summary>
    public const string OrderRejected = "order_rejected";

    /// <summary>
    /// O canal informou uma situação de pedido que o conector não conhece (MKT-01e CA 3): o pedido entrou como não pago. Informativo. Referência: o código da
    /// situação no canal (forma de id), nunca dado do comprador.
    /// </summary>
    public const string OrderUnknownStatus = "order_unknown_status";

    /// <summary>MKT-01e (revisão M2): pedido com cupom de quem financia desconhecido; entrou como desconto do pedido. Informativo. Referência: o pedido.</summary>
    public const string OrderCouponUnconfirmed = "order_coupon_unconfirmed";

    /// <summary>MKT-01e (revisão B2): pagamento em outra moeda ignorado. Referência: o pedido.</summary>
    public const string OrderPaymentCurrency = "order_payment_currency";

    /// <summary>MKT-01e (revisão M3): cancelamento pedido no canal e ainda não decidido; o pedido segue pago. Informativo. Referência: o pedido.</summary>
    public const string OrderPendingCancel = "order_pending_cancel";

    /// <summary>MKT-01e (revisão M3): devolução parcial sem o valor devolvido. Referência: o pedido.</summary>
    public const string OrderRefundWithoutAmount = "order_refund_without_amount";

    /// <summary>
    /// MKT-01e CA 14 (revisão M6): o canal não entregou o faturamento do comprador; o pedido entrou sem ele e a releitura volta algumas vezes. <c>occurrences</c>
    /// conta as tentativas. Referência: o pedido.
    /// </summary>
    public const string OrderBillingMissing = "order_billing_missing";

    /// <summary>Pedido que já é pedido de venda foi cancelado ou devolvido no canal (revisão M2): crítico, a pessoa cancela o pedido de venda. Referência: o número no canal.</summary>
    public const string OrderCancelledInChannel = "order_cancelled_in_channel";

    /// <summary>MKT-00p3, revisão B4: o pedido tem o XML de fora e uma nota do sistema autorizada (crítico: cancelar a do sistema). Referência: o número no canal.</summary>
    public const string OrderDuplicateInvoice = "order_duplicate_invoice";

    /// <summary>
    /// MKT-01f CA 6 e 14: o canal recusou a nota de um pedido. Referência: o <b>código</b> da recusa (as falhas ficam agrupadas por causa; <c>occurrences</c> conta os
    /// pedidos). Mensagem fixa com o código; nunca o XML nem dado do comprador.
    /// </summary>
    public const string OrderInvoiceRefused = "order_invoice_refused";

    /// <summary>MKT-01f CA 3: a nota foi entregue e o canal ainda não aceitou depois do prazo da configuração. Referência: o número no canal. Nada é reenviado.</summary>
    public const string OrderInvoiceNotAccepted = "order_invoice_not_accepted";

    /// <summary>
    /// MKT-01f (revisão de segurança B3): o canal não informou uma situação conhecida do envio ou da nota; a entrega espera, com o teto de esperas. Referência: o
    /// código neutro (agrupado; <c>occurrences</c> conta as vezes). Nunca o XML nem dado do comprador.
    /// </summary>
    public const string OrderInvoiceStateUnknown = "order_invoice_state_unknown";

    /// <summary>As tarifas que o canal informou foram recusadas no saneamento (MKT-00l CA 7): o pedido fica com "Tarifas a confirmar". Referência: o número no canal.</summary>
    public const string OrderFeesRejected = "order_fees_rejected";

    /// <summary>Tarifa de tipo que o conector não conhece (MKT-00l CA 5): entrou como "Outras tarifas". Referência: o número no canal.</summary>
    public const string OrderFeesUnknownKind = "order_fees_unknown_kind";

    /// <summary>O título contra o canal não pôde ser gravado (MKT-00l): por exemplo, sem conta de receita. Referência: o número no canal.</summary>
    public const string OrderReceivableFailed = "order_receivable_failed";

    /// <summary>A eliminação do dado do comprador falhou num pedido (MKT-00o CA 11): fica para o dia seguinte. Referência: o número no canal; sem dado pessoal.</summary>
    public const string BuyerDataPurgeFailed = "buyer_data_purge_failed";

    /// <summary>Pedido vendido sem saldo (produzido pela MKT-00j2). A referência é o número do pedido no canal. Evento urgente: também sai por e-mail (U-13).</summary>
    public const string SoldWithoutStock = "sold_without_stock";

    /// <summary>Prazo de despacho vencendo (produzido pela MKT-01g). A referência é o número do pedido no canal. Evento urgente: também sai por e-mail (U-13).</summary>
    public const string ShippingDeadline = "shipping_deadline";

    /// <summary>Pedido vendido abaixo do preço mínimo (MKT-00j2 CA 12, D-08): aviso, nada é bloqueado. Referência: o número do pedido no canal.</summary>
    public const string SoldBelowMinimum = "sold_below_minimum";

    /// <summary>Pedido com linha de anúncio sem vínculo, aguardando vínculo (MKT-00j2 CA 7, A-6). Perto do prazo, vira também <see cref="ShippingDeadline"/> (CA 10).</summary>
    public const string UnlinkedOrderLine = "unlinked_order_line";

    /// <summary>Os membros do carrinho mudaram depois do pedido de venda (MKT-00j2 CA 15). Referência: o carrinho no canal.</summary>
    public const string CartChanged = "cart_changed";

    /// <summary>MKT-00k1 CA 20: ocorrência do pedido descartada no saneamento (tipo desconhecido, valor negativo, id fora do formato). Referência: o pedido.</summary>
    public const string IncidentRejected = "incident_rejected";

    /// <summary>MKT-06d CA 7: a criação do anúncio ficou sem resposta certa e o sistema procura o anúncio antes de qualquer nova tentativa. Referência: a ficha.</summary>
    public const string ListingPublishChecking = "listing_publish_checking";

    /// <summary>
    /// MKT-06d CA 10: o canal reprovou o anúncio publicado pelo sistema (pediu correção, escondeu ou cancelou). Informativo, fora da contagem de erro. Referência: a
    /// ficha. (O <c>listing_rejected</c> da importação já existia, para anúncio fora da forma.)
    /// </summary>
    public const string ListingChannelRejected = "listing_channel_rejected";

    /// <summary>MKT-06f CA 4 (R-22): o conteúdo lido do canal difere do último publicado pelo ERP ("Alterado no canal"). Informativo. Referência: a ficha.</summary>
    public const string ListingChangedInChannel = "listing_changed_in_channel";

    /// <summary>MKT-06f CA 2: o canal recusou as alterações enviadas ("Alteração recusada pelo canal"). Informativo. Referência: a ficha.</summary>
    public const string ListingUpdateRejected = "listing_update_rejected";

    /// <summary>MKT-06f CA 7 a 9: o canal recusou pausar, reativar ou encerrar. Informativo. Referência: o anúncio no canal.</summary>
    public const string ListingStatusRejected = "listing_status_rejected";

    /// <summary>MKT-06d CA 7: a conferência achou mais de um anúncio criado depois da tentativa: "Pode haver anúncio em dobro: confira no canal". Referência: a ficha.</summary>
    public const string ListingPossibleDuplicate = "listing_possible_duplicate";

    /// <summary>
    /// MKT-01i CA 6: o canal informou uma ocorrência de tipo ou situação que o conector não conhece; entrou como reclamação aberta. Informativo. Referência: o
    /// código do canal (forma de id), nunca dado do comprador.
    /// </summary>
    public const string IncidentUnknown = "incident_unknown";

    /// <summary>Tipos que não podem esperar a pessoa abrir o sistema: além do sino, saem por e-mail agrupado (MKT-00d2).</summary>
    public static readonly IReadOnlyList<string> Urgent = [SoldWithoutStock, ShippingDeadline];

    public static bool IsUrgent(string kind) => Urgent.Contains(kind);
}

/// <summary>
/// Regras puras da fila (testadas em unidade): janela do orçamento, espera crescente com variação, piso e teto do tempo pedido pelo canal (entrada não
/// confiável) e fatia do orçamento reservada a avisos. Nenhum número de canal aqui: os limites vêm do <c>Limits</c> do conector.
/// </summary>
public static class SyncPolicy
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static DateTimeOffset WindowOf(DateTimeOffset at) => new(at.Ticks - (at.Ticks % Window.Ticks), TimeSpan.Zero);

    public static DateTimeOffset NextWindow(DateTimeOffset at) => WindowOf(at) + Window;

    /// <summary>Espera da n-ésima tentativa (1, 2, ...): base × 2^(n-1) com teto, mais variação de até 20% para as contas não baterem juntas. <paramref name="jitter"/> em [0, 1).</summary>
    public static TimeSpan Backoff(int attempt, TimeSpan baseDelay, TimeSpan maxDelay, double jitter)
    {
        var exponent = Math.Clamp(attempt - 1, 0, 20);
        var seconds = Math.Min(baseDelay.TotalSeconds * Math.Pow(2, exponent), maxDelay.TotalSeconds);
        var varied = seconds * (1 + (Math.Clamp(jitter, 0, 0.999999) * 0.2));
        return TimeSpan.FromSeconds(Math.Min(varied, maxDelay.TotalSeconds * 1.2));
    }

    /// <summary>
    /// Tempo pedido pelo canal: entrada não confiável. Sem valor, zero ou negativo vale a espera crescente (<paramref name="fallback"/>); com valor, entre o piso e o teto.
    /// </summary>
    public static TimeSpan ClampRetryAfter(TimeSpan? requested, TimeSpan floor, TimeSpan ceiling, TimeSpan fallback)
    {
        if (requested is not { } value || value <= TimeSpan.Zero)
        {
            return fallback < floor ? floor : fallback > ceiling ? ceiling : fallback;
        }

        return value < floor ? floor : value > ceiling ? ceiling : value;
    }

    /// <summary>Quantas chamadas da janela os pedidos nascidos de aviso podem gastar: a fatia do limite da conta, no mínimo uma.</summary>
    public static int NoticeAllowance(int callsPerWindow, double slice) => Math.Max(1, (int)Math.Floor(callsPerWindow * Math.Clamp(slice, 0, 1)));
}
