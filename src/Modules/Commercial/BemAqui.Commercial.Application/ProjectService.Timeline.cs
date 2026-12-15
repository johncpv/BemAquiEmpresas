using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class ProjectService
{
    /// <summary>
    /// Linha do tempo (CA 12): aprovação, assinatura, fabricação, entrega, cancelamento e conclusão; parcelas e títulos só com
    /// <c>finance.view</c>. Montada dos dados do Commercial e dos contratos do Finance, em ordem cronológica (até 200).
    /// </summary>
    public async Task<Result<IReadOnlyList<ProjectTimelineEntry>>> TimelineAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (project is null)
        {
            return NotFound();
        }

        var contract = await db.Contracts.AsNoTracking().FirstAsync(c => c.Id == project.ContractId, cancellationToken);
        // INT-07b: o contrato externo não tem orçamento; a linha do tempo começa no contrato.
        var quoteId = contract.QuoteId;
        var quote = quoteId is null ? null : await db.Quotes.IgnoreQueryFilters().AsNoTracking().Where(q => q.Id == quoteId).Select(q => new { q.Id, q.Number, q.Revision, q.ApprovedAt, q.ApprovedBy }).FirstAsync(cancellationToken);
        var entries = new List<ProjectTimelineEntry>();
        if (quote?.ApprovedAt is { } approvedAt)
        {
            entries.Add(new(approvedAt, "quote_approved", $"Orçamento {quote.Number}{(quote.Revision > 0 ? $" rev. {quote.Revision}" : string.Empty)} aprovado", await WhoAsync(quote.ApprovedBy, cancellationToken), "/app/orcamentos/" + quote.Id));
        }

        entries.Add(new(At(contract.SignedAt), "contract_signed", $"Contrato {contract.Number} assinado", await WhoAsync(contract.CreatedBy, cancellationToken), "/app/contratos/" + contract.Id));
        // EXE-03a CA 4: a cópia das etapas do modelo (na aprovação ou por "Usar um modelo de etapas"), com o nome e a revisão da hora da cópia.
        if (project.StagesAppliedAt is { } applied && project.StageTemplateName is { } templateName)
        {
            entries.Add(new(applied, "stages_applied", $"Etapas do modelo {templateName} (revisão {project.StageTemplateRevision})", await WhoAsync(project.StagesAppliedBy, cancellationToken),
                "/app/projetos/" + id + "?aba=etapas"));
        }

        entries.AddRange(await StageEntriesAsync(id, cancellationToken));

        foreach (var a in await db.ContractAmendments.AsNoTracking().Where(a => a.ContractId == contract.Id && a.Status == AmendmentStatus.Approved).ToListAsync(cancellationToken))
        {
            entries.Add(new(a.ApprovedAt ?? a.CreatedAt, "amendment_approved", $"Aditivo {a.Number} aprovado: {a.Description}", await WhoAsync(a.ApprovedBy, cancellationToken), $"/app/contratos/{contract.Id}/aditivos/{a.Id}"));
        }

        if (project.FabricatedOn is { } fabricated)
        {
            // PRD-06a1 CA 12: o projeto fabricado pelas OS mostra a origem; o registro manual continua como na COM-04b.
            entries.Add(project.FabricatedByOrders
                ? new(At(fabricated), "fabricated", "Fabricação concluída pelas OS", "Sistema", "/app/producao/os?projeto=" + id)
                : new(At(fabricated), "fabricated", "Fabricação concluída registrada", null, null));
        }

        // PRD-06a1 CA 15: conclusão e último estorno da conclusão de cada OS de fabricação, com quem e o motivo (o histórico da OS tem todos).
        // PRD-06a2 CA 15: a conclusão diz quantas unidades entraram no estoque e as séries; o custo só com projects.view_cost.
        var viewCost = await permissions.HasPermissionAsync("projects", "view_cost", cancellationToken);
        foreach (var order in await productionOrders.ByProjectAsync(id, cancellationToken))
        {
            if (order.CompletedAt is { } completed)
            {
                var stock = await serials.EntryAsync(order.Id, cancellationToken) is { Reversed: false } entry
                    ? FinishedGoodsText(entry, (await serials.ForOrderAsync(order.Id, cancellationToken)).Where(s => s.Status != BemAqui.Inventory.Contracts.SerialState.Cancelled).Select(s => s.SerialNumber).ToList(), viewCost)
                    : string.Empty;
                entries.Add(new(completed, "production_order_completed", $"{order.Number} concluída{stock}", await WhoAsync(order.CompletedBy, cancellationToken), "/app/producao/os/" + order.Id));
            }

            if (order.CompletionReversedAt is { } reversed)
            {
                entries.Add(new(reversed, "production_order_completion_reversed", $"Conclusão da {order.Number} estornada: {order.CompletionReversalReason}",
                    await WhoAsync(order.CompletionReversedBy, cancellationToken), "/app/producao/os/" + order.Id + "?aba=historico"));
            }
        }

        // PRD-06b CA 13: o romaneio expedido (unidades e séries) e o estorno da expedição, com quem e o motivo; sem valor.
        foreach (var shipment in await shipments.ByProjectAsync(id, cancellationToken))
        {
            if (shipment.ShippedAt is { } shippedAt)
            {
                entries.Add(new(shippedAt, "shipment_dispatched",
                    ShipmentText(shipment.Number, shipment.Lines.Sum(l => l.Quantity), shipment.Lines.SelectMany(l => l.SerialNumbers).ToList()),
                    await WhoAsync(shipment.ShippedBy, cancellationToken), "/app/producao/expedicao/" + shipment.Id));
            }

            if (shipment.ReversedAt is { } reversedAt)
            {
                entries.Add(new(reversedAt, "shipment_reversed", $"Expedição do {shipment.Number} estornada: {shipment.ReversalReason}", await WhoAsync(shipment.ReversedBy, cancellationToken),
                    "/app/producao/expedicao/" + shipment.Id + "?aba=historico"));
            }
        }

        // EST-03 CA 17: material baixado e devolvido por OS e dia, pela razão do próprio Commercial, só com projects.view_cost.
        if (await permissions.HasPermissionAsync("projects", "view_cost", cancellationToken))
        {
            var material = await db.ProjectCosts.AsNoTracking()
                .Where(c => c.ProjectId == id && (c.Source == ProjectCostSource.StockIssue || c.Source == ProjectCostSource.StockReturn))
                .GroupBy(c => new { c.ProductionOrderId, c.Source, c.OccurredOn, c.IsBackfill })
                .Select(g => new { g.Key.ProductionOrderId, g.Key.Source, g.Key.OccurredOn, g.Key.IsBackfill, Amount = g.Sum(c => c.Amount), At = g.Min(c => c.RecordedAt) })
                .ToListAsync(cancellationToken);
            var numbers = (await productionOrders.ByProjectAsync(id, cancellationToken)).ToDictionary(o => o.Id, o => o.Number);
            foreach (var m in material.Where(m => m.Amount != 0))
            {
                entries.Add(MaterialEntry(m.ProductionOrderId, m.ProductionOrderId is { } o ? numbers.GetValueOrDefault(o) : null, m.Source, m.Amount, m.IsBackfill ? At(m.OccurredOn) : m.At, m.IsBackfill));
            }
        }

        if (project.DeliveredOn is { } delivered)
        {
            entries.Add(new(At(delivered), "delivered", project.DeliveredManually ? "Entrega registrada (sem instalação)" : "Entrega registrada", null, null));
        }

        if (contract.CancelledAt is { } cancelledAt)
        {
            entries.Add(new(cancelledAt, "contract_cancelled", $"Contrato cancelado{(contract.CancelReason is null ? string.Empty : ": " + contract.CancelReason)}", await WhoAsync(contract.CancelledBy, cancellationToken), "/app/contratos/" + contract.Id));
        }

        if (contract.CompletedAt is { } completedAt)
        {
            entries.Add(new(completedAt, "contract_completed", "Contrato concluído: projeto entregue e parcelas quitadas", "Sistema", "/app/contratos/" + contract.Id));
        }

        if (await permissions.HasPermissionAsync("finance", "view", cancellationToken))
        {
            foreach (var r in await receivables.ByProjectAsync(id, cancellationToken))
            {
                entries.Add(new(r.CreatedAt ?? At(contract.SignedAt), "receivable_created", $"Parcela {r.Number} gerada" + (r.DueDate is { } due ? $", vence {due:dd/MM/yyyy}" : ", aguarda o marco"), "Sistema", "/app/financeiro/receber/" + r.Id));
            }

            foreach (var p in await payables.ByProjectAsync(id, cancellationToken))
            {
                entries.Add(new(p.CreatedAt, "payable_created", $"Título a pagar {p.Number} lançado no projeto", null, "/app/financeiro/pagar/" + p.Id));
            }
        }

        return entries.OrderBy(e => e.At).Take(200).ToList();
    }

    /// <summary>
    /// "Material baixado para a OS-2026-00012: R$ 1.200,00" e "Material devolvido da OS-2026-00012: R$ 200,00" (EST-03 CA 17); o
    /// recomposto leva "(calculado na implantação)".
    /// </summary>
    public static ProjectTimelineEntry MaterialEntry(Guid? orderId, string? orderNumber, ProjectCostSource source, decimal amount, DateTimeOffset at, bool backfill)
    {
        var order = orderNumber ?? "OS";
        var money = "R$ " + Math.Abs(amount).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
        var title = source == ProjectCostSource.StockReturn || amount < 0 ? $"Material devolvido da {order}: {money}" : $"Material baixado para a {order}: {money}";
        return new ProjectTimelineEntry(at, "material_cost", backfill ? title + " (calculado na implantação)" : title, null,
            orderId is { } o ? "/app/producao/os/" + o + "?aba=material" : null);
    }

    /// <summary>
    /// Complemento da conclusão (PRD-06a2 CA 15): ": 2 unidades no estoque (ELV-2026-00001, ELV-2026-00002)" e, com
    /// <c>projects.view_cost</c>, " · custo unitário R$ 1.234,57". Até 5 séries; acima disso, "e mais {n}".
    /// </summary>
    public static string FinishedGoodsText(BemAqui.Inventory.Contracts.FinishedGoodsEntry entry, IReadOnlyList<string> serialNumbers, bool viewCost)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(serialNumbers);
        var ptBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var units = entry.Quantity == 1 ? "1 unidade" : $"{entry.Quantity.ToString("0.####", ptBr)} unidades";
        var text = $": {units} no estoque";
        if (serialNumbers.Count > 0)
        {
            var shown = string.Join(", ", serialNumbers.Take(5));
            text += serialNumbers.Count > 5 ? $" ({shown} e mais {serialNumbers.Count - 5})" : $" ({shown})";
        }

        return viewCost ? text + " · custo unitário R$ " + entry.UnitCost.ToString("N2", ptBr) : text;
    }

    /// <summary>
    /// Romaneio expedido na linha do tempo (PRD-06b CA 13): "Romaneio ROM-2026-0001 expedido: 2 unidades (ELV-2026-00001, ELV-2026-00002)".
    /// Até 5 séries; acima disso, "e mais {n}". Sem valor (o romaneio não é documento fiscal).
    /// </summary>
    public static string ShipmentText(string number, decimal units, IReadOnlyList<string> serialNumbers)
    {
        ArgumentNullException.ThrowIfNull(serialNumbers);
        var ptBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var text = $"Romaneio {number} expedido: {(units == 1 ? "1 unidade" : units.ToString("0.####", ptBr) + " unidades")}";
        if (serialNumbers.Count == 0)
        {
            return text;
        }

        var shown = string.Join(", ", serialNumbers.Take(5));
        return text + (serialNumbers.Count > 5 ? $" ({shown} e mais {serialNumbers.Count - 5})" : $" ({shown})");
    }

    /// <summary>
    /// Andamento das etapas do modelo (EXE-03c CA 8), lido da auditoria da etapa (mudança de situação): iniciada, concluída (ou aguardando aprovação),
    /// aprovada e reaberta, com o motivo do reabrir (a rota já exige <c>projects.view</c>). As seguintes que voltam a aguardar não repetem a linha.
    /// </summary>
    private async Task<IReadOnlyList<ProjectTimelineEntry>> StageEntriesAsync(Guid projectId, CancellationToken ct)
    {
        if (!ServiceExecutionReleased)
        {
            return [];
        }

        var stages = await db.ProjectServiceStages.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.Sequence).Select(s => new { s.Id, s.Code, s.Name }).ToListAsync(ct);
        var entries = new List<ProjectTimelineEntry>();
        var link = "/app/projetos/" + projectId + "?aba=etapas";
        var until = clock.GetUtcNow();
        foreach (var stage in stages)
        {
            foreach (var change in await audit.HistoryAsync(nameof(ProjectServiceStage), stage.Id.ToString(), until, ct))
            {
                if (change.Action != BemAqui.BuildingBlocks.Persistence.Auditing.AuditActions.Updated || StageStatusChange(change.Changes) is not { } status)
                {
                    continue;
                }

                var label = $"Etapa {stage.Code} {stage.Name}";
                (string Kind, string Title)? entry = status switch
                {
                    (ProjectStageStatus.Ready, ProjectStageStatus.InProgress) => ("stage_started", label + " iniciada"),
                    (ProjectStageStatus.InProgress, ProjectStageStatus.AwaitingApproval) => ("stage_completed", label + " concluída, aguardando aprovação"),
                    (ProjectStageStatus.InProgress, ProjectStageStatus.Done) => ("stage_completed", label + " concluída"),
                    (ProjectStageStatus.AwaitingApproval, ProjectStageStatus.Done) => ("stage_approved", label + " aprovada"),
                    (ProjectStageStatus.Done, ProjectStageStatus.InProgress) => ("stage_reopened", label + " reaberta" + ReopenReason(change.Origin)),
                    _ => null,
                };
                if (entry is { } e)
                {
                    entries.Add(new(change.At, e.Kind, e.Title, await WhoAsync(change.UserId, ct), link));
                }
            }
        }

        // EXE-06 CA 10: a recusa do cliente, com o motivo e a etapa de retorno.
        foreach (var r in await db.ProjectRefusals.AsNoTracking().Where(r => r.ProjectId == projectId).ToListAsync(ct))
        {
            entries.Add(new(r.RecordedAt, "acceptance_refused", RefusalRules.TimelineText(r.Reason, r.ReturnStageCode, r.ReturnStageName), await WhoAsync(r.RecordedBy, ct), link));
        }

        return entries;
    }

    /// <summary>Situação antes e depois numa linha da auditoria da etapa (<c>{"status":{"old":"Done","new":"InProgress"}}</c>); sem mudança de situação, nulo.</summary>
    public static (ProjectStageStatus Old, ProjectStageStatus New)? StageStatusChange(string changes)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(changes);
            if (!json.RootElement.TryGetProperty("status", out var status)
                || !status.TryGetProperty("old", out var before) || !status.TryGetProperty("new", out var after))
            {
                return null;
            }

            return Parse(before) is { } o && Parse(after) is { } n ? (o, n) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        static ProjectStageStatus? Parse(System.Text.Json.JsonElement value) => value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String when Enum.TryParse<ProjectStageStatus>(value.GetString(), out var s) => s,
            System.Text.Json.JsonValueKind.Number when value.TryGetInt32(out var n) && Enum.IsDefined((ProjectStageStatus)n) => (ProjectStageStatus)n,
            _ => null,
        };
    }

    /// <summary>": motivo" a partir da origem gravada pelo reabrir ("Etapa K reaberta: motivo").</summary>
    private static string ReopenReason(string? origin)
    {
        var at = origin?.IndexOf(ProjectStageService.ReopenedMarker, StringComparison.Ordinal) ?? -1;
        return at < 0 ? string.Empty : ": " + origin![(at + ProjectStageService.ReopenedMarker.Length)..];
    }

    /// <summary>Data de negócio às 00h de São Paulo, para ordenar junto com os instantes.</summary>
    private static DateTimeOffset At(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, BusinessTime.Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private async Task<string?> WhoAsync(Guid? userId, CancellationToken ct) => userId is { } id ? await users.DisplayNameAsync(id, ct) : null;
}
