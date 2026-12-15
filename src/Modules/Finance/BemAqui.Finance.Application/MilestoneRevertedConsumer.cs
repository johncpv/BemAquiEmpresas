using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Marco desfeito (EXE-01a CA 18 e 19: aceite do cliente desfeito; EXE-05a CA 9: etapa reaberta), um consumidor só: com os títulos do marco travados
/// (<c>FOR UPDATE</c>, dentro da transação do consumidor), volta a <c>Planned</c> (vencimento nulo) os títulos do mesmo contrato, projeto, gatilho e letra
/// que estão <c>Open</c>, sem pagamento (nem parcial), sem baixa e sem boleto, e marca o gatilho da versão como desfeito. <b>Tudo ou nada</b>: se algum
/// título não pode voltar (baixa, boleto ou mudança depois da checagem do Commercial), nenhum volta; o gatilho fica com <c>reverted = false</c> e o
/// motivo, e quem tem <c>finance.edit</c> decide (compensação manual, como o estorno da OS). Versão maior já gravada: evento velho, ignorado.
/// </summary>
public sealed class MilestoneRevertedConsumer(
    IFinanceDb db, IEnumerable<IContracts> contracts, IEnumerable<IProjects> projects, IUserDirectory users, INotificationService notifications, TimeProvider clock)
    : IIntegrationEventConsumer<TechnicalAcceptanceReverted>, IIntegrationEventConsumer<ProjectStageReopened>, IIntegrationEventConsumer<ProjectDeliveryReverted>
{
    public const string NotificationType = "finance.acceptance_reverted";
    public const string StageNotificationType = "finance.stage_reopened";
    public const string BlockedNote = "Título já em cobrança (baixa ou boleto) quando o aceite foi desfeito; decida: cancelar, manter ou fazer um aditivo.";
    public const string StageBlockedNote = "Título já em cobrança (baixa ou boleto) quando a etapa foi reaberta; decida: cancelar, manter ou fazer um aditivo.";

    private sealed record Reverted(Guid ProjectId, Guid ContractId, DateOnly OccurredOn, int Version, TriggerEvent Event, string? StageCode);

    public Task HandleAsync(TechnicalAcceptanceReverted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return RevertAsync(new Reverted(integrationEvent.ProjectId, integrationEvent.ContractId, integrationEvent.OccurredOn, integrationEvent.Version, TriggerEvent.TechnicalAcceptance, null),
            cancellationToken);
    }

    public Task HandleAsync(ProjectStageReopened integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return string.IsNullOrEmpty(integrationEvent.StageCode)
            ? Task.CompletedTask
            : RevertAsync(new Reverted(integrationEvent.ProjectId, integrationEvent.ContractId, integrationEvent.OccurredOn, integrationEvent.Version, TriggerEvent.StageCompleted,
                integrationEvent.StageCode), cancellationToken);
    }

    /// <summary>
    /// Entrega desfeita (EXE-03c CA 5): o Commercial só a publica sem parcela de entrega, aceite ou fabricação, então não há título para mexer; o
    /// gatilho <c>Delivered</c> sai do registro (a próxima entrega grava de novo). Gatilho de outra data (entrega nova) ou título já liberado: nada muda.
    /// </summary>
    public async Task HandleAsync(ProjectDeliveryReverted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var contract = await ContractEvents.FindAsync(contracts, integrationEvent.ContractId, cancellationToken);
        if (contract is null || contract.ProjectId != integrationEvent.ProjectId)
        {
            return;
        }

        var trigger = await db.ProjectTriggerEvents.FirstOrDefaultAsync(
            t => t.ProjectId == integrationEvent.ProjectId && t.Event == TriggerEvent.Delivered && t.StageCode == null, cancellationToken);
        if (trigger is null || trigger.OccurredOn != integrationEvent.OccurredOn)
        {
            return;
        }

        var released = await db.Receivables.AnyAsync(r => r.Origin == DocumentOrigin.Contract && r.ContractId == integrationEvent.ContractId && r.ProjectId == integrationEvent.ProjectId
            && r.TriggerEvent == TriggerEvent.Delivered && r.Status != ReceivableStatus.Planned && r.Status != ReceivableStatus.Cancelled, cancellationToken);
        if (released)
        {
            return;
        }

        db.ProjectTriggerEvents.Remove(trigger);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RevertAsync(Reverted reverted, CancellationToken cancellationToken)
    {
        var contract = await ContractEvents.FindAsync(contracts, reverted.ContractId, cancellationToken);
        if (contract is null || contract.ProjectId != reverted.ProjectId)
        {
            return;
        }

        var trigger = await db.ProjectTriggerEvents.FirstOrDefaultAsync(
            t => t.ProjectId == reverted.ProjectId && t.Event == reverted.Event && t.StageCode == reverted.StageCode, cancellationToken);
        if (trigger is not null && (trigger.Version > reverted.Version || (trigger.Version == reverted.Version && trigger.Reverted)))
        {
            return;
        }

        if (trigger is null)
        {
            // Desfazer chegou antes do fato (fora de ordem): grava o gatilho já desfeito, e o fato da mesma versão será descartado.
            trigger = new ProjectTriggerEvent
            {
                ProjectId = reverted.ProjectId, ContractId = reverted.ContractId, Event = reverted.Event, StageCode = reverted.StageCode, OccurredOn = reverted.OccurredOn,
                ReceivedAt = clock.GetUtcNow(), Version = reverted.Version, Reverted = true,
            };
            db.ProjectTriggerEvents.Add(trigger);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var contractId = reverted.ContractId;
        var projectId = reverted.ProjectId;
        var eventName = reverted.Event.ToString();
        var stageCode = reverted.StageCode ?? string.Empty;
        // A letra entra como '' nos gatilhos sem etapa (o coalesce casa com o nulo das parcelas antigas).
        var titles = await db.Receivables
            .FromSql($"SELECT r.*, r.xmin FROM finance.receivables r WHERE r.origin = 'Contract' AND r.contract_id = {contractId} AND r.project_id = {projectId} AND r.trigger_event = {eventName} AND coalesce(r.trigger_stage_code, '') = {stageCode} AND r.status <> 'Cancelled' AND r.status <> 'Planned' FOR UPDATE")
            .ToListAsync(cancellationToken);
        var ids = titles.Select(t => t.Id).ToList();
        var settled = ids.Count == 0 ? [] : await db.ReceivableSettlements.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.ReversedAt == null).Select(s => s.ReceivableId).Distinct().ToListAsync(cancellationToken);
        var blocked = titles.Where(t => !CanReturn(t) || settled.Contains(t.Id)).ToList();
        trigger.Version = reverted.Version;
        if (blocked.Count > 0)
        {
            trigger.Reverted = false;
            trigger.RevertNote = reverted.StageCode is null ? BlockedNote : StageBlockedNote;
            await db.SaveChangesAsync(cancellationToken);
            var editors = await users.UsersWithPermissionAsync("finance.edit", cancellationToken);
            var project = projects.FirstOrDefault() is { } reader ? await reader.FindAsync(projectId, cancellationToken) : null;
            var number = project?.Number ?? contract.Number;
            foreach (var title in blocked)
            {
                var text = reverted.StageCode is null
                    ? $"O aceite do projeto {number} foi desfeito, mas a parcela {title.Number} já está em cobrança. Decida: cancelar, manter ou fazer um aditivo."
                    : $"A etapa {reverted.StageCode} do projeto {number} foi reaberta, mas a parcela {title.Number} já está em cobrança. Decida: cancelar, manter ou fazer um aditivo.";
                foreach (var user in editors)
                {
                    notifications.Notify(user, reverted.StageCode is null ? NotificationType : StageNotificationType, text, "/app/financeiro/receber/" + title.Id);
                }
            }

            return;
        }

        foreach (var title in titles)
        {
            title.Status = ReceivableStatus.Planned;
            title.DueDate = null;
        }

        trigger.Reverted = true;
        trigger.RevertNote = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Só volta a <c>Planned</c> o título <c>Open</c>, sem valor pago e sem boleto em andamento.</summary>
    public static bool CanReturn(Receivable title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return title.Status == ReceivableStatus.Open && title.PaidAmount == 0 && title.BillingSlipId is null;
    }
}
