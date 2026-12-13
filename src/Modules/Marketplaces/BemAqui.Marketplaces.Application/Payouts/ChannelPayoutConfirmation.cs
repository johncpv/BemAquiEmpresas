using BemAqui.BuildingBlocks.Authorization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Payouts;

/// <summary>A escolha de um pedido na tela: o id do pedido no canal e a decisão.</summary>
public sealed record PayoutOrderDecisionInput(string OrderExternalId, PayoutDifferenceDecision Decision);

/// <summary>O que a pessoa decidiu para confirmar (CA 10 e 11). A linha do extrato é a que a prévia mostrou: o servidor confere que ainda é candidata (revisão M4). Nenhum valor nem id de título vem da tela: tudo é relido na fonte (CA 19).</summary>
public sealed record PayoutDecisionsInput(IReadOnlyList<PayoutOrderDecisionInput>? Orders, PayoutNoOrderDecision? NoOrder, string? Justification, Guid? StatementLineId = null)
{
    public static readonly PayoutDecisionsInput Empty = new(null, null, null);
}

public sealed record PayoutConfirmInput(uint Version, PayoutDecisionsInput? Decisions);

public sealed record PayoutUndoInput(uint Version, string Reason);

public sealed record PayoutRefInput(Guid Id, uint Version);

/// <summary>Uma despesa do efeito: o tipo, o rótulo, a conta de "Onde lançar cada tarifa" (código e nome) e o valor.</summary>
public sealed record PayoutEffectExpense(string FeeKind, string Label, string? LedgerAccountName, decimal Amount);

/// <summary>
/// O efeito da confirmação, mostrado antes (CA 7): "Serão baixados N títulos contra o canal, no valor de R$ X, e lançadas despesas de R$ Y. Diferença aceita: R$ Z.".
/// <c>Blocks</c> diz o que falta (com a ação); <c>FeeAccountsToConfirm</c> leva o selo "A confirmar com a contadora" (não bloqueia).
/// </summary>
public sealed record PayoutConfirmationPreview(
    Guid Id,
    string Number,
    uint Version,
    bool CanConfirm,
    bool NoDifference,
    int Titles,
    decimal Cash,
    decimal Expenses,
    decimal AcceptedDifference,
    decimal LeftOpen,
    IReadOnlyList<PayoutEffectExpense> ExpenseLines,
    IReadOnlyList<PayoutDifference> Differences,
    int NoOrderCount,
    decimal NoOrderTotal,
    IReadOnlyList<PayoutBlock> Blocks,
    bool RequiresStatement,
    PayoutStatementLine? StatementLine,
    bool FeeAccountsToConfirm,
    bool SelfConfirmAllowed,
    IReadOnlyList<PayoutStatementLine> StatementLines);

/// <summary>Resultado de um repasse no conjunto (CA 8): confirmado ou o motivo, com a ação.</summary>
public sealed record PayoutConfirmOutcome(Guid Id, string? Number, bool Confirmed, string? Code, string? Message, string? Action);

public sealed record PayoutConfirmManyResult(int Confirmed, int Failed, IReadOnlyList<PayoutConfirmOutcome> Items);

/// <summary>Repasse confirmado ou desfeito: a situação nova e o que o Financeiro gravou.</summary>
public sealed record PayoutConfirmedDto(Guid Id, string Number, string Situation, int Titles, decimal Cash, decimal Expenses, bool SelfConfirmed);

