using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// <see cref="IChannelReceivables"/> (MKT-00l CA 8, 9, 11, 12 e 13): um título por pedido de venda, de origem <see cref="DocumentOrigin.MarketplaceOrder"/>, contra o
/// terceiro do canal, na conta de receita das vendas (a mesma do recebível de venda). O título vale o líquido e guarda bruto, tarifa esperada e líquido, com o
/// vencimento e a data de liquidação na data prevista do repasse. <b>Grava o valor</b>: duas execuções ao mesmo tempo deixam um título (índice único
/// <see cref="OriginIndex"/>; a segunda relê o que a primeira gravou). Com baixa ativa, nada muda. Nada aqui lança despesa nem receita: a receita entra pela venda (A-9).
/// </summary>
public sealed class ChannelReceivableWriter(IFinanceDb db, INumberSequence numbers, SaleReceivableWriter sales, TimeProvider clock) : IChannelReceivables
{
    /// <summary>Um título por pedido de venda na origem do canal (CA 11).</summary>
    public const string OriginIndex = "ux_receivables_marketplace_order";

    public const string CancelReason = "Pedido do canal cancelado";

    /// <summary>Canal de venda do título (o mesmo texto do canal &quot;Marketplace&quot; das vendas).</summary>
    public const string MarketplaceChannel = "Marketplace";

    private const DocumentOrigin Origin = DocumentOrigin.MarketplaceOrder;

