using BemAqui.BuildingBlocks.Identity;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// "Conferido sem extrato" (INT-14b CA 6): o lote de uma conta de <b>gateway</b> que não tem extrato no dia é conferido à mão por quem aprova em Caixa e pagamentos
/// (<c>finance.approve</c> na rota), com motivo. Não concilia nada nem mexe em dinheiro: só registra quem conferiu, quando e por quê (auditado, porque o lote é
/// <c>IAuditable</c>). Conta que não é de gateway, ou que tem extrato no dia, concilia pelo extrato. O reenvio do lote pelo aplicativo desfaz a conferência.
/// </summary>
public sealed class SettlementBatchCheckService(IFinanceDb db, SettlementBatchQueries queries, ICurrentUser currentUser, TimeProvider clock)
{
    public const string NotGatewayCode = "not_gateway_account";
    public const string StatementAvailableCode = "statement_available";
    public const string AlreadyCheckedCode = "settlement_batch_checked";
    public const string NotCheckedCode = "settlement_batch_not_checked";
    public const string ReconciledCode = "settlement_batch_reconciled";

    public async Task<Result<SettlementBatchRow>> CheckAsync(Guid id, CheckWithoutStatementInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var batch = await db.SettlementBatches.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        db.Entry(batch).Property(b => b.Version).OriginalValue = input.Version;
        var reason = input.Reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > 200)
        {
            return Error.Validation(Error.Codes.Validation, "Informe o motivo (até 200 caracteres).", new Dictionary<string, string[]> { ["reason"] = ["Informe o motivo (até 200 caracteres)."] });
        }

        var kind = await db.BankAccounts.AsNoTracking().IgnoreQueryFilters().Where(a => a.Id == batch.BankAccountId).Select(a => a.Kind).FirstOrDefaultAsync(cancellationToken);
        if (kind != BankAccountKind.Gateway)
        {
            return Error.Validation(NotGatewayCode, "Só o lote de uma conta de gateway sem extrato é conferido assim. Concilie as linhas do extrato com os lançamentos do lote.");
        }

        if (!await queries.GatewayWithoutStatementAsync(batch, kind, cancellationToken))
        {
            return Error.Conflict(StatementAvailableCode, "A conta tem extrato neste dia: concilie as linhas do extrato com os lançamentos do lote.");
        }

        if (batch.IsCheckedWithoutStatement)
        {
            return Error.Conflict(AlreadyCheckedCode, "Este lote já foi conferido sem extrato. Recarregue.");
        }

        var lines = await queries.CurrentLinesAsync(batch, cancellationToken);
        var (status, _, _) = await queries.StatusAsync(batch, lines, cancellationToken);
        if (status is SettlementBatchStatus.Reconciled or SettlementBatchStatus.PartiallyReconciled)
        {
            return Error.Conflict(ReconciledCode, "O lote já tem conciliação com o extrato. Desfaça a conciliação antes de conferir sem extrato.");
        }

        batch.CheckWithoutStatement(currentUser.UserId, clock.GetUtcNow(), reason);
        await db.SaveChangesAsync(cancellationToken);
        return await RowAsync(batch.Id, cancellationToken);
    }

    public async Task<Result<SettlementBatchRow>> UncheckAsync(Guid id, UncheckWithoutStatementInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var batch = await db.SettlementBatches.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        db.Entry(batch).Property(b => b.Version).OriginalValue = input.Version;
        if (!batch.IsCheckedWithoutStatement)
        {
            return Error.Conflict(NotCheckedCode, "Este lote não está conferido sem extrato. Recarregue.");
        }

        batch.UncheckWithoutStatement();
        await db.SaveChangesAsync(cancellationToken);
        return await RowAsync(batch.Id, cancellationToken);
    }

    private async Task<Result<SettlementBatchRow>> RowAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var detail = await queries.GetAsync(id, ct);
        return detail.IsFailure ? detail.Error! : detail.Value!.Batch;
    }

    private static Error NotFound() => Error.NotFound("settlement_batch_not_found", "Lote de liquidação não encontrado.");
}
