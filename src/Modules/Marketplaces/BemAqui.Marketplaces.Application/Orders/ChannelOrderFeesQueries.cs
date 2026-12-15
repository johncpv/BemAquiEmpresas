using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Uma tarifa na tela: tipo, rótulo, valor positivo, sentido e origem ("informada pelo canal").</summary>
public sealed record ChannelOrderFeeView(string Kind, string Label, decimal Amount, string Direction, string Stage, string Source, string SourceLabel);

/// <summary>O título contra o canal no bloco "Financeiro" (só com <c>finance.view</c>). <c>PayoutOverdue</c>: aberto e com a data do repasse vencida ("Repasse atrasado").</summary>
public sealed record ChannelOrderReceivableView(
    Guid Id, string Number, string Status, decimal Gross, decimal ExpectedFee, decimal Net, decimal Balance, DateOnly? DueDate, bool HasSettlement, bool PayoutOverdue);

/// <summary>
/// Os blocos "Tarifas do canal" e "Financeiro" do pedido do canal (MKT-00l CA 21 e 22). <c>FeesState</c>: <c>NotInformed</c>, <c>Informed</c> ou <c>ToConfirm</c>
/// ("Tarifas a confirmar"). <c>Stage</c> é <c>Expected</c> ("Previsto") até o repasse. Sem <c>finance.view</c>, as tarifas e o líquido aparecem, o título não.
/// </summary>
public sealed record ChannelOrderFeesDto(
    Guid OrderId, string FeesState, string Stage, IReadOnlyList<ChannelOrderFeeView> Fees, decimal? Total, decimal? Gross, decimal? Net, DateOnly? ExpectedPayoutDate,
    bool PayoutDateToConfirm, bool Imported, bool PaidInChannel, bool CanRefresh, bool CanSeeReceivable, ChannelOrderReceivableView? Receivable,
    IReadOnlyList<ChannelOrderPendingView> FinancePendings);

public sealed record ChannelOrderFeesRefresh(Guid OrderId, bool Queued);

/// <summary>
/// Leitura das tarifas do pedido e "Atualizar tarifas" (MKT-00l CA 21 e 22). O id do pedido vem da URL, no banco do tenant: inexistente ou de outra empresa, 404. Nenhuma
/// rota aceita título, valor de tarifa ou terceiro: "Atualizar tarifas" só enfileira a leitura (o executor lê no canal).
/// </summary>
public sealed class ChannelOrderFeesQueries(
    IMarketplacesDb db, IChannelReceivables receivables, IPermissionChecker permissions, ISyncQueue queue, ConnectorResolver connectors, TenantContextHolder tenant,
    TimeProvider clock)
{
    private static readonly string[] FinancePendingKinds = [ChannelOrderPendingKinds.FeesChangedAfterSettlement, ChannelOrderPendingKinds.CancelledAfterSettlement];

    public async Task<Result<ChannelOrderFeesDto>> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().Include(o => o.Fees).Include(o => o.Pendings).AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId).Select(a => new { a.Status, a.Channel }).FirstAsync(cancellationToken);
        var fees = order.Fees.Where(f => f.Stage == ChannelFeeStage.Expected)
            .OrderBy(f => ChannelFeeKinds.All.ToList().IndexOf(f.Kind)).ThenBy(f => f.ExternalRef, StringComparer.Ordinal)
            .Select(f => new ChannelOrderFeeView(f.Kind, ChannelFeeKinds.Label(f.Kind), f.Amount, f.Direction.ToString(), f.Stage.ToString(), f.Source.ToString(),
                "informada pelo canal"))
            .ToList();

        // CA 21: sem finance.view (ou sem o módulo), nem o número nem o link do título.
        var canSee = tenant.Resolved?.IsReleased(ChannelOrderFeesService.FinanceModule) == true && await permissions.HasPermissionAsync("finance", "view", cancellationToken);
        ChannelOrderReceivableView? receivable = null;
        if (canSee && order.SalesOrderId is { } salesOrderId && order.ReceivableId is not null && await receivables.FindAsync(salesOrderId, cancellationToken) is { } found)
        {
            var open = found.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid;
            receivable = new ChannelOrderReceivableView(found.Id, found.Number, found.Status.ToString(), found.Gross, found.ExpectedFee, found.Net, found.Balance, found.DueDate,
                found.HasSettlement, open && found.DueDate < BusinessTime.Today(clock));
        }

        var canFiscal = !order.Pendings.Any(p => p.ResolvedAt is null && FinancePendingKinds.Contains(p.Kind) && ChannelOrderPendingKinds.FiscalOnly.Contains(p.Kind))
            || await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken);
        var pendings = order.Pendings.Where(p => p.ResolvedAt is null && FinancePendingKinds.Contains(p.Kind))
            .Select(p => new ChannelOrderPendingView(p.Id, p.Kind, ChannelOrderPendingKinds.Describe(p.Kind, p.Detail), p.Detail, p.Amount, p.OpenedAt, p.ResolvedAt, p.AwaitingChannel, p.SeenAt).MaskFiscal(canFiscal)).ToList();
        var imported = order.ImportState == ChannelOrderImportState.Imported;
        return new ChannelOrderFeesDto(order.Id, order.FeesState.ToString(), ChannelFeeStage.Expected.ToString(), fees, order.FeesExpected, order.GrossExpected,
            order.NetExpected, order.ExpectedPayoutDate, order.PayoutDateToConfirm, imported, order.IsPaid,
            imported && account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel) && await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken),
            canSee, receivable, pendings);
    }

    /// <summary>"Atualizar tarifas": só enfileira a leitura das tarifas do pedido (a chave é o id no canal; o <c>payload</c> é vazio).</summary>
    public async Task<Result<ChannelOrderFeesRefresh>> RefreshAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => new { o.Id, o.AccountId, o.ExternalId, o.ImportState })
            .FirstOrDefaultAsync(cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId).Select(a => new { a.Status, a.Channel }).FirstAsync(cancellationToken);
        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (order.ImportState != ChannelOrderImportState.Imported || account.Status != ChannelAccountStatus.Connected)
        {
            return Error.Conflict("fees_refresh_unavailable", "As tarifas só são lidas de pedido que virou pedido de venda, com a conta conectada.");
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Fees, order.ExternalId, SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : new ChannelOrderFeesRefresh(order.Id, true);
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}
