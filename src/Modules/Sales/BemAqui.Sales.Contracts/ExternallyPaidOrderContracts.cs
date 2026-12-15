using BemAqui.SharedKernel;

namespace BemAqui.Sales.Contracts;

/// <summary>
/// Linha do pedido pago fora (MKT-00i1): produto já ligado (a linha sem vínculo não chega aqui), quantidade, o <b>preço praticado</b> lá (unitário, 2 casas) e o
/// desconto da linha concedido lá.
/// </summary>
public sealed record ExternallyPaidOrderLine(Guid ProductId, decimal Quantity, decimal UnitPrice, decimal Discount = 0);

/// <summary>
/// Como o pedido pago fora mexe no estoque da empresa (MKT-00i2, A-6). <see cref="Reserve"/> é o de sempre: reserva o que houver no local e a venda baixa.
/// <see cref="NoMovement"/>: a mercadoria não sai do estoque da empresa (despachada do centro de distribuição de quem vendeu, D-15): sem reserva e sem baixa.
/// Decisão de quem chama o contrato, por pedido; nunca de tela nem de corpo de requisição.
/// </summary>
public enum ExternallyPaidStockHandling
{
    Reserve,
    NoMovement,
}

/// <summary>
/// Endereço de entrega do pedido pago fora (MKT-00i2 CA 12): <b>cópia no documento</b>, nunca altera o cadastro do cliente. Dado pessoal: mascarado na
/// auditoria, fora de evento, de webhook, de notificação e de log; na API e na tela, só cidade e UF. Tudo veio de fora e é validado como não confiável
/// (CEP com 8 dígitos, UF válida, município IBGE com 7 dígitos, textos sem HTML e cortados no tamanho da coluna).
/// </summary>
public sealed record ExternallyPaidShipTo(
    [property: PersonalData] string? Name, [property: PersonalData] string? Zip, [property: PersonalData] string? Street, [property: PersonalData] string? Number,
    [property: PersonalData] string? Complement, [property: PersonalData] string? District, string? City, [property: PersonalData] string? IbgeCode, string? State,
    [property: PersonalData] string? Notes = null)
{
    /// <summary>Revisão B2: nunca o endereço em texto (log, exceção, depuração); só cidade e UF.</summary>
    public override string ToString() => "ExternallyPaidShipTo { City = " + City + ", State = " + State + " }";
}

/// <summary>
/// Pedido pago fora a importar (MKT-00i1, A-5): tudo veio de fora e é validado como não confiável. <see cref="ExternalKey"/> é a chave opaca (até 80 caracteres;
/// quem chama monta, por exemplo <c>&lt;fonte&gt;:&lt;conta&gt;:&lt;id&gt;</c>); <see cref="ExternalSource"/> diz de onde veio (texto curto escolhido por quem chama);
/// <see cref="ExternalAccountRef"/> e <see cref="ExternalNumber"/> são a conta e o número de fora. <see cref="Paid"/> falso nasce aberto até <see cref="HoldUntil"/>.
/// <see cref="ActorLabel"/> é o autor na linha do tempo, sem dado pessoal. MKT-00i2: <see cref="ShippingAmount"/> é o frete pago pelo comprador (soma no total,
/// fora da base de desconto e do mínimo); <see cref="ShipTo"/>, <see cref="ShipBy"/> e <see cref="ShippingMethod"/> são a entrega; <see cref="StockHandling"/>
/// diz se o pedido reserva e baixa do estoque da empresa.
/// </summary>
public sealed record ExternallyPaidOrderImport(
    SalesOrderOrigin Origin,
    string ExternalKey,
    string ExternalSource,
    Guid? ExternalAccountRef,
    string? ExternalNumber,
    SaleChannel SaleChannel,
    Guid CustomerId,
    Guid? StockLocationId,
    IReadOnlyList<ExternallyPaidOrderLine> Lines,
    decimal OrderDiscount,
    bool Paid,
    DateTimeOffset? HoldUntil,
    string ActorLabel,
    string? Note = null,
    Guid? StoreId = null,
    decimal ShippingAmount = 0,
    ExternallyPaidShipTo? ShipTo = null,
    DateTimeOffset? ShipBy = null,
    SalesOrderShippingMethod? ShippingMethod = null,
    ExternallyPaidStockHandling StockHandling = ExternallyPaidStockHandling.Reserve);

