using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed record ContractCancelInput(string? Reason, uint Version);

public sealed partial class ContractService
{
    public const string LiveSubscriptionCode = "contract_has_live_subscription";

    /// <summary>
    /// Cancelar contrato (COM-04b CA 12 e 13): só o ativo, com motivo; o projeto ainda não entregue é cancelado junto e o
    /// Finance cancela as parcelas sem baixa pelo <see cref="ContractCancelled"/>.
    /// </summary>
    public async Task<Result<ContractDetail>> CancelAsync(Guid id, ContractCancelInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        // M1 (INT-09a): trava o contrato externo antes de ler a situação, para o fechamento de competência não conferir o contrato enquanto ele é cancelado.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await ContractPartnerLock.LockAsync(db, id, cancellationToken);
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (contract is null)
        {
            return NotFound();
        }

        if (contract.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "O contrato mudou desde que você abriu. Recarregue.");
        }

        if (contract.Status != ContractStatus.Active)
        {
            return Error.Conflict("contract_not_active", "Só o contrato ativo é cancelado.");
        }

        var project = await db.Projects.FirstOrDefaultAsync(p => p.ContractId == id, cancellationToken);
        if (project?.Status is ProjectStatus.Delivered or ProjectStatus.Closed)
        {
            return Error.Conflict("project_delivered", "Projeto entregue: o contrato não é cancelado. Use um aditivo.");
        }

        // REC-01e (decisão sem o PO, a mais segura): assinatura viva passa pela prévia, pelo aviso prévio e pela multa na aba Assinatura antes de cancelar o
        // contrato inteiro. Contrato sem assinatura (Konebras) não muda.
        if (await db.ContractSubscriptions.AnyAsync(s => s.ContractId == id && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Suspended
                || s.Status == SubscriptionStatus.Scheduled), cancellationToken))
        {
            return Error.Conflict(LiveSubscriptionCode,
                "Este contrato tem assinatura ativa. Cancele a assinatura na aba Assinatura (com a prévia do aviso prévio e da multa) e depois cancele o contrato.");
        }

        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
        {
            return QuoteService.Invalid("reason", "Informe o motivo do cancelamento, com até 500 caracteres.");
        }

        db.Entry(contract).Property(c => c.Version).OriginalValue = input.Version;
        contract.Status = ContractStatus.Cancelled;
        contract.CancelReason = reason;
        contract.CancelledAt = clock.GetUtcNow();
        contract.CancelledBy = currentUser.UserId;
        if (project is not null)
        {
            // EXE-04b CA 3: os cronômetros abertos param agora, com custo, antes de o projeto congelar (mesma gravação).
            await timers.StopForProjectAsync(project.Id, ProjectTimeTimers.ReasonContractCancelled, cancellationToken);
            project.Status = ProjectStatus.Cancelled;
        }

        // REC-01a: a assinatura que não acabou é cancelada com o contrato (sem multa nem título; a cobrança é da REC-01b e a rescisão com multa, da REC-01e).
        foreach (var subscription in await db.ContractSubscriptions.Where(s => s.ContractId == id).ToListAsync(cancellationToken))
        {
            subscription.CancelWithContract();
        }

        events.Publish(new ContractCancelled(contract.Id, project?.Id ?? Guid.Empty));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await GetAsync(id, cancellationToken);
    }
}
