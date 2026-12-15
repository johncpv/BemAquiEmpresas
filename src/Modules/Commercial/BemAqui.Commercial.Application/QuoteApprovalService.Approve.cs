using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class QuoteApprovalService
{
    public const string ContractDocType = "CTR";
    public const string ProjectDocType = "PRJ";
    public const string QuoteIndex = "ix_contracts_quote_id";

    /// <summary>Aprovar e gerar contrato (CA 4 a 9): tudo numa transação; a segunda aprovação concorrente recebe 409.</summary>
    public async Task<Result<ApprovalResult>> ApproveAsync(Guid id, ApproveInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var quote = await db.Quotes.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (quote is null)
        {
            return QuoteService.NotFound();
        }

        if (quote.Status == QuoteStatus.Approved)
        {
            return AlreadyApproved();
        }

        if (quote.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "O orçamento mudou desde que você abriu. Recarregue.");
        }

        if (input.SignedAt > BusinessTime.Today(clock))
        {
            return QuoteService.Invalid("signedAt", "A data de assinatura não pode ser no futuro.");
        }

        var conditions = (await quotes.ConditionsAsync(id, cancellationToken)).Value;
        var failing = (await PreconditionsAsync(quote, conditions, cancellationToken)).Where(p => !p.Ok).Select(p => p.Text).ToArray();
        if (failing.Length > 0)
        {
            return Error.Validation("approval_preconditions", string.Join(" ", failing), new Dictionary<string, string[]> { ["preconditions"] = failing });
        }

        // EXE-05b CA 4: o modelo escolhido mudou de revisão (ou sumiu) e algum marco aponta para letra que não existe mais: o usuário refaz a escolha.
        if (await StageRevisionErrorAsync(quote, cancellationToken) is { } revisionError)
        {
            return revisionError;
        }

        // EXE-01a CA 27: o tipo é recalculado pelos itens; marco de fabricação em projeto de serviço volta para a aba Condições.
        if (await MilestonePolicyErrorAsync(quote.Id, MilestoneValidationMode.Approval, cancellationToken) is { } milestoneError)
        {
            return milestoneError;
        }

        // PRC-04 CA 5 e 8: abaixo do mínimo, quem aprova o orçamento aprova o preço (salvo quem o pediu).
        if (await quotes.PriceFloorGateAsync(quote, cancellationToken) is { } floorError)
        {
            return floorError;
        }

        var accounts = await chart.PostableAsync(AccountType.Revenue, cancellationToken);
        if (!accounts.Any(a => a.Id == input.RevenueAccountId && a.IsActive && a.AcceptsEntries))
        {
            return QuoteService.Invalid("revenueAccountId", "Escolha uma conta de receita analítica e ativa.");
        }

        var onboarding = await OnboardingAsync(input, conditions, cancellationToken);
        if (onboarding.IsFailure)
        {
            return onboarding.Error!;
        }

        var detail = (await quotes.GetAsync(id, cancellationToken)).Value;
        var projectName = await ProjectNameAsync(quote, detail, cancellationToken);
        // CAD-07 CA 7: o logo do cliente que vale agora fica congelado no orçamento e no contrato (trocar depois não muda o PDF).
        quote.PartyLogoId = await partyLogos.CurrentAsync(quote.PartyId, cancellationToken);
        db.Entry(quote).Property(x => x.Version).OriginalValue = input.Version;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // CFG-03b CA 33: a trava lê o memorial na fonte, dentro da transação da aprovação, e refaz a comparação com o que está aplicado no item.
        if (await configGate.CheckAsync(quote.Id, ConfigurationGateStage.Approve, cancellationToken) is { } gateError)
        {
            return gateError;
        }

        var now = clock.GetUtcNow();
        quote.Status = QuoteStatus.Approved;
        quote.ApprovedAt = now;
        quote.ApprovedBy = currentUser.UserId;
        try
        {
            // Primeiro a transição do orçamento (xmin): a aprovação concorrente para aqui, antes de numerar o contrato.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AlreadyApproved();
        }

        var (contract, project, subscriptions) = await CreateAsync(quote, input, onboarding.Value, projectName, now, cancellationToken);
        await NotifyOnboardingAsync(contract, cancellationToken);
        // CFG-03d CA 14 e 15: o vínculo do memorial com o projeto é por contrato, na mesma transação; se o Configurador recusar, a aprovação inteira desfaz.
        if (await LinkMemorialsAsync(project, cancellationToken) is { } linkError)
        {
            return linkError;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, QuoteIndex))
        {
            return AlreadyApproved();
        }

        await transaction.CommitAsync(cancellationToken);
        await quotes.FlushPriceFloorAsync(cancellationToken);
        // REC-01a: com assinatura, o próximo passo avisa se falta o e-mail de cobrança do cliente (os boletos da REC-01b vão por ele).
        var missingEmail = subscriptions > 0 && string.IsNullOrWhiteSpace((await parties.BillingContactUnmaskedAsync(quote.PartyId, cancellationToken))?.Email);
        return new ApprovalResult(contract.Id, contract.Number, project?.Id, project?.Number, subscriptions, quote.PartyId, missingEmail);
    }

    /// <summary>Recurso por perfil do projeto de serviço no tenant do request (adendo de 27/11/2026 da ADR 0046).</summary>
    private bool ServiceExecutionReleased => tenant.Resolved?.HasFeature(BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.ServiceExecutionFeature) == true;

    /// <summary>Validador único de marco (EXE-01a CA 27) com o tipo calculado pelos itens do orçamento; na aprovação, o 422 leva a aba e o índice.</summary>
    private async Task<Error?> MilestonePolicyErrorAsync(Guid quoteId, MilestoneValidationMode mode, CancellationToken ct)
    {
        var kinds = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId).Select(i => i.Kind).ToListAsync(ct);
        var kind = ExecutionKindRule.For(ServiceExecutionReleased, kinds);
        var milestones = await db.QuoteMilestones.AsNoTracking().Where(m => m.QuoteId == quoteId).OrderBy(m => m.Sequence)
            .Select(m => new { m.TriggerEvent, m.TriggerStageCode, m.Description }).ToListAsync(ct);
        // EXE-05a CA 2 a 4: a letra tem de ser etapa de Execução do modelo que a aprovação vai copiar agora (o modelo pode ter mudado desde o orçamento).
        IReadOnlyCollection<string> execution = [];
        if (kind == ExecutionKind.Service && milestones.Any(m => m.TriggerEvent == TriggerEvent.StageCompleted))
        {
            var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId).OrderBy(i => i.Sequence).Select(i => new { i.ItemId, i.Quantity }).ToListAsync(ct);
            var plan = await stages.ForApprovalAsync(items.Select(i => (i.ItemId, i.Quantity)).ToList(), await ChosenTemplateAsync(quoteId, ct), ct);
            execution = plan is { } copied ? copied.Stages.Where(s => s.Role == StageRole.Execution).Select(s => s.Code).ToHashSet(StringComparer.Ordinal) : [];
        }

        return MilestoneTriggerPolicy.Validate(kind, milestones.Select(m => (m.TriggerEvent, m.TriggerStageCode, m.Description)).ToList(), mode, execution) is { } violation
            ? MilestonePolicyError(violation, mode == MilestoneValidationMode.Approval)
            : null;
    }

    /// <summary>Modelo de etapas escolhido no orçamento (EXE-05b); nulo = o sugerido pelos itens.</summary>
    private Task<Guid?> ChosenTemplateAsync(Guid quoteId, CancellationToken ct) =>
        db.Quotes.AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.StageTemplateId).FirstOrDefaultAsync(ct);

    /// <summary>
    /// EXE-05b CA 4: no serviço com modelo escolhido, a aprovação lê o modelo de agora; se a revisão (ou o próprio modelo) mudou e algum marco "ao concluir a
    /// etapa" aponta para letra que não é mais etapa de Execução, 422 <c>milestone_stage_missing</c> com a lista e a aba. Com o modelo igual, segue.
    /// </summary>
    private async Task<Error?> StageRevisionErrorAsync(Quote quote, CancellationToken ct)
    {
        if (quote.StageTemplateId is not { } templateId)
        {
            return null;
        }

        var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quote.Id).OrderBy(i => i.Sequence).Select(i => new { i.ItemId, i.Quantity, i.Kind }).ToListAsync(ct);
        if (ExecutionKindRule.For(ServiceExecutionReleased, items.Select(i => i.Kind).ToList()) != ExecutionKind.Service)
        {
            return null;
        }

        var plan = await stages.ForApprovalAsync(items.Select(i => (i.ItemId, i.Quantity)).ToList(), templateId, ct);
        if (plan is { } same && same.Template.Id == templateId && same.Template.Revision == quote.StageTemplateRevision)
        {
            return null;
        }

        IReadOnlyCollection<string> execution = plan is { } copied ? MilestoneStages.Execution(MilestoneStages.Options(copied.Template)) : [];
        var milestones = await db.QuoteMilestones.AsNoTracking().Where(m => m.QuoteId == quote.Id).OrderBy(m => m.Sequence)
            .Select(m => new QuoteExecutionRules.BoundMilestone(m.Id, m.Sequence, m.Description, m.TriggerEvent, m.TriggerStageCode)).ToListAsync(ct);
        var missing = QuoteExecutionRules.Affected(milestones, execution);
        if (missing.Count == 0)
        {
            return null;
        }

        var list = missing.Select(m => $"{m.Description} (etapa {m.StageCode})").ToArray();
        var message = $"O modelo de etapas mudou e {(missing.Count == 1 ? "1 marco aponta" : $"{missing.Count} marcos apontam")} para etapa que não existe mais: "
            + string.Join("; ", list) + ". Escolha outra etapa, entrega, aceite do cliente, data ou remova o marco.";
        var index = milestones.FindIndex(m => m.Id == missing[0].Id);
        return Error.Validation("milestone_stage_missing", message, new Dictionary<string, string[]> { [$"milestones[{index}].triggerStageCode"] = [message] }) with
        {
            Data = new Dictionary<string, object?> { ["tab"] = "condicoes", ["milestoneIndex"] = index, ["affected"] = list },
        };
    }

    /// <summary>422 <c>milestone_trigger_not_allowed</c> no campo do gatilho; com <paramref name="withTab"/>, a aba "condicoes" e o índice do marco.</summary>
    internal static Error MilestonePolicyError(MilestoneViolation violation, bool withTab) =>
        Error.Validation("milestone_trigger_not_allowed", violation.Message, new Dictionary<string, string[]> { [violation.Field] = [violation.Message] }) with
        {
            Data = withTab ? new Dictionary<string, object?> { ["tab"] = "condicoes", ["milestoneIndex"] = violation.Index } : null,
        };

    private static Error AlreadyApproved() => Error.Conflict("quote_approved", "O orçamento já foi aprovado.");
}
