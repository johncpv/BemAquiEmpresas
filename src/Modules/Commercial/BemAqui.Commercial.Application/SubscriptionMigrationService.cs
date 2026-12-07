using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Condições escolhidas no assistente (CA 1): o plano (item recorrente), a mensalidade, o dia, o início e as condições do contrato.</summary>
public sealed record SubscriptionMigrationTermsInput(
    Guid ItemId, decimal MonthlyAmount, int DueDay, DateOnly StartDate, int FidelityMonths, AdjustmentIndex AdjustmentIndex = AdjustmentIndex.Ipca,
    decimal? AdjustmentFixedPct = null, decimal? EarlyCancelFeePct = SubscriptionTerms.SuggestedEarlyCancelFeePct, int NoticeDays = SubscriptionTerms.DefaultNoticeDays);

/// <summary>
/// Prévia e criação (CA 2, 3 e 6). <c>ConfirmedBillingStart</c>: o "a partir de" da prévia que o usuário viu; a criação só sai com ele igual ao recalculado
/// agora (nunca ativa sem a prévia vista no mesmo diálogo).
/// </summary>
public sealed record SubscriptionMigrationInput(SubscriptionMigrationTermsInput Terms, IReadOnlyList<MigrationLink> Links, DateOnly? ConfirmedBillingStart = null);

/// <summary>Proposta do assistente (CA 1 e 2): campos já preenchidos pelo contrato e pelos títulos, e todos os títulos com a sugestão de vínculo.</summary>
public sealed record SubscriptionMigrationProposal(
    Guid ContractId, string ContractNumber, Guid PartyId, string? PartyName, decimal? MonthlyAmount, int DueDay, DateOnly StartDate, int FidelityMonths,
    AdjustmentIndex AdjustmentIndex, decimal? EarlyCancelFeePct, int NoticeDays, IReadOnlyList<MigrationTitle> Titles, IReadOnlyList<MigrationPlanOption> Plans, string? Blocker);

/// <summary>Plano que o assistente oferece (CA 1): item de Serviço recorrente e ativo.</summary>
public sealed record MigrationPlanOption(Guid Id, string Code, string Name);

public sealed record SubscriptionMigrationResult(ContractSubscriptionView Subscription, MigrationPlan Plan, string Message);

public sealed record SubscriptionMigrationUndoResult(ContractSubscriptionView Subscription, int Unlinked, string Message);