/// <summary>
/// Mudança da entrega do pedido pago fora (MKT-00i2 CA 13): a fonte mudou o endereço ou o prazo, ou uma pessoa corrigiu o endereço (MKT-00o). Campo nulo fica
/// como está; <see cref="ShipTo"/> informado troca o endereço inteiro. <see cref="ActorUserId"/> é a pessoa (nulo = sistema, pelo <c>actorLabel</c>).
/// <see cref="ExternalSource"/> e <see cref="ExternalAccountRef"/> são os mesmos da importação: o pedido só é achado com a chave, a fonte e a conta (revisão B10).
/// </summary>
public sealed record ExternallyPaidDeliveryUpdate(string ExternalSource, Guid? ExternalAccountRef, ExternallyPaidShipTo? ShipTo = null, DateTimeOffset? ShipBy = null,
    SalesOrderShippingMethod? ShippingMethod = null, Guid? ActorUserId = null);

/// <summary>
/// Resultado da importação: gravado ou já existente (reentrega). <see cref="StockShortage"/> ficou só por compatibilidade: desde a MKT-00i2 (D-07) o pedido
/// entra sempre, com a falta marcada, e o contrato <b>nunca</b> devolve este valor.
/// </summary>
public enum ExternallyPaidOrderOutcome
{
    Imported,
    Replayed,
    StockShortage,
}

/// <summary>
/// Falta de saldo de um item na reserva do disponível (MKT-00i2 CA 5; o kit falta pelos componentes): o pedido (na unidade de estoque) e o que ficou
/// reservado no local. <see cref="Missing"/> é a falta.
/// </summary>
public sealed record ExternallyPaidStockShortage(Guid ItemId, decimal Requested, decimal Reserved)
{
    public decimal Missing => Math.Max(0m, Requested - Reserved);
}

/// <summary>
/// O que a importação devolveu. <see cref="Replayed"/> verdadeiro: o pedido já existia (nada novo); <see cref="Diverged"/>: a reentrega tinha linhas ou valores
/// diferentes, e o pedido <b>não</b> foi editado (quem chama trata). MKT-00i2: com falta de saldo o pedido é gravado mesmo assim,
/// <see cref="SoldWithoutStock"/> fica verdadeiro e <see cref="Shortages"/> lista as faltas por item (na importação que gravou).
/// </summary>
public sealed record ExternallyPaidOrderImported(
    ExternallyPaidOrderOutcome Outcome,
    Guid? OrderId,
    string? Number,
    SalesOrderStatus? Status,
    Guid? SaleId,
    bool Replayed,
    bool Diverged,
    IReadOnlyList<ExternallyPaidStockShortage> Shortages,
    bool SoldWithoutStock = false);

/// <summary>
/// Conferência do estoque do pedido pago fora que entrou sem saldo (MKT-00j2 CA 11): <see cref="Complete"/> verdadeiro quando nada mais falta (o pedido aberto
/// tem a reserva inteira; o pago já baixou tudo; o sem movimento de estoque e o cancelado não esperam nada). <see cref="Shortages"/> são as faltas que ficaram.
/// </summary>
public sealed record ExternallyPaidStockCheck(bool Complete, IReadOnlyList<ExternallyPaidStockShortage> Shortages);

/// <summary>
/// A entrega do pedido pago fora como está gravada (MKT-00o CA 5): o endereço inteiro (dado pessoal: só quem chama com a permissão própria o mostra), o prazo,
/// a forma, a situação do pedido e se a entrega ainda muda (antes do envio). <see cref="ShipTo"/> nulo: a fonte não mandou endereço.
/// </summary>
public sealed record ExternallyPaidDelivery(ExternallyPaidShipTo? ShipTo, DateTimeOffset? ShipBy, SalesOrderShippingMethod? ShippingMethod, SalesOrderStatus Status,
    bool CanChange);