/// <summary>
/// Confirmar e desfazer os repasses (MKT-00m2). <b>Nada é baixado nem lançado sem a confirmação de pessoa</b>, com <c>marketplaces.approve</c> e 2FA no ato (na rota).
/// Quem enviou arquivo para o repasse nunca confirma (S-10, mesmo com a autoconfirmação ligada); a autoconfirmação da conciliação (FIN-10b) só vale para o repasse lido
/// pelo sistema. A confirmação relê tudo na fonte (situação, títulos, versões, contas das tarifas, linha do extrato), chama o Financeiro pelos contratos e marca o
/// repasse na mesma transação; o <c>xmin</c> do repasse e o índice único do Financeiro fazem a segunda confirmação receber 409.
/// </summary>
public sealed class ChannelPayoutConfirmation(
    IMarketplacesDb db,
    IChannelSettlements settlements,
    IChartOfAccounts chart,
    ICurrentUser currentUser,
    IPermissionChecker permissions,
    IEventPublisher events,
    ConnectorResolver connectors,
    TenantContextHolder tenant,
    TimeProvider clock,
    IOptions<PayoutOptions> options)
{
    public const int MaxMany = 50;
    public const string SegregationCode = "segregation_required";
    public const string UploaderMessage = "Você enviou o arquivo deste repasse: outra pessoa com permissão confirma (segregação de função).";
    public const string AlreadyConfirmedCode = "payout_already_confirmed";
    public const string LineChoiceCode = "payout_statement_line_choice";
    public const string LineGoneCode = "payout_statement_line_changed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private bool FinanceReleased => tenant.Resolved?.IsReleased(ChannelPayoutImporter.FinanceModule) == true;

    public async Task<Result<PayoutConfirmationPreview>> PreviewAsync(Guid id, PayoutDecisionsInput? decisions, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, tracked: false, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (import, account) = loaded.Value;
        if (IsUploader(import))
        {
            // Revisão B1: quem enviou o arquivo recebe o bloqueio da segregação antes de qualquer leitura do Financeiro.
            return new PayoutConfirmationPreview(import.Id, import.Number, import.Version, false, false, 0, 0m, 0m, 0m, 0m, [], [], 0, 0m,
                [new PayoutBlock(SegregationCode, UploaderMessage)], import.RequiresStatement, null, false, false, []);
        }

        var built = await BuildAsync(import, account, decisions ?? PayoutDecisionsInput.Empty, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        return await PreviewOfAsync(import, account, built.Value, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<PayoutConfirmationPreview>>> PreviewManyAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count is 0 or > MaxMany)
        {
            return Invalid("ids", $"Escolha de 1 a {MaxMany} repasses.");
        }

        var list = new List<PayoutConfirmationPreview>();
        foreach (var id in ids.Distinct())
        {
            var preview = await PreviewAsync(id, null, cancellationToken);
            if (preview.IsFailure)
            {
                return preview.Error!;
            }

            list.Add(preview.Value!);
        }

        return Result.Success<IReadOnlyList<PayoutConfirmationPreview>>(list);
    }

    /// <summary>"Confirmar repasse" (CA 7, 10 a 12, 16, 17 e 19).</summary>
    public async Task<Result<PayoutConfirmedDto>> ConfirmAsync(Guid id, PayoutConfirmInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var me = currentUser.UserId;
        if (me is null || currentUser.ConnectionId is not null)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Só uma pessoa confirma o repasse.");
        }

        var justification = input.Decisions?.Justification?.Trim();
        if (justification is { Length: > 500 })
        {
            return Invalid("justification", "Escreva a justificativa com até 500 caracteres.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var loaded = await LoadAsync(id, tracked: true, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (import, account) = loaded.Value;
        // A importação do mesmo canal espera esta confirmação terminar (a mesma trava da importação).
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"payout:" + account.Id.ToString("N")}))", cancellationToken);
        await db.Entry(import).ReloadAsync(cancellationToken);
        if (import.IsConfirmed)
        {
            return Error.Conflict(AlreadyConfirmedCode, "Este repasse já foi confirmado.");
        }

        if (import.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O repasse mudou desde que você abriu. Recarregue.");
        }

        if (IsUploader(import))
        {
            return Error.Forbidden(SegregationCode, UploaderMessage);
        }

        var built = await BuildAsync(import, account, input.Decisions ?? PayoutDecisionsInput.Empty, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var (plan, line, _, mapping) = built.Value;
        if (!plan.CanConfirm)
        {
            var block = plan.Blocks[0];
            return Error.Validation(block.Code, block.Message, new Dictionary<string, string[]> { ["payout"] = plan.Blocks.Select(b => b.Message).ToArray() }) with
            {
                Data = new Dictionary<string, object?> { ["blocks"] = plan.Blocks },
            };
        }

        var expenseLines = plan.Expenses.Select(e => new ChannelExpenseLine(e.Kind, mapping[e.Kind], account.CostCenterId, e.Amount)).ToList();
        var request = new ChannelSettlementRequest(import.Id, import.Number, account.ReceivingAccountId!.Value, line!.Id, AllowSelfConfirm: !import.RequiresStatement,
            plan.Items.Select(i => new ChannelSettlementItemInput(i.ReceivableId, i.Version, i.ExpectedFee, i.Cash)).ToList(), plan.Linked, expenseLines);
        var settled = await settlements.SettleAsync(request, cancellationToken);
        if (settled.IsFailure)
        {
            return settled.Error!;
        }

        var result = settled.Value!;
        var decisions = JsonSerializer.Serialize(new
        {
            orders = plan.Differences.Select(d => new { order = d.OrderExternalId, d.Difference, decision = d.Decision?.ToString() }),
            noOrder = plan.NoOrderCount > 0 ? input.Decisions?.NoOrder?.ToString() : null,
            plan.AcceptedDifference,
            plan.LeftOpen,
        }, Json);
        import.MarkConfirmed(me.Value, clock.GetUtcNow(), result.SelfConfirmed, line.Id, justification, decisions);
        events.Publish(new ChannelPayoutConfirmed(import.Id, account.Id, result.Cash, result.Expenses));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "Outra pessoa confirmou este repasse agora. Recarregue.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new PayoutConfirmedDto(import.Id, import.Number, nameof(PayoutSituation.Confirmed), result.Titles, result.Cash, result.Expenses, result.SelfConfirmed);
    }

    /// <summary>
    /// "Confirmar N repasses sem diferença" (CA 8 e 9): um 2FA para o conjunto (na rota); cada repasse na sua transação e com o seu resultado; a falha de um não impede
    /// os outros; o que pede decisão fica fora, com o motivo e a ação. Repetir não confirma duas vezes.
    /// </summary>
    public async Task<Result<PayoutConfirmManyResult>> ConfirmManyAsync(IReadOnlyList<PayoutRefInput> refs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(refs);
        var list = refs.DistinctBy(r => r.Id).ToList();
        if (list.Count is 0 or > MaxMany)
        {
            return Invalid("items", $"Escolha de 1 a {MaxMany} repasses.");
        }

        var outcomes = new List<PayoutConfirmOutcome>();
        foreach (var item in list)
        {
            db.ChangeTracker.Clear();
            var number = await db.PayoutImports.AsNoTracking().Where(i => i.Id == item.Id).Select(i => i.Number).FirstOrDefaultAsync(cancellationToken);
            var preview = await PreviewAsync(item.Id, null, cancellationToken);
            if (preview.IsFailure)
            {
                outcomes.Add(new PayoutConfirmOutcome(item.Id, number, false, preview.Error!.Code, preview.Error.Message, null));
                continue;
            }

            if (!preview.Value!.NoDifference)
            {
                var block = (preview.Value.Blocks.Count > 0 ? preview.Value.Blocks[0] : null) ?? new PayoutBlock("payout_decision_required", "Este repasse tem diferença: confirme um a um.", "Decidir a diferença");
                outcomes.Add(new PayoutConfirmOutcome(item.Id, number, false, block.Code, block.Message, block.Action));
                continue;
            }

            db.ChangeTracker.Clear();
            var confirmed = await ConfirmAsync(item.Id, new PayoutConfirmInput(item.Version, null), cancellationToken);
            outcomes.Add(confirmed.IsSuccess
                ? new PayoutConfirmOutcome(item.Id, number, true, null, null, null)
                : new PayoutConfirmOutcome(item.Id, number, false, confirmed.Error!.Code, confirmed.Error.Message, null));
        }

        db.ChangeTracker.Clear();
        return new PayoutConfirmManyResult(outcomes.Count(o => o.Confirmed), outcomes.Count(o => !o.Confirmed), outcomes);
    }

    /// <summary>"Desfazer a confirmação" (CA 18): motivo e 2FA (na rota); o Financeiro estorna tudo junto; o repasse volta a conferido.</summary>
    public async Task<Result<PayoutConfirmedDto>> UndoAsync(Guid id, PayoutUndoInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var me = currentUser.UserId;
        if (me is null || currentUser.ConnectionId is not null)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Só uma pessoa desfaz a confirmação do repasse.");
        }

        var reason = input.Reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > 200)
        {
            return Invalid("reason", "Informe o motivo (até 200 caracteres).");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var loaded = await LoadAsync(id, tracked: true, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (import, account) = loaded.Value;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"payout:" + account.Id.ToString("N")}))", cancellationToken);
        await db.Entry(import).ReloadAsync(cancellationToken);
        if (!import.IsConfirmed)
        {
            return Error.Conflict("payout_not_confirmed", "Este repasse não está confirmado. Recarregue.");
        }

        if (import.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O repasse mudou desde que você abriu. Recarregue.");
        }

        var undone = await settlements.UndoAsync(import.Id, reason, cancellationToken);
        if (undone.IsFailure)
        {
            return undone.Error!;
        }

        import.Unconfirm(me.Value, clock.GetUtcNow(), reason);
        events.Publish(new ChannelPayoutUnconfirmed(import.Id, account.Id));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "Outra pessoa mudou este repasse agora. Recarregue.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new PayoutConfirmedDto(import.Id, import.Number, nameof(PayoutSituation.WithDifference), undone.Value!.Settlements, 0m, 0m, false);
    }

    private sealed record Built(PayoutPlan Plan, ChannelLineState? Line, IReadOnlyList<ChannelLineState> Candidates, IReadOnlyDictionary<string, Guid> Mapping);

    /// <summary>Relê tudo na fonte e monta a confirmação (CA 19).</summary>
    private async Task<Result<Built>> BuildAsync(PayoutImport import, ChannelAccount account, PayoutDecisionsInput input, CancellationToken ct)
    {
        if (!FinanceReleased)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.ReceivingAccountId is not { } bank)
        {
            return Error.Conflict(ChannelPayoutImporter.NotReadyCode, ChannelPayoutImporter.NotReadyMessage);
        }

        var orderDecisions = new Dictionary<string, PayoutDifferenceDecision>(StringComparer.Ordinal);
        foreach (var decision in input.Orders ?? [])
        {
            if (decision is null || string.IsNullOrWhiteSpace(decision.OrderExternalId) || !Enum.IsDefined(decision.Decision))
            {
                return Invalid("decisions", "Escolha válida para cada diferença.");
            }

            orderDecisions[decision.OrderExternalId] = decision.Decision;
        }

        if (input.NoOrder is { } noOrder && !Enum.IsDefined(noOrder))
        {
            return Invalid("noOrder", "Escolha válida para as movimentações sem pedido.");
        }

        var releases = await db.PayoutReleases.AsNoTracking().Where(r => r.ImportId == import.Id).ToListAsync(ct);
        var receivableIds = releases.Where(r => r.ReceivableId is not null).Select(r => r.ReceivableId!.Value).Distinct().ToList();
        var titles = (await settlements.TitlesAsync(receivableIds, ct)).ToDictionary(t => t.Key,
            t => new PayoutTitle(t.Value.ReceivableId, t.Value.Gross, t.Value.ExpectedFee, t.Value.Paid, t.Value.Open, t.Value.Version));
        var settledIds = releases.Where(r => r.Match == PayoutMatch.AlreadySettled && r.ReceivableId is not null).Select(r => r.ReceivableId!.Value).Distinct().ToList();
        var linkable = await settlements.LinkableReceiptsAsync(bank, settledIds, ct);

        // Tarifa final de cada pedido: a deste repasse mais a dos outros repasses já confirmados (a de um repasse ainda não confirmado não entra no título agora).
        var orderIds = releases.Where(r => r.ChannelOrderId is not null).Select(r => r.ChannelOrderId!.Value).Distinct().ToList();
        var others = orderIds.Count == 0 ? [] : await db.PayoutReleases.AsNoTracking()
            .Where(r => r.ChannelOrderId != null && orderIds.Contains(r.ChannelOrderId!.Value) && r.ImportId != import.Id && r.FeeKind != null)
            .Join(db.PayoutImports.AsNoTracking().Where(i => i.ConfirmedAt != null), r => r.ImportId, i => i.Id, (r, _) => r).ToListAsync(ct);
        var finalFees = releases.Concat(others).Where(r => r.ChannelOrderId is not null && r.FeeKind is not null).GroupBy(r => r.ChannelOrderId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(PayoutConfirmationPlanner.FeeOf));

        var mapping = (await db.ChannelFeeAccounts.AsNoTracking().Where(m => m.AccountId == account.Id && m.LedgerAccountId != null).ToListAsync(ct))
            .ToDictionary(m => m.FeeKind, m => m.LedgerAccountId!.Value, StringComparer.Ordinal);
        var withdrawn = -releases.Where(r => r.Kind == PayoutReleaseKinds.Withdrawal).Sum(r => r.NetAmount);
        // Revisão M4: as linhas candidatas (pendentes, do valor do saque, na janela), da mais perto da data do saque; a escolhida vem da prévia e é conferida aqui.
        var withdrawnOn = releases.Where(r => r.Kind == PayoutReleaseKinds.Withdrawal).Select(r => (DateOnly?)r.ReleasedOn).Max() ?? import.PeriodTo;
        IReadOnlyList<ChannelLineState> candidates = withdrawn > 0
            ? await settlements.PendingLinesAsync(bank, import.PeriodTo, import.PeriodTo.AddDays(options.Value.StatementSearchDays), withdrawn, withdrawnOn, ct)
            : [];
        var lineBlocks = new List<PayoutBlock>();
        ChannelLineState? line;
        if (input.StatementLineId is { } chosen)
        {
            line = candidates.FirstOrDefault(c => c.Id == chosen);
            if (line is null)
            {
                lineBlocks.Add(new PayoutBlock(LineGoneCode, "A linha do extrato escolhida não está mais pendente com o valor do repasse. Recarregue e escolha de novo.", "Escolher a linha do extrato"));
                line = candidates.Count > 0 ? candidates[0] : null;
            }
        }
        else
        {
            line = candidates.Count > 0 ? candidates[0] : null;
            if (candidates.Count > 1)
            {
                lineBlocks.Add(new PayoutBlock(LineChoiceCode, $"Há {candidates.Count} linhas do extrato com o valor do repasse. Escolha a linha do saque.", "Escolher a linha do extrato"));
            }
        }

        var decisions = new PayoutDecisions(orderDecisions, input.NoOrder, input.Justification);
        var plan = PayoutConfirmationPlanner.Plan(releases, titles, finalFees, linkable, mapping.Keys.ToHashSet(StringComparer.Ordinal), line?.Amount, decisions);
        if (lineBlocks.Count > 0)
        {
            plan = plan with { Blocks = [.. lineBlocks, .. plan.Blocks] };
        }

        if (line is not null && await settlements.IsClosedAsync(bank, line.Date, ct))
        {
            plan = plan with { Blocks = [.. plan.Blocks, new PayoutBlock("reconciliation_period_closed", "A conciliação da conta está fechada na data deste repasse.", "Ver a conciliação")] };
        }

        if (plan.Items.Count + plan.Linked.Count > MaxTitles)
        {
            plan = plan with { Blocks = [.. plan.Blocks, new PayoutBlock("payout_too_many_titles", $"Repasse com mais de {MaxTitles} títulos: confirme pelo Financeiro.")] };
        }

        return new Built(plan, line, candidates, mapping);
    }

    /// <summary>Teto de títulos por confirmação (o do Financeiro).</summary>
    public const int MaxTitles = 500;

    private async Task<PayoutConfirmationPreview> PreviewOfAsync(PayoutImport import, ChannelAccount account, Built built, CancellationToken ct)
    {
        var plan = built.Plan;
        var ledgerIds = built.Mapping.Values.Distinct().ToList();
        // Revisão B1: a linha do extrato e as contas contábeis só saem para quem vê o Financeiro.
        var seesFinance = await permissions.HasPermissionAsync("finance", "view", ct);
        var ledger = ledgerIds.Count == 0 || !seesFinance ? new Dictionary<Guid, AccountOption>() : (await chart.FindAsync(ledgerIds, ct)).ToDictionary(a => a.Id);
        var lines = plan.Expenses.Select(e => new PayoutEffectExpense(e.Kind, ChannelFeeKinds.Label(e.Kind),
            built.Mapping.TryGetValue(e.Kind, out var id) && ledger.TryGetValue(id, out var a) ? a.Code + " " + a.Name : null, e.Amount)).ToList();
        var kinds = plan.Expenses.Select(e => e.Kind).ToList();
        var toConfirm = await db.ChannelFeeAccounts.AsNoTracking().AnyAsync(m => m.AccountId == account.Id && kinds.Contains(m.FeeKind) && !m.Confirmed, ct);
        var blocks = plan.Blocks.ToList();
        if (import.IsConfirmed)
        {
            blocks.Insert(0, new PayoutBlock(AlreadyConfirmedCode, "Este repasse já foi confirmado."));
        }
        else if (IsUploader(import))
        {
            blocks.Insert(0, new PayoutBlock(SegregationCode, UploaderMessage));
        }

        var line = seesFinance && built.Line is { } l ? new PayoutStatementLine(l.Id, l.Date, l.Amount, false) : null;
        var candidates = seesFinance ? built.Candidates.Select(c => new PayoutStatementLine(c.Id, c.Date, c.Amount, false)).ToList() : [];
        return new PayoutConfirmationPreview(import.Id, import.Number, import.Version, blocks.Count == 0, blocks.Count == 0 && !plan.NeedsDecision, plan.Items.Count + plan.Linked.Count,
            plan.Cash, plan.ExpenseTotal, plan.AcceptedDifference, plan.LeftOpen, lines, plan.Differences, plan.NoOrderCount, plan.NoOrderTotal, blocks, import.RequiresStatement, line,
            toConfirm, !import.RequiresStatement, candidates);
    }

    private async Task<Result<(PayoutImport Import, ChannelAccount Account)>> LoadAsync(Guid id, bool tracked, CancellationToken ct)
    {
        var query = tracked ? db.PayoutImports : db.PayoutImports.AsNoTracking();
        var import = await query.FirstOrDefaultAsync(i => i.Id == id && i.Status == PayoutImportStatus.Imported, ct);
        var account = import is null ? null : await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == import.AccountId, ct);
        if (import is null || account is null || !connectors.IsChannelReleased(account.Channel))
        {
            return Error.NotFound(Error.Codes.NotFound, "Repasse não encontrado.");
        }

        return (import, account);
    }

    /// <summary>Quem enviou arquivo para o repasse (S-10): nunca confirma.</summary>
    private bool IsUploader(PayoutImport import) =>
        currentUser.UserId is { } me && (import.Uploaders.Contains(me) || (import.Source == PayoutSource.File && import.ImportedBy == me));

    private static Error Invalid(string field, string message) =>
        Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
}
