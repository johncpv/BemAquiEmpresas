using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;

namespace BemAqui.Sales.Application;

/// <summary>
/// Como o estoque trata o item na devolução (revisão M2): <c>Stock</c> entra pelo motor; <c>Manual</c> (lote ou série) fica para o estoquista lançar pelo Estoque;
/// <c>None</c> (serviço ou item fora do estoque) não mexe no estoque.
/// </summary>
public static class OrderReturnStockHandling
{
    public const string Stock = "Stock";
    public const string Manual = "Manual";
    public const string None = "None";
}

/// <summary>Um componente do kit na tela de devolução (CA 9): o item, o nome, quanto vai por kit (composição gravada na venda) e como o estoque o trata.</summary>
public sealed record OrderReturnKitPart(Guid ItemId, string Description, decimal QuantityPerKit, string StockHandling);

/// <summary>Linha da venda na tela de devolução (CA 3): vendido, já devolvido e o que ainda pode voltar; kit traz os componentes; <c>StockHandling</c> diz se
/// a linha entra pelo motor, fica para o estoquista (lote ou série) ou não mexe no estoque.</summary>
public sealed record OrderReturnSaleLine(
    Guid SaleLineId, string Description, string UnitCode, decimal Sold, decimal Returned, decimal Returnable, decimal UnitAmount, IReadOnlyList<OrderReturnKitPart>? Kit,
    string StockHandling);

/// <summary>Linha de uma devolução fora do caixa: o que voltou, o valor, o destino ("Volta ao estoque" ou "Não volta", com o motivo) e a nota de estoque.</summary>
public sealed record OrderReturnLineView(
    Guid Id, Guid SaleLineId, string Description, decimal Quantity, decimal Amount, ReturnDestination Destination, string? LossReason, string? LossLabel, string? Note,
    string? StockNote, IReadOnlyList<ReturnComponentOutcome>? Components);

/// <summary>Uma devolução fora do caixa (aba Devoluções): situação, total, local da entrada, efeito gravado e as linhas.</summary>
public sealed record OrderReturnView(
    Guid Id, string Number, SaleReturnStatus Status, decimal Total, Guid? StockLocationId, string? StockLocationName, string? EffectSummary, DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt, IReadOnlyList<OrderReturnLineView> Lines);

/// <summary>
/// A nota de devolução (CA 13): a venda tem nota autorizada, a situação ("Falta emitir"; esta história não emite) e o id da nota da venda para abrir no Fiscal
/// (só para quem tem <c>fiscal.approve</c>).
/// </summary>
public sealed record OrderReturnInvoiceStep(bool Required, string Status, string Label, Guid? SaleInvoiceId, bool CanIssue);

/// <summary>Opção de local de destino (CA 7): os locais ativos; o do pedido vem marcado.</summary>
public sealed record OrderReturnLocationOption(Guid Id, string Name, bool IsOrderLocation);

/// <summary>
/// A tela "Registrar devolução" e a aba Devoluções do pedido (CA 3, 10, 13 e 18). <c>Available</c> falso traz o motivo (<c>UnavailableReason</c>); sem movimento
/// de estoque (<c>WithoutStockMovement</c>), não há passo de estoque. <c>Open</c> é a devolução em registro (ainda sem efeito), para continuar.
/// </summary>
public sealed record OrderReturnsView(
    Guid SalesOrderId, string OrderNumber, Guid? SaleId, string? SaleNumber, bool Available, string? UnavailableReason, bool WithoutStockMovement, string? WithoutStockNotice,
    Guid? DefaultLocationId, IReadOnlyList<OrderReturnLocationOption> Locations, IReadOnlyList<OrderReturnSaleLine> Lines, OrderReturnInvoiceStep Invoice,
    OrderReturnView? Open, IReadOnlyList<OrderReturnView> Returns, string RefundNotice);

/// <summary>Uma linha do que voltou: a linha da venda e a quantidade.</summary>
public sealed record OrderReturnLineInput(Guid SaleLineId, decimal Quantity);

/// <summary>Registrar (passo "O que voltou"): as linhas e quantidades. Nada muda no estoque nem na venda até "Dar entrada".</summary>
public sealed record OrderReturnRegisterInput(IReadOnlyList<OrderReturnLineInput>? Lines);

/// <summary>O destino de um componente do kit (CA 9).</summary>
public sealed record OrderReturnComponentDecision(Guid ItemId, bool Restock, string? LossReason);

/// <summary>O destino de uma linha (CA 7): volta ao estoque ou não volta, com o motivo da lista fixa e um texto curto opcional.</summary>
public sealed record OrderReturnLineDecision(Guid SaleLineId, bool Restock, string? LossReason, string? Note, IReadOnlyList<OrderReturnComponentDecision>? Components);

/// <summary>"Dar entrada" (CA 7 e 8): o local de destino (o do pedido quando vazio) e o destino de cada linha. Na venda sem movimento de estoque, só confirma.</summary>
public sealed record OrderReturnCompleteInput(Guid? LocationId, IReadOnlyList<OrderReturnLineDecision>? Lines);

/// <summary>Resultado de "Dar entrada": a devolução, a mensagem ("Entrada feita") e o próximo passo (<c>issue_return_invoice</c> ou <c>view_payouts</c>).</summary>
public sealed record OrderReturnCompleted(OrderReturnView Return, string Message, string NextStep);