/// <summary>
/// Contrato neutro de escrita do <b>pedido pago fora</b> (MKT-00i1, A-5): serve ao módulo de canais agora e à loja virtual depois, sem nome de canal. Não tem rota HTTP;
/// só os módulos da lista permitida (teste de arquitetura) o referenciam. O pedido nasce aberto (com a reserva) ou pago (direto em <c>Paid</c>, virando venda
/// com a forma de sistema "Pago fora"), com o preço praticado, sem título do ERP, sem boleto e sem passar por <c>Draft</c> nem <c>AwaitingPayment</c>.
/// <para>
/// <b>Chamar sem alterações pendentes</b> no contexto do escopo (senão, <see cref="InvalidOperationException"/>): o comando grava na transação de quem chama,
/// num savepoint, ou numa transação própria quando não há uma; no caminho de erro, desfaz o savepoint e nada do comando fica rastreado.
/// </para>
/// </summary>
public interface IExternallyPaidOrders
{
    /// <summary>
    /// Importa (idempotente pela origem e pela chave externa; dois envios ao mesmo tempo gravam um só). A reentrega já paga de um pedido que ficou aberto
    /// segue pelo <see cref="MarkPaidAsync"/>.
    /// </summary>
    Task<Result<ExternallyPaidOrderImported>> ImportAsync(ExternallyPaidOrderImport order, CancellationToken cancellationToken = default);