    public async Task<Result<ChannelReceivableWrite>> PostAsync(ChannelReceivablePost post, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (Invalid(post) is { } invalid)
        {
            return invalid;
        }

        var net = post.Gross - post.ExpectedFee;
        var due = post.SettlementDate < post.IssueDate ? post.IssueDate : post.SettlementDate;
        for (var attempt = 0; ; attempt++)
        {
            var receivable = await db.Receivables.FirstOrDefaultAsync(r => r.Origin == Origin && r.OriginId == post.SalesOrderId, cancellationToken);
            if (receivable is null)
            {
                if (await sales.RevenueAccountAsync(cancellationToken) is not { } account)
                {
                    return Error.Validation("sales_revenue_account_missing", "Cadastre uma conta de receita no plano de contas para os recebíveis de venda.");
                }

                receivable = new Receivable
                {
                    Number = await numbers.NextAsync(ReceivableService.DocType, cancellationToken), PartyId = post.PartyId, Description = Cut(post.Description), AccountId = account,
                    CostCenterId = post.CostCenterId, IssueDate = post.IssueDate, DueDate = due, SettlementDate = due, Status = ReceivableStatus.Open, Origin = Origin,
                    OriginId = post.SalesOrderId, SaleChannel = MarketplaceChannel, GrossAmount = post.Gross, ExpectedFee = post.ExpectedFee, NetAmount = net,
                    Amount = net, CreatedAt = clock.GetUtcNow(),
                };
                db.Receivables.Add(receivable);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return Write(receivable, ChannelReceivableOutcome.Created);
                }
                catch (DbUpdateException ex) when (attempt == 0 && DbErrors.IsUniqueViolation(ex, OriginIndex))
                {
                    // CA 11: a outra execução gravou primeiro. Solta o título desta e relê o dela (grava o valor, não soma).
                    db.Entry(receivable).State = EntityState.Detached;
                    continue;
                }
            }

            if (await HasSettlementsAsync(receivable.Id, cancellationToken))
            {
                return Write(receivable, ChannelReceivableOutcome.AlreadySettled);
            }

            if (receivable.Status != ReceivableStatus.Cancelled && receivable.GrossAmount == post.Gross && receivable.ExpectedFee == post.ExpectedFee
                && receivable.NetAmount == net && receivable.DueDate == due && receivable.CostCenterId == post.CostCenterId)
            {
                return Write(receivable, ChannelReceivableOutcome.Unchanged);
            }

            receivable.GrossAmount = post.Gross;
            receivable.ExpectedFee = post.ExpectedFee;
            receivable.NetAmount = net;
            receivable.Amount = net;
            receivable.DueDate = due;
            receivable.SettlementDate = due;
            receivable.CostCenterId = post.CostCenterId;
            receivable.Description = Cut(post.Description);
            if (receivable.Status == ReceivableStatus.Cancelled)
            {
                receivable.Status = ReceivableStatus.Open;
                receivable.CancelReason = null;
                receivable.CancelledAt = null;
                receivable.CancelledBy = null;
            }

            receivable.Recalculate([]);
            await db.SaveChangesAsync(cancellationToken);
            return Write(receivable, ChannelReceivableOutcome.Updated);
        }
    }

    public async Task<Result<ChannelReceivableWrite>> CancelAsync(Guid salesOrderId, CancellationToken cancellationToken = default)
    {
        var receivable = await db.Receivables.FirstOrDefaultAsync(r => r.Origin == Origin && r.OriginId == salesOrderId, cancellationToken);
        if (receivable is null)
        {
            return Error.NotFound("receivable_not_found", "O pedido do canal não tem título.");
        }

        if (await HasSettlementsAsync(receivable.Id, cancellationToken))
        {
            // CA 13: já liquidado; o título fica como está e o repasse resolve com a linha de estorno (MKT-00m1).
            return Write(receivable, ChannelReceivableOutcome.AlreadySettled);
        }

        if (receivable.Status == ReceivableStatus.Cancelled)
        {
            return Write(receivable, ChannelReceivableOutcome.Unchanged);
        }

        receivable.Status = ReceivableStatus.Cancelled;
        receivable.CancelReason = CancelReason;
        receivable.CancelledAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return Write(receivable, ChannelReceivableOutcome.Cancelled);
    }

    public async Task<ChannelReceivableView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken = default)
    {
        var receivable = await db.Receivables.AsNoTracking().FirstOrDefaultAsync(r => r.Origin == Origin && r.OriginId == salesOrderId, cancellationToken);
        return receivable is null
            ? null
            : new ChannelReceivableView(receivable.Id, receivable.Number, receivable.Status, receivable.GrossAmount ?? receivable.Amount, receivable.ExpectedFee ?? 0m,
                receivable.NetAmount ?? receivable.Amount, receivable.Balance, receivable.DueDate, await HasSettlementsAsync(receivable.Id, cancellationToken));
    }

    private static Error? Invalid(ChannelReceivablePost post)
    {
        if (post.SalesOrderId == Guid.Empty || post.PartyId == Guid.Empty || string.IsNullOrWhiteSpace(post.Description))
        {
            return Error.Validation("channel_receivable_invalid", "Título do pedido do canal sem pedido, terceiro ou descrição.");
        }

        // Líquido nunca negativo nem zero: tarifa maior ou igual ao bruto não vira título (o pedido fica com "Tarifas a confirmar").
        if (post.Gross <= 0 || post.ExpectedFee < 0 || post.ExpectedFee >= post.Gross || decimal.Round(post.Gross, 2) != post.Gross || decimal.Round(post.ExpectedFee, 2) != post.ExpectedFee)
        {
            return Error.Validation("channel_receivable_amounts", "O líquido tem de ser o bruto menos a tarifa esperada, maior que zero e em centavos.");
        }

        return null;
    }

    private Task<bool> HasSettlementsAsync(Guid receivableId, CancellationToken cancellationToken) =>
        db.ReceivableSettlements.AnyAsync(s => s.ReceivableId == receivableId && s.ReversedAt == null, cancellationToken);

    private static ChannelReceivableWrite Write(Receivable receivable, ChannelReceivableOutcome outcome) =>
        new(receivable.Id, receivable.Number, outcome, receivable.GrossAmount ?? receivable.Amount, receivable.ExpectedFee ?? 0m, receivable.NetAmount ?? receivable.Amount);

    private static string Cut(string text) => text.Length <= 200 ? text : text[..200];
}
