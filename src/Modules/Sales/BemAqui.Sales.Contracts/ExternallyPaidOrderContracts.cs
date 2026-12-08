using BemAqui.SharedKernel;

namespace BemAqui.Sales.Contracts;

/// <summary>
/// Linha do pedido pago fora (MKT-00i1): produto já ligado (a linha sem vínculo não chega aqui), quantidade, o <b>preço praticado</b> lá (unitário, 2 casas) e o
/// desconto da linha concedido lá.
/// </summary>
public sealed record ExternallyPaidOrderLine(Guid ProductId, decimal Quantity, decimal UnitPrice, decimal Discount = 0);

/// <summary>
/// Pedido pago fora a importar (MKT-00i1, A-5): tudo veio de fora e é validado como não confiável. <see cref="ExternalKey"/> é a chave opaca (até 80 caracteres;
/// quem chama monta, por exemplo <c>&lt;fonte&gt;:&lt;conta&gt;:&lt;id&gt;</c>); <see cref="ExternalSource"/> diz de onde veio (texto curto escolhido por quem chama);
/// <see cref="ExternalAccountRef"/> e <see cref="ExternalNumber"/> são a conta e o número de fora. <see cref="Paid"/> falso nasce aberto até <see cref="HoldUntil"/>.
/// <see cref="ActorLabel"/> é o autor na linha do tempo, sem dado pessoal.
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
    Guid? StoreId = null);

/// <summary>Resultado da importação: gravado, já existente (reentrega) ou sem saldo para reservar (nada gravado).</summary>
public enum ExternallyPaidOrderOutcome
{
    Imported,
    Replayed,
    StockShortage,
}

/// <summary>Falta de saldo de um item na reserva (o kit falta pelos componentes): pedido, disponível no local.</summary>
public sealed record ExternallyPaidStockShortage(Guid ItemId, decimal Requested, decimal Available);

/// <summary>
/// O que a importação devolveu. <see cref="Replayed"/> verdadeiro: o pedido já existia (nada novo); <see cref="Diverged"/>: a reentrega tinha linhas ou valores
/// diferentes, e o pedido <b>não</b> foi editado (quem chama trata). Na falta de saldo, <see cref="OrderId"/> é nulo e <see cref="Shortages"/> lista as faltas.
/// </summary>
public sealed record ExternallyPaidOrderImported(
    ExternallyPaidOrderOutcome Outcome,
    Guid? OrderId,
    string? Number,
    SalesOrderStatus? Status,
    Guid? SaleId,
    bool Replayed,
    bool Diverged,
    IReadOnlyList<ExternallyPaidStockShortage> Shortages);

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
}