    /// <summary>
    /// O pedido aberto foi pago lá: vai a <c>Paid</c> e vira venda uma vez só (chamado de novo, ou em paralelo, devolve o mesmo). <c>NotFound</c> quer dizer
    /// que a importação ainda não chegou (ou se perdeu): quem chama tenta de novo mais tarde, ou reenvia o pedido pago pelo <see cref="ImportAsync"/>.
    /// </summary>
    Task<Result<ExternallyPaidOrderImported>> MarkPaidAsync(SalesOrderOrigin origin, string externalKey, string actorLabel, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00i2 CA 13: muda só a entrega (endereço, prazo de despacho, forma de envio) antes de <c>Shipped</c>; registra na linha do tempo quem mudou, sem o
    /// endereço no texto. Enviado ou entregue: 409 <c>order_already_shipped</c>. Pedido de outra fonte ou inexistente: <c>NotFound</c>.
    /// </summary>
    Task<Result<ExternallyPaidOrderImported>> UpdateDeliveryAsync(SalesOrderOrigin origin, string externalKey, ExternallyPaidDeliveryUpdate update, string actorLabel,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00j2 CA 11 ("Vendido sem saldo"): entrou saldo, completa a reserva do pedido <b>aberto</b> com o disponível (mesma regra da importação: kit pelos
    /// componentes, serviço fora; idempotente, com a trava do pedido) e diz o que ainda falta. O pedido pago já virou venda: a falta é do Estoque e fecha quando
    /// a baixa da venda fecha. <c>NotFound</c>: chave, fonte ou conta que não são do pedido.
    /// </summary>
    Task<Result<ExternallyPaidStockCheck>> CompleteReservationAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00k1 (A-5): a fonte cancelou o pedido lá. Caminho próprio, de sistema, que <b>não</b> reaproveita a rota de cancelamento de pessoa e só vale para pedido
    /// pago fora (pela fonte e pela conta, como no <see cref="UpdateDeliveryAsync"/>): sem <c>sales.approve</c> e sem "Já devolvi o valor ao cliente" (o reembolso é
    /// de lá). Sem nota ativa, cancela sozinho até a separação (<c>Picked</c>): libera a reserva e, pago em diante, estorna a venda pelo caminho de hoje (a baixa de
    /// estoque volta pelo <c>SaleCancelled</c>; venda sem movimento não mexe no estoque), sem nenhum lançamento de dinheiro. Com nota autorizada ou em
    /// processamento, <b>nada muda</b> e volta <see cref="ExternallyPaidCancelOutcome.NeedsInvoiceAction"/>: a nota é da pessoa, no Fiscal. Já cancelado: devolve
    /// <see cref="ExternallyPaidCancelOutcome.Cancelled"/> com <see cref="ExternallyPaidCancelResult.AlreadyCancelled"/> (idempotente). Corrida com outra escrita:
    /// a trava do pedido decide; a perdedora relê e decide de novo uma vez. Pedido de outra fonte, de outra conta ou inexistente: <c>NotFound</c>.
    /// Revisão A1 (PO): enviado ou entregue, o estorno mexe no estoque e exige a confirmação de uma pessoa. Sem <see cref="ExternallyPaidCancel.ConfirmedBy"/>, só
    /// solta o que ainda for reserva e volta <see cref="ExternallyPaidCancelOutcome.NeedsReturn"/>; com ele (o clique de "Confirmar cancelamento"), cancela e
    /// estorna em nome dessa pessoa.
    /// </summary>
    Task<Result<ExternallyPaidCancelResult>> CancelFromSourceAsync(Guid orderId, ExternallyPaidCancel cancel, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o CA 5: a entrega do pedido pago fora pela chave, a fonte e a conta (as da importação). Só leitura; quem chama registra a leitura e decide a máscara.
    /// Outra fonte, outra conta ou inexistente: <c>NotFound</c>.
    /// </summary>
    Task<Result<ExternallyPaidDelivery>> GetDeliveryAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o CA 8 (eliminação do dado do comprador): apaga o endereço de entrega dos pedidos pagos fora dados (ficam cidade e UF, para a receita por região);
    /// pedido que não é pago fora é ignorado. Não muda situação, valores, nota, título nem estoque. Idempotente; devolve quantos mudaram. Chamar sem alterações
    /// pendentes no contexto (grava sozinho).
    /// </summary>
    Task<int> PurgeDeliveryDataAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o CA 9: dos clientes dados, os que têm outro documento de venda além dos pedidos pagos fora da origem informada (pedido de outra origem ou venda
    /// direta, como a do caixa): esses cadastros têm outro motivo para existir e não são anonimizados pela eliminação do módulo.
    /// </summary>
    Task<IReadOnlySet<Guid>> CustomersWithOtherSalesAsync(IReadOnlyCollection<Guid> customerIds, SalesOrderOrigin origin, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cancelamento vindo da fonte (MKT-00k1): <see cref="Reason"/> é o motivo gravado no pedido (3 a 200 caracteres, sem dado pessoal), <see cref="TimelineText"/> o
/// texto da linha do tempo ("Cancelado pelo comprador no canal") e <see cref="ActorLabel"/> o autor ("Integração {canal} (conta {apelido})").
/// <see cref="ConfirmedBy"/>: a pessoa que confirmou o cancelamento de pedido enviado ou entregue (revisão A1); nulo no caminho automático.
/// </summary>
public sealed record ExternallyPaidCancel(string ExternalSource, Guid? ExternalAccountRef, string Reason, string TimelineText, string ActorLabel, Guid? ConfirmedBy = null);

/// <summary>O que o cancelamento vindo da fonte fez: cancelou (ou já estava cancelado) ou parou na nota, que é da pessoa.</summary>
public enum ExternallyPaidCancelOutcome
{
    Cancelled,
    NeedsInvoiceAction,

    /// <summary>Enviado ou entregue (revisão A1): nada foi estornado; a pessoa confirma o cancelamento quando a devolução chegar.</summary>
    NeedsReturn,
}

/// <summary>
/// Resultado do <see cref="IExternallyPaidOrders.CancelFromSourceAsync"/>. <see cref="InvoiceProcessing"/>: a nota está em processamento (ou contingência) na
/// SEFAZ; quem chama reconsulta depois. <see cref="InvoiceId"/> é a nota que segurou o cancelamento (só o id; o resto se lê no Fiscal).
/// </summary>
public sealed record ExternallyPaidCancelResult(ExternallyPaidCancelOutcome Outcome, bool AlreadyCancelled, bool InvoiceProcessing, Guid? InvoiceId, SalesOrderStatus Status);
