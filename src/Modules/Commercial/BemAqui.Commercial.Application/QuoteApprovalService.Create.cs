using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class QuoteApprovalService
{
    /// <summary>
    /// Contrato, marcos, projeto, itens, orçado e eventos (CA 5 a 8), no contexto da transação aberta. REC-01a: os planos de assinatura viram assinaturas e
    /// ficam fora do projeto, do orçado e do snapshot dos itens; só com planos, o contrato nasce sem projeto (CA 6).
    /// </summary>
    private async Task<(Contract Contract, Project? Project, int Subscriptions)> CreateAsync(
        Quote quote, ApproveInput input, Dictionary<Guid, OnboardingMilestoneInput> onboarding, string projectName, DateTimeOffset now, CancellationToken ct)
    {
        var plans = (await db.QuoteSubscriptions.AsNoTracking().Where(s => s.QuoteId == quote.Id).ToListAsync(ct)).ToDictionary(s => s.QuoteItemId);
        var items = (await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quote.Id).OrderBy(i => i.Sequence).ToListAsync(ct)).Where(i => !plans.ContainsKey(i.Id)).ToList();
        var itemIds = items.Select(i => i.Id).ToList();
        var costs = await db.QuoteItemCosts.AsNoTracking().Where(c => itemIds.Contains(c.QuoteItemId)).ToListAsync(ct);
        var milestones = await db.QuoteMilestones.AsNoTracking().Where(m => m.QuoteId == quote.Id).OrderBy(m => m.Sequence).ToListAsync(ct);
        var party = await parties.FindUnmaskedAsync(quote.PartyId, ct);
        var partyName = party is null ? string.Empty : party.TradeName ?? party.LegalName;
        // EXE-01a CA 2 e 3: o tipo do projeto pela regra única, recalculado na aprovação.
        var kind = ExecutionKindRule.For(ServiceExecutionReleased, items.Select(i => i.Kind).ToList());
        // EXE-03a CA 2: no projeto de serviço, as etapas do modelo sugerido (item → segmento → padrão do tenant) são copiadas e congeladas no snapshot.
        var stagePlan = kind == ExecutionKind.Service ? await stages.ForApprovalAsync(items.Select(i => (i.ItemId, i.Quantity)).ToList(), quote.StageTemplateId, ct) : null;

        // COM-10a CA 15: os termos e as cláusulas são montados com os dados de agora e congelados (sem texto, nada muda).
        var contractTerms = await terms.FreezeAsync(quote, ct);
        // CFG-03d CA 9: o memorial vendido de cada item configurado (raiz, revisão, hashes e especificação) é congelado no snapshot; sem memorial, o snapshot não muda.
        var memorials = await specifications.ForItemsAsync(items, ct);
        var contract = new Contract
        {
            Terms = contractTerms, TermsTemplateId = contractTerms is null ? null : quote.ContractTermsTemplateId,
            TermsTemplateRevision = contractTerms is null ? null : quote.ContractTermsTemplateRevision,
            Number = await numbers.NextAsync(ContractDocType, ct), QuoteId = quote.Id, PartyId = quote.PartyId, SignedAt = input.SignedAt, TotalValue = quote.TotalPrice,
            RevenueAccountId = input.RevenueAccountId, Snapshot = ContractSnapshots.Serialize(quote, partyName, items, costs, milestones, input.IsOnboarding, onboarding, kind,
                stagePlan is { } frozen ? ProjectStageService.Snapshot(frozen.Stages) : null, await SnapshotPlansAsync(quote.Id, ct), memorials), CreatedAt = now, CreatedBy = currentUser.UserId,
            IsOnboarding = input.IsOnboarding, PartyLogoId = quote.PartyLogoId,
        };
        db.Contracts.Add(contract);
        var contractMilestones = milestones.Select(m => new ContractMilestone
        {
            ContractId = contract.Id, Sequence = m.Sequence, Description = m.Description, Percent = m.Percent, Amount = m.Amount, Trigger = m.Trigger, TriggerEvent = m.TriggerEvent,
            DueDate = onboarding.GetValueOrDefault(m.Id)?.DueDate ?? m.DueDate, DaysAfterEvent = m.DaysAfterEvent, ReceivedBeforeOnboarding = onboarding.GetValueOrDefault(m.Id)?.ReceivedBefore ?? false,
            TriggerStageCode = m.TriggerStageCode,
        }).ToList();
        db.ContractMilestones.AddRange(contractMilestones);
        var subscriptions = await CreateSubscriptionsAsync(contract, now, ct);
        events.Publish(new QuoteApproved(quote.Id, contract.Id));
        if (items.Count == 0)
        {
            // REC-01a CA 6: só planos de assinatura, sem projeto, orçado, marco nem título de marco.
            return (contract, null, subscriptions.Count);
        }

        var project = new Project
        {
            Number = await numbers.NextAsync(ProjectDocType, ct), ContractId = contract.Id, PartyId = quote.PartyId, Name = projectName, SiteAddressId = quote.SiteAddressId,
            PromisedDate = quote.DeliveryDays is { } days ? input.SignedAt.AddDays(days) : null, ManagerUserId = quote.CreatedBy, CreatedAt = now,
            ExecutionKind = kind, ExecutionKindSource = ExecutionKindSource.Approval,
        };
        db.Projects.Add(project);
        if (stagePlan is { } plan)
        {
            stages.Attach(project, plan.Template, plan.Stages, now);
        }

        var projectItems = items.Select(i => new ProjectItem
        {
            ProjectId = project.Id, QuoteItemId = i.Id, Sequence = i.Sequence, Description = i.Description, Quantity = i.Quantity, ItemId = i.ItemId,
            RoutingTemplateId = i.RoutingTemplateId, ConfigurationRootId = i.ConfigurationRootId,
        }).ToList();
        db.ProjectItems.AddRange(projectItems);
        db.ProjectBudgets.AddRange(Budget(quote.TotalCost, items, costs).Select(b => new ProjectBudget { ProjectId = project.Id, CostType = b.Type, BudgetedAmount = b.Amount }));

        events.Publish(new ContractSigned(contract.Id, project.Id, contract.PartyId, contract.SignedAt, contract.TotalValue, input.RevenueAccountId,
            contractMilestones.Select(m => new ContractMilestoneInfo(m.Id, m.Sequence, m.Description, m.Amount, m.Trigger, m.TriggerEvent, m.DueDate, m.DaysAfterEvent, m.Percent, m.ReceivedBeforeOnboarding,
                m.TriggerStageCode)).ToList(),
            contract.IsOnboarding));
        // PRD-01 CA 1 a 3: o tipo e a implantação vão no evento; a Produção gera a OS de fabricação do equipamento.
        var kinds = items.ToDictionary(i => i.Id, i => Enum.Parse<ProjectItemKind>(i.Kind.ToString()));
        foreach (var item in projectItems)
        {
            events.Publish(new ProjectItemCreated(project.Id, item.Id, item.QuoteItemId, item.ItemId, item.Quantity, kinds[item.QuoteItemId], contract.IsOnboarding, item.RoutingTemplateId,
                item.ConfigurationRootId));
        }

        return (contract, project, subscriptions.Count);
    }

    /// <summary>
    /// CFG-03d CA 14 a 16: grava o projeto e o item do projeto em cada memorial vendido, pelo contrato do Configurador, dentro da transação da aprovação. Com o
    /// módulo desligado (trava "Só antes da lista de materiais"), o item do projeto fica com a raiz e sem data de vínculo: o job do tenant refaz quando o módulo volta.
    /// </summary>
    private async Task<Error?> LinkMemorialsAsync(Project? project, CancellationToken ct)
    {
        if (project is null || tenant.Resolved?.IsReleased("configurator") != true)
        {
            return null;
        }

        foreach (var item in db.ProjectItems.Local.Where(i => i.ProjectId == project.Id && i.ConfigurationRootId != null).ToList())
        {
            var linked = await configurations.AttachProjectAsync(item.ConfigurationRootId!.Value, item.QuoteItemId, project.Id, item.Id, ct);
            if (linked.IsFailure)
            {
                // Diz qual item do orçamento travou a aprovação (a mensagem do Configurador continua, sem trocar o tipo nem os campos).
                return linked.Error! with { Message = $"O item {item.Sequence} tem um memorial que não pode ser ligado ao projeto: {linked.Error!.Message}" };
            }

            item.ConfigurationLinkedAt = clock.GetUtcNow();
        }

        return null;
    }

    /// <summary>Planos congelados no snapshot (REC-01a): nome, item e condições; ausente sem plano (o snapshot antigo não muda).</summary>
    private async Task<IReadOnlyList<SnapshotSubscription>?> SnapshotPlansAsync(Guid quoteId, CancellationToken ct)
    {
        var plans = await PlansAsync(quoteId, ct);
        return plans.Count == 0 ? null : plans.Select(p => SnapshotSubscription.From(p.Sequence, p.ItemId, p.Plan, p.Subscription.Terms)).ToList();
    }

    /// <summary>Contrato de implantação (COM-04c CA 6): o Proprietário é avisado com os marcos recebidos antes.</summary>
    private async Task NotifyOnboardingAsync(Contract contract, CancellationToken ct)
    {
        if (!contract.IsOnboarding)
        {
            return;
        }

        var received = db.ContractMilestones.Local.Where(m => m.ContractId == contract.Id && m.ReceivedBeforeOnboarding).ToList();
        var who = currentUser.UserId is { } me ? await users.DisplayNameAsync(me, ct) ?? "um usuário" : "o sistema";
        var total = received.Sum(m => m.Amount).ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));
        var title = $"Contrato de implantação {contract.Number} com {received.Count} {(received.Count == 1 ? "marco recebido" : "marcos recebidos")} antes ({total}), por {who}.";
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            notifications.Notify(owner, "commercial.onboarding_contract", title, "/app/contratos/" + contract.Id);
        }
    }

    /// <summary>
    /// Orçado por natureza (CA 8): Σ (total da linha × quantidade do item); a parte do custo do item sem composição vai para
    /// Outros; os centavos fecham no custo total do orçamento pelo maior resto (ADR 0019 §9). PRC-03 CA 8: as despesas % do item viram valor
    /// (preço × quantidade × %): impostos em Impostos, comissão e despesas em Outros; o total passa a ser custo + despesas. Sem despesas, como antes.
    /// </summary>
    public static IReadOnlyList<(CostType Type, decimal Amount)> Budget(decimal totalCost, IReadOnlyList<QuoteItem> items, IReadOnlyList<QuoteItemCost> costs)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(costs);
        var raw = Enum.GetValues<CostType>().ToDictionary(t => t, _ => 0m);
        foreach (var item in items)
        {
            var lines = costs.Where(c => c.QuoteItemId == item.Id).ToList();
            foreach (var line in lines)
            {
                raw[line.CostType] += line.Total * item.Quantity;
            }

            raw[CostType.Other] += (item.UnitCost - lines.Sum(l => l.Total)) * item.Quantity;
            raw[CostType.Tax] += item.UnitPrice * item.Quantity * (item.TaxPct ?? 0m) / 100m;
            raw[CostType.Other] += item.UnitPrice * item.Quantity * ((item.CommissionPct ?? 0m) + (item.ExpensesPct ?? 0m)) / 100m;
        }

        var types = raw.Keys.ToList();
        var amounts = QuotePricing.LargestRemainder(totalCost + QuoteService.ExpensesOf(items), types.Select(t => Math.Max(0m, raw[t])).ToList());
        return types.Select((t, i) => (Type: t, Amount: amounts[i])).Where(x => x.Amount != 0m).ToList();
    }
}