/// <summary>
/// "Transformar em assinatura" (REC-01c): converte um contrato com mensalidades lançadas à mão em assinatura <c>source = Migration</c>, ligando cada título
/// confirmado à sua competência (linha <c>Migrated</c> no Finance) e gravando o piso da cobrança (<c>billing_start_competence</c>). Nunca cancela nem altera
/// título. Uma transação com a linha do contrato travada (<c>FOR UPDATE</c>): dois usuários migrando o mesmo contrato, um recebe 409.
/// </summary>
public sealed class SubscriptionMigrationService(
    ICommercialDb db, ISubscriptionMigrationLedger ledger, IItems items, IParties parties, IPermissionChecker permissions, IEventPublisher events, TimeProvider clock,
    MilestoneStages stages)
{
    public const string ConfirmCode = "confirmation_required";
    public const string HasSubscriptionCode = "contract_has_subscription";
    public const string EmptyMessage = "Este contrato não tem títulos lançados: crie a assinatura pelo orçamento.";

    private DateOnly Today => BusinessTime.Today(clock);

    /// <summary>Proposta (CA 1 e 2): mensalidade e dia mais comuns nos títulos, início no mês do primeiro título; nada é gravado.</summary>
    public async Task<Result<SubscriptionMigrationProposal>> ProposeAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        var access = await AccessAsync(cancellationToken);
        if (access is not null)
        {
            return access;
        }

        var contract = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == contractId, cancellationToken);
        if (contract is null)
        {
            return ContractService.NotFound();
        }

        var titles = await ledger.TitlesAsync(contract.PartyId, contract.Id, 0m, cancellationToken);
        var eligible = titles.Where(t => t.Blocker is null && t.DueDate is not null).ToList();
        var monthly = SubscriptionMigrationDefaults.MostCommon(eligible.Select(t => t.Amount));
        if (monthly is { } m)
        {
            titles = await ledger.TitlesAsync(contract.PartyId, contract.Id, m, cancellationToken);
        }

        var defaults = SubscriptionTerms.Defaults(monthly ?? 0m, SubscriptionTerms.DefaultDueDay);
        var dueDay = SubscriptionMigrationDefaults.MostCommonDay(eligible.Select(t => t.DueDate!.Value)) ?? defaults.DueDay;
        var start = eligible.Count > 0 ? new DateOnly(eligible.Min(t => t.DueDate!.Value).Year, eligible.Min(t => t.DueDate!.Value).Month, 1) : new DateOnly(Today.Year, Today.Month, 1);
        var name = (await parties.FindManyAsync([contract.PartyId], cancellationToken)).Select(p => p.TradeName ?? p.LegalName).FirstOrDefault();
        var blocker = await BlockerAsync(contract, cancellationToken) ?? (eligible.Count == 0 ? EmptyMessage : null);
        var plans = (await items.SearchAsync(ItemType.Service, null, 200, cancellationToken)).Where(i => i.IsRecurring && i.IsActive && !i.IsDeleted)
            .Select(i => new MigrationPlanOption(i.Id, i.Code, i.Name)).ToList();
        return new SubscriptionMigrationProposal(contract.Id, contract.Number, contract.PartyId, name, monthly, dueDay, start, defaults.FidelityMonths, defaults.AdjustmentIndex,
            defaults.EarlyCancelFeePct, defaults.NoticeDays, titles, plans, blocker);
    }

    /// <summary>Prévia (CA 6), pela mesma função do job; nada é gravado.</summary>
    public async Task<Result<MigrationPlan>> PreviewAsync(Guid contractId, SubscriptionMigrationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var access = await AccessAsync(cancellationToken);
        if (access is not null)
        {
            return access;
        }

        var contract = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == contractId, cancellationToken);
        if (contract is null)
        {
            return ContractService.NotFound();
        }

        var checkedTerms = await TermsAsync(input.Terms, cancellationToken);
        if (checkedTerms.IsFailure)
        {
            return checkedTerms.Error!;
        }

        return await ledger.PlanAsync(PlanInput(contract, checkedTerms.Value.Terms, input.Links), cancellationToken);
    }

    /// <summary>
    /// "Criar assinatura" (CA 3, 6 e 7; rota com <c>subscriptions.approve</c>, 2FA recente e <c>Idempotency-Key</c>): trava o contrato, confere de novo,
    /// cria a assinatura e os vínculos e publica <c>SubscriptionMigrated</c> (e <c>SubscriptionActivated</c>, se o início já chegou).
    /// </summary>
    public async Task<Result<SubscriptionMigrationResult>> CreateAsync(Guid contractId, SubscriptionMigrationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var access = await AccessAsync(cancellationToken);
        if (access is not null)
        {
            return access;
        }

        var checkedTerms = await TermsAsync(input.Terms, cancellationToken);
        if (checkedTerms.IsFailure)
        {
            return checkedTerms.Error!;
        }

        var (terms, planName) = checkedTerms.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var contract = await db.Contracts.FromSql($"SELECT c.*, c.xmin FROM commercial.contracts c WHERE c.id = {contractId} FOR UPDATE").AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (contract is null)
        {
            return ContractService.NotFound();
        }

        if (await BlockerAsync(contract, cancellationToken) is { } blocker)
        {
            return Error.Conflict(HasSubscriptionCode, blocker);
        }

        var planInput = PlanInput(contract, terms, input.Links);
        var plan = await ledger.PlanAsync(planInput, cancellationToken);
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        if (input.ConfirmedBillingStart is not { } confirmed || confirmed != plan.Value.BillingStart)
        {
            return new Error(ConfirmCode, "Veja a prévia antes de criar a assinatura: " + plan.Value.Summary, ErrorType.Conflict)
            {
                Data = new Dictionary<string, object?> { ["billingStart"] = plan.Value.BillingStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            };
        }

        var subscription = ContractSubscription.Migrated(contract.Id, contract.PartyId, input.Terms.ItemId, planName, terms, plan.Value.BillingStart, Today, clock.GetUtcNow());
        db.ContractSubscriptions.Add(subscription);
        // REC-01g CA 1: um item, quantidade 1 e preço = mensalidade (a cobrança da migrada não muda).
        db.SubscriptionItems.Add(new SubscriptionItem
        {
            SubscriptionId = subscription.Id, ItemId = input.Terms.ItemId, Description = planName.Length > SubscriptionItem.MaxDescriptionLength ? planName[..SubscriptionItem.MaxDescriptionLength] : planName,
            UnitPrice = terms.MonthlyAmount, Quantity = 1m, Position = 1, CreatedAt = clock.GetUtcNow(),
        });
        var linked = await ledger.LinkAsync(subscription.Id, planInput, cancellationToken);
        if (linked.IsFailure)
        {
            return linked.Error!;
        }

        events.Publish(new SubscriptionMigrated(subscription.Id, contract.Id, linked.Value.Covered.Select(c => c.Competence).ToList()));
        if (subscription.Status == SubscriptionStatus.Active)
        {
            events.Publish(new SubscriptionActivated(subscription.Id, subscription.ContractId, subscription.PartyId, subscription.StartedOn!.Value));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex))
        {
            // A trava do banco (título já migrado em outra assinatura ou competência coberta) segurou uma corrida que passou da checagem.
            return Error.Conflict("migration_conflict", "Outro usuário vinculou estes títulos agora há pouco. Abra o contrato de novo.");
        }

        await transaction.CommitAsync(cancellationToken);
        var view = await ViewAsync(subscription.Id, cancellationToken);
        return new SubscriptionMigrationResult(view, linked.Value, "Assinatura criada");
    }

    /// <summary>
    /// Desfazer a migração (<c>subscriptions.approve</c> e 2FA): só antes de o ERP gerar a primeira cobrança; a assinatura vira <c>Cancelled</c> e os vínculos
    /// viram histórico. Nenhum título é apagado, cancelado ou alterado.
    /// </summary>
    public async Task<Result<SubscriptionMigrationUndoResult>> UndoAsync(Guid contractId, Guid subscriptionId, CancellationToken cancellationToken = default)
    {
        var access = await AccessAsync(cancellationToken);
        if (access is not null)
        {
            return access;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Contracts.FromSql($"SELECT c.*, c.xmin FROM commercial.contracts c WHERE c.id = {contractId} FOR UPDATE").AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var subscription = await db.ContractSubscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.ContractId == contractId, cancellationToken);
        if (subscription is null)
        {
            return Error.NotFound("subscription_not_found", "Assinatura não encontrada neste contrato.");
        }

        if (subscription.Source != SubscriptionSource.Migration || subscription.IsFinished)
        {
            return Error.Conflict("subscription_not_migrated", "Só a assinatura migrada e ainda ativa pode ser desfeita.");
        }

        var unlinked = await ledger.UnlinkAsync(subscription.Id, cancellationToken);
        if (unlinked.IsFailure)
        {
            return unlinked.Error!;
        }

        subscription.UndoMigration();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SubscriptionMigrationUndoResult(await ViewAsync(subscription.Id, cancellationToken), unlinked.Value, "Migração desfeita");
    }

    /// <summary>Os títulos são do Financeiro: além da rota (Assinaturas), exige <c>finance.view</c> (CA 1).</summary>
    private async Task<Error?> AccessAsync(CancellationToken ct) =>
        await permissions.HasPermissionAsync("finance", "view", ct)
            ? null
            : Error.Forbidden(Error.Codes.Forbidden, "Para transformar em assinatura, você precisa ver o Financeiro (os títulos do contrato).");

    /// <summary>Contrato que não aceita a migração: encerrado, cancelado ou já com assinatura viva.</summary>
    private async Task<string?> BlockerAsync(Contract contract, CancellationToken ct)
    {
        if (contract.Status != ContractStatus.Active)
        {
            return "Só contrato ativo pode virar assinatura.";
        }

        return await db.ContractSubscriptions.AnyAsync(s => s.ContractId == contract.Id && s.Status != SubscriptionStatus.Cancelled && s.Status != SubscriptionStatus.Ended, ct)
            ? "Este contrato já tem assinatura."
            : null;
    }

    /// <summary>Condições (CA 1): o plano tem de ser item recorrente ativo; as regras são as da assinatura do orçamento, com início por data.</summary>
    private async Task<Result<(SubscriptionTerms Terms, string PlanName)>> TermsAsync(SubscriptionMigrationTermsInput? input, CancellationToken ct)
    {
        if (input is null)
        {
            return Error.Validation(Error.Codes.Validation, "Informe as condições da assinatura.");
        }

        var found = await items.FindAsync([input.ItemId], ct);
        var item = found.Count > 0 ? found[0] : null;
        if (item is null || !item.IsRecurring || !item.IsActive || item.IsDeleted)
        {
            return Error.Validation("plan_not_recurring", "Escolha um plano: item recorrente ativo.", new Dictionary<string, string[]> { ["itemId"] = ["Escolha um item recorrente ativo."] });
        }

        var terms = new SubscriptionTerms(input.MonthlyAmount, input.DueDay, SubscriptionStartMode.Date, input.StartDate, null, null, input.FidelityMonths, 0, FirstMonthMode.Full,
            input.AdjustmentIndex, input.AdjustmentFixedPct, input.EarlyCancelFeePct, input.NoticeDays).Normalized();
        if (terms.Validate(null, false, ExecutionKind.Service, []) is { } violation)
        {
            return Error.Validation(Error.Codes.Validation, violation.Message, new Dictionary<string, string[]> { [violation.Field] = [violation.Message] });
        }

        return (terms, item.Name);
    }

    private static MigrationPlanInput PlanInput(Contract contract, SubscriptionTerms terms, IReadOnlyList<MigrationLink>? links) =>
        new(contract.PartyId, contract.Id, terms.MonthlyAmount, terms.DueDay, terms.StartDate!.Value, links ?? []);

    private async Task<ContractSubscriptionView> ViewAsync(Guid id, CancellationToken ct)
    {
        var row = await db.ContractSubscriptions.AsNoTracking().FirstAsync(s => s.Id == id, ct);
        return ContractSubscriptionService.View(row, ExecutionKind.Service, await stages.ForContractAsync(row.ContractId, ct));
    }
}

/// <summary>Padrões do assistente (CA 1): o valor e o dia mais comuns nos títulos elegíveis.</summary>
public static class SubscriptionMigrationDefaults
{
    public static decimal? MostCommon(IEnumerable<decimal> amounts) =>
        amounts.GroupBy(a => a).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => (decimal?)g.Key).FirstOrDefault();

    public static int? MostCommonDay(IEnumerable<DateOnly> dueDates) =>
        dueDates.Select(d => Math.Min(d.Day, 28)).GroupBy(d => d).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (int?)g.Key).FirstOrDefault();
}
