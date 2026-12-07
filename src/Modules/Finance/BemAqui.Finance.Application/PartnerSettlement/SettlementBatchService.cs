using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// Lote de liquidação diário do aplicativo parceiro (INT-14a, ADR 0058, plano 4.3): cada linha tipada vira <b>um lançamento resumido</b> na conta da <c>accountKey</c>, na
/// data do lote, na conta do plano do mapa (INT-13, caminho Liquidação: só Fora da DRE) e com o centro de custo do mapa ou o padrão do aplicativo; a <c>transferencia</c>
/// vira a transferência entre contas (par de lançamentos fora da DRE). Tudo pendente de conciliação. O aplicativo vem sempre da concessão do token, nunca do corpo;
/// o lote de outro aplicativo é invisível (404 igual).
/// <para>Reenvio com o mesmo <c>externalId</c> substitui o lote (CA 5): linha igual mantém o lançamento (e a conciliação); a que mudou ou sumiu é estornada na data do
/// lote, a conciliação dela é desfeita (a linha do extrato volta a pendente) e a nova entra pendente. Nada é apagado: as linhas anteriores ficam guardadas.</para>
/// </summary>
public sealed class SettlementBatchService(
    IFinanceDb db, ConnectedAppContext app, IPartnerAccountMap map, IPartnerContractDirectory contracts, ReconciliationPeriodGuard period, ICurrentUser currentUser,
    TimeProvider clock, IPartnerPeriodLocks periodLocks)
{
    public const string PeriodClosedCode = "period_closed";
    public const string BatchExistsCode = "settlement_batch_exists";
    public const string ExternalIdConflictCode = "external_id_conflict";
    public const string ContractNotFoundCode = "contract_not_found";
    public const string ReceivableNotFoundCode = "receivable_not_found";
    public const string ManagedByBatchCode = "settlement_batch_managed";
    public const string ReconciliationMixedCode = "settlement_reconciliation_mixed";
    public const string ReplaceReason = "Lote de liquidação substituído pelo aplicativo";

    private const string AppIndex = "ix_settlement_batches_app_external";
    private const string DateIndex = "ix_settlement_batches_app_account_date";
    private const string LineIndex = "ix_settlement_batch_lines_batch_id_revision_sequence";

    private DateOnly Today => BusinessTime.Today(clock);

    /// <summary>Recebe o lote (novo, reenvio igual ou substituição). Nada grava se qualquer conferência falhar.</summary>
    public async Task<Result<(SettlementBatchOutcome Outcome, PartnerSettlementBatchView View)>> ReceiveAsync(PartnerSettlementBatchBody body, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        if (SettlementBatchValidation.Validate(body, Today) is { } invalid)
        {
            return invalid;
        }

        var lines = body.Lines!;
        var date = body.Date!.Value;
        var accountKey = body.AccountKey!;

        // Chaves de conta (INT-13 CA 6b): a do lote e as de destino das transferências.
        var keys = lines.Where(l => l.CounterAccountKey is not null).Select(l => l.CounterAccountKey!).Prepend(accountKey).Distinct(StringComparer.Ordinal).ToList();
        var accounts = await map.ResolveAccountKeysAsync(grant.ClientId, keys, cancellationToken);
        if (accounts.IsFailure)
        {
            return accounts.Error!;
        }

        var bankAccountId = accounts.Value[accountKey];

        // Contratos citados (INT-07b): só os do próprio aplicativo (o da concessão do token), não cancelados nem concluídos e vigentes na data do lote.
        var contractIds = lines.Where(l => l.ContractExternalId is not null).Select(l => l.ContractExternalId!).Distinct(StringComparer.Ordinal).ToList();
        var linked = contractIds.Count == 0 ? new Dictionary<string, PartnerContractRef>() : await contracts.FindAsync(grant.AppId, contractIds, cancellationToken);
        // Regra de vigência do lote: contrato ativo no ERP (nem cancelado nem concluído) e ligação vigente na data do lote (início até a data; fim nulo ou depois dela).
        var found = linked.Where(c => c.Value.Status == ContractState.Active && c.Value.StartsOn <= date && (c.Value.EndsOn is null || c.Value.EndsOn >= date))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        var unknownContracts = contractIds.Where(c => !found.ContainsKey(c)).ToList();
        if (unknownContracts.Count > 0)
        {
            return Error.Validation(ContractNotFoundCode, "Contrato não encontrado: envie o contrato antes do lote.") with
            {
                Data = new Dictionary<string, object?> { ["contractExternalIds"] = unknownContracts },
            };
        }

        // CA 3: a linha recebimento com títulos seria a baixa deles. Ligar o lote ao título fica para story própria (INT-08b D9); até lá, 422 com a lista.
        var receivables = lines.SelectMany(l => l.ReceivableExternalIds ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (receivables.Count > 0)
        {
            // INT-08b (decisão D9): a baixa de título pelo lote continua fora; o recebimento do título vai pelo settlement do próprio título.
            return Error.Validation(ReceivableNotFoundCode, "O lote ainda não baixa títulos: informe o recebimento no próprio título (campo settlement) e deixe receivableExternalIds vazio.") with
            {
                Data = new Dictionary<string, object?> { ["receivableExternalIds"] = receivables },
            };
        }

        // Categoria: a da linha; sem ela, a padrão do contrato (plano 4.3).
        string? CategoryOf(PartnerSettlementLineBody l) => l.Category ?? (l.ContractExternalId is { } c ? found[c].Category : null);
        // Mapa de contas (INT-13): conta Fora da DRE e centro de custo de cada linha; a transferencia não tem conta de resultado (usa as duas chaves de conta).
        var mapped = lines.Where(l => l.Type != SettlementBatchRules.Transfer).ToList();
        IReadOnlyList<ResolvedPartnerLine> resolved = [];
        if (mapped.Count > 0)
        {
            var resolution = await map.ResolveLinesAsync(grant.ClientId, mapped.Select(l => new PartnerLineKey(PartnerMapPath.Settlement, l.Type!, CategoryOf(l))).ToList(), cancellationToken);
            if (resolution.IsFailure)
            {
                return resolution.Error!;
            }

            resolved = resolution.Value;
        }

        // CA 2b: o adiantamento entra numa conta de passivo (Fora da DRE pelo mapa); nunca em receita.
        var advanceAccounts = resolved.Where(x => x.Key.Type == SettlementBatchRules.CustomerAdvance).Select(x => x.AccountId).Distinct().ToList();
        if (advanceAccounts.Count > 0 && await db.Accounts.AsNoTracking().AnyAsync(a => advanceAccounts.Contains(a.Id) && a.Type != AccountType.Liability, cancellationToken))
        {
            return Error.Validation(PartnerAccountMapService.MappingMissingCode, "O adiantamento de cliente precisa ir para uma conta de passivo no mapa de contas do aplicativo.") with
            {
                Data = new Dictionary<string, object?> { ["keys"] = new[] { new MissingMapKey("settlement", SettlementBatchRules.CustomerAdvance, null) } },
            };
        }

        // INT-09b CA 4: competência do aplicativo travada pelo fechamento aceito. A trava compartilhada do aplicativo deixa vários lotes em paralelo, mas espera o aceite
        // (que a pega exclusiva): o lote nunca entra numa competência que acabou de travar. Vale também para o reenvio igual.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await PartnerClosingDecisionService.LockAppSharedAsync(db, grant.AppId, cancellationToken);
        if (await periodLocks.IsClosedAsync(grant.AppId, date, cancellationToken))
        {
            return Error.Conflict(PeriodClosedCode, $"A competência de {date:MM/yyyy} já está fechada para o aplicativo (fechamento aceito). O lote não pode ser gravado nem substituído.");
        }

        var hash = BodyHash(body);
        var batch = await db.SettlementBatches.FirstOrDefaultAsync(b => b.AppId == grant.AppId && b.ExternalId == body.ExternalId, cancellationToken);
        if (batch is not null && (batch.BankAccountId != bankAccountId || batch.Date != date || batch.AccountKey != accountKey))
        {
            return Error.Conflict(ExternalIdConflictCode, "Este externalId já é de um lote de outra conta ou data. Use outro externalId.");
        }

        if (batch is null && await db.SettlementBatches.AnyAsync(b => b.AppId == grant.AppId && b.BankAccountId == bankAccountId && b.Date == date, cancellationToken))
        {
            return Error.Conflict(BatchExistsCode, "Já há um lote do aplicativo para esta conta e data, com outro externalId. Reenvie com o mesmo externalId para substituí-lo.");
        }

        // Reenvio idêntico: "nada mudou", antes da trava de período (não grava nada, então não depende dela).
        if (batch is not null && batch.BodyHash == hash)
        {
            return (SettlementBatchOutcome.Unchanged, await ViewAsync(batch, cancellationToken));
        }

        // CA 5: a linha igual (mesma impressão digital) reaproveita o lançamento anterior; o resto do que havia será estornado. Calculado antes de gravar, para a
        // trava de período e a conferência da conciliação valerem também para o que vai ser estornado.
        List<SettlementBatchLine> previous = batch is null ? [] : await db.SettlementBatchLines.Where(l => l.BatchId == batch.Id && l.SupersededAt == null).ToListAsync(cancellationToken);
        var reusable = previous.GroupBy(l => l.Fingerprint).ToDictionary(g => g.Key, g => new Queue<SettlementBatchLine>(g.OrderBy(l => l.Sequence)), StringComparer.Ordinal);
        var keptLines = new SettlementBatchLine?[lines.Count];
        var fingerprints = new string[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            fingerprints[i] = SettlementBatchRules.Fingerprint(line.Type!, line.Amount, line.Count ?? 1, line.ContractExternalId, CategoryOf(line), line.Memo, line.CounterAccountKey, line.ReceivableExternalIds);
            keptLines[i] = reusable.TryGetValue(fingerprints[i], out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
        }

        var dropped = reusable.Values.SelectMany(q => q).ToList();
        var planned = await PlanReplacementAsync(previous, dropped, cancellationToken);
        if (planned.IsFailure)
        {
            return planned.Error!;
        }

        var plan = planned.Value;

        // CA 7: competência travada. Hoje, o período de conciliação fechado: das contas do lote novo (a do lote e as de destino), das contas das linhas anteriores que
        // serão estornadas (o estorno é na data do lote) e da data de cada linha do extrato cuja conciliação será desfeita. O fechamento do aplicativo (INT-09b) soma aqui.
        var locks = accounts.Value.Values.Select(a => (Account: a, Date: date))
            .Concat(dropped.SelectMany(l => l.CounterBankAccountId is { } c ? new[] { bankAccountId, c } : [bankAccountId]).Select(a => (Account: a, Date: date)))
            .Concat(plan.StatementLines.Select(l => (Account: l.BankAccountId, l.Date)))
            .GroupBy(x => x.Account)
            .Select(g => (Account: g.Key, Date: g.Min(x => x.Date)))
            .ToList();
        foreach (var (account, day) in locks)
        {
            if (await period.IsClosedAsync(account, day, cancellationToken))
            {
                return Error.Conflict(PeriodClosedCode, $"O período de {day:dd/MM/yyyy} está fechado numa das contas do lote. O lote não pode ser gravado nem substituído.");
            }
        }

        var now = clock.GetUtcNow();
        var outcome = SettlementBatchOutcome.Created;
        if (batch is null)
        {
            batch = new SettlementBatch
            {
                AppId = grant.AppId, ClientId = grant.ClientId, AppName = grant.AppName, ConnectionId = grant.ConnectionId, ExternalId = body.ExternalId!, AccountKey = accountKey,
                BankAccountId = bankAccountId, Date = date, ReceivedAt = now,
            };
            db.SettlementBatches.Add(batch);
        }
        else
        {
            outcome = SettlementBatchOutcome.Replaced;
            batch.Revision++;
            batch.ReplacedAt = now;
            batch.ConnectionId = grant.ConnectionId;
            batch.AppName = grant.AppName;

            // INT-14b CA 6: o conteúdo mudou; a conferência sem extrato da versão anterior não vale para esta.
            batch.UncheckWithoutStatement();
        }

        var totals = SettlementBatchRules.Totals(lines.Select(l => (l.Type!, l.Amount)).ToList());
        (batch.TotalIn, batch.TotalOut, batch.Net, batch.LineCount, batch.BodyHash) = (totals.In, totals.Out, totals.Net, totals.Lines, hash);

        var resolvedQueue = new Queue<ResolvedPartnerLine>(resolved);
        var counterAccounts = accounts.Value;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var type = line.Type!;
            var count = line.Count ?? 1;
            var category = CategoryOf(line);
            var resolution = type == SettlementBatchRules.Transfer ? null : resolvedQueue.Dequeue();
            var kept = keptLines[i];
            var effect = SettlementBatchRules.Effect(type, line.Amount);
            var counter = line.CounterAccountKey is { } k ? counterAccounts[k] : (Guid?)null;
            // O que já entrou não muda (INT-13 CA 7): a linha igual fica com a conta e o centro de antes.
            var accountId = kept is null ? resolution?.AccountId : kept.AccountId;
            var costCenterId = kept is null ? resolution?.CostCenterId : kept.CostCenterId;
            Guid? entryId = kept?.BankEntryId;
            Guid? transferId = kept?.TransferId;
            if (kept is null && type == SettlementBatchRules.Transfer)
            {
                transferId = AddTransfer(batch, type, line.Amount, count, line.Memo, counter!.Value, now);
            }
            else if (kept is null)
            {
                entryId = AddEntry(batch, type, effect, count, line.Memo, accountId!.Value, costCenterId, now);
            }

            db.SettlementBatchLines.Add(new SettlementBatchLine
            {
                BatchId = batch.Id, Revision = batch.Revision, Sequence = i + 1, Type = type, Amount = line.Amount, Effect = effect, Count = count,
                ContractExternalId = line.ContractExternalId, ContractId = line.ContractExternalId is { } c ? found[c].ContractId : null, Category = category, Memo = line.Memo,
                CounterAccountKey = line.CounterAccountKey, CounterBankAccountId = counter, ReceivableExternalIds = [.. line.ReceivableExternalIds ?? []], AccountId = accountId,
                CostCenterId = costCenterId, Fingerprint = fingerprints[i], CreatedAt = now, BankEntryId = entryId, TransferId = transferId,
            });
        }

        foreach (var old in previous)
        {
            old.SupersededAt = now;
        }

        ApplyReplacement(batch, plan, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, AppIndex) || DbErrors.IsUniqueViolation(ex, DateIndex) || DbErrors.IsUniqueViolation(ex, LineIndex))
        {
            return Error.Conflict(ExternalIdConflictCode, "Este lote está sendo gravado por outro envio. Tente de novo.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "Este lote mudou durante o envio. Tente de novo.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (outcome, await ViewAsync(batch, cancellationToken));
    }

    /// <summary>O lote do aplicativo pelo <c>externalId</c>; de outro aplicativo ou inexistente, null (404 igual).</summary>
    public async Task<PartnerSettlementBatchView?> FindAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant || SettlementBatchValidation.ExternalId(externalId, "externalId") is not null)
        {
            return null;
        }

        var batch = await db.SettlementBatches.AsNoTracking().FirstOrDefaultAsync(b => b.AppId == grant.AppId && b.ExternalId == externalId, cancellationToken);
        return batch is null ? null : await ViewAsync(batch, cancellationToken);
    }

    /// <summary>
    /// Saldo de adiantamentos por contrato do aplicativo (CA 2b): soma das linhas <c>adiantamento_cliente</c> vigentes. O consumo baixa esse saldo no fechamento (INT-09b).
    /// </summary>
    public async Task<IReadOnlyList<PartnerAdvanceBalance>> AdvanceBalancesAsync(Guid appId, CancellationToken cancellationToken = default) =>
        await (from l in db.SettlementBatchLines.AsNoTracking()
               join b in db.SettlementBatches.AsNoTracking() on l.BatchId equals b.Id
               where b.AppId == appId && l.SupersededAt == null && l.Type == SettlementBatchRules.CustomerAdvance && l.ContractExternalId != null
               group l by l.ContractExternalId into g
               orderby g.Key
               select new PartnerAdvanceBalance(g.Key!, g.Sum(x => x.Amount))).ToListAsync(cancellationToken);

    /// <summary>Recusa estornar à mão um lançamento ou transferência que veio do lote: a correção é o reenvio do lote pelo aplicativo.</summary>
    public static async Task<Error?> GuardManagedAsync(IFinanceDb db, Guid? bankEntryId, Guid? transferId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var managed = await db.SettlementBatchLines.AsNoTracking().AnyAsync(l => (bankEntryId != null && l.BankEntryId == bankEntryId) || (transferId != null && l.TransferId == transferId), cancellationToken);
        return managed
            ? Error.Conflict(ManagedByBatchCode, "Este lançamento veio do lote de liquidação do aplicativo. Para corrigir, o aplicativo reenvia o lote do dia.")
            : null;
    }

    /// <summary>Lançamento resumido sem OP (FIN-04) na conta do lote, com o sinal do tipo e a conta e o centro do mapa; uma transação pendente de conciliação.</summary>
    private Guid AddEntry(SettlementBatch batch, string type, decimal effect, int count, string? memo, Guid accountId, Guid? costCenterId, DateTimeOffset now)
    {
        var entry = new BankEntry
        {
            BankAccountId = batch.BankAccountId, Kind = effect > 0 ? BankEntryKind.OtherIn : BankEntryKind.OtherOut, Date = batch.Date, Amount = effect,
            AccountId = accountId, CostCenterId = costCenterId, Reason = Describe(batch.AppName, type, count, memo), CreatedAt = now, CreatedBy = currentUser.UserId,
        };
        BankMovementService.AddSettlementEntry(db, entry);
        return entry.Id;
    }

    /// <summary>Transferência (CA 4): sai da conta do lote e entra na de destino, par de lançamentos fora da DRE (FIN-04 CA 5).</summary>
    private Guid AddTransfer(SettlementBatch batch, string type, decimal amount, int count, string? memo, Guid counterAccountId, DateTimeOffset now)
    {
        var transfer = new BankTransfer
        {
            FromAccountId = batch.BankAccountId, ToAccountId = counterAccountId, Amount = amount, Date = batch.Date, Description = Describe(batch.AppName, type, count, memo),
            CreatedAt = now, CreatedBy = currentUser.UserId,
        };
        BankMovementService.AddSettlementTransfer(db, transfer);
        return transfer.Id;
    }

    /// <summary>O que a substituição vai estornar e a conciliação que vai desfazer, lido antes de gravar (para a trava de período e a conferência valerem).</summary>
    private sealed record ReplacementPlan(
        List<BankEntry> Entries, List<BankTransfer> Transfers, List<FinancialTransaction> Originals, List<BankReconciliation> Reconciliations,
        List<BankStatementLine> StatementLines, List<FinancialTransaction> LinkedTransactions)
    {
        public static ReplacementPlan Empty => new([], [], [], [], [], []);
    }

    /// <summary>
    /// Lê o lançamento das linhas que saíram ou mudaram e a conciliação delas. A conciliação só é desfeita se <b>todas</b> as transações dela forem do lote: casada
    /// junto com movimento de fora (conciliação N×1 feita na tela), o reenvio é recusado com 409 <c>settlement_reconciliation_mixed</c> e nada é gravado.
    /// </summary>
    private async Task<Result<ReplacementPlan>> PlanReplacementAsync(List<SettlementBatchLine> previous, List<SettlementBatchLine> dropped, CancellationToken ct)
    {
        if (dropped.Count == 0)
        {
            return ReplacementPlan.Empty;
        }

        var entryIds = dropped.Where(l => l.BankEntryId is not null).Select(l => l.BankEntryId!.Value).ToList();
        var transferIds = dropped.Where(l => l.TransferId is not null).Select(l => l.TransferId!.Value).ToList();
        var entries = await db.BankEntries.Where(e => entryIds.Contains(e.Id) && e.ReversedAt == null).ToListAsync(ct);
        var transfers = await db.BankTransfers.Where(t => transferIds.Contains(t.Id) && t.ReversedAt == null).ToListAsync(ct);
        var originals = await db.FinancialTransactions
            .Where(t => t.ReversesTransactionId == null && ((t.BankEntryId != null && entryIds.Contains(t.BankEntryId.Value)) || (t.TransferId != null && transferIds.Contains(t.TransferId.Value))))
            .ToListAsync(ct);

        // INT-14b: também o grupo parcial (linhas ligadas a um lançamento que ainda não fechou a soma, sem a marca de conciliado).
        var originalIds = originals.Select(t => t.Id).ToList();
        var reconciliationIds = await db.BankReconciliationLinks.AsNoTracking().Where(k => originalIds.Contains(k.TransactionId)).Select(k => k.ReconciliationId).Distinct().ToListAsync(ct);
        var reconciliations = await db.BankReconciliations.Where(r => reconciliationIds.Contains(r.Id) && r.UndoneAt == null).ToListAsync(ct);
        if (reconciliations.Count == 0)
        {
            return new ReplacementPlan(entries, transfers, originals, [], [], []);
        }

        var activeIds = reconciliations.Select(r => r.Id).ToList();
        var links = await db.BankReconciliationLinks.AsNoTracking().Where(k => activeIds.Contains(k.ReconciliationId)).ToListAsync(ct);

        // Transações do lote: as originais (não estornos) dos lançamentos e transferências de todas as linhas vigentes.
        var batchEntryIds = previous.Where(l => l.BankEntryId is not null).Select(l => l.BankEntryId!.Value).ToList();
        var batchTransferIds = previous.Where(l => l.TransferId is not null).Select(l => l.TransferId!.Value).ToList();
        var batchTransactions = (await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.ReversesTransactionId == null && ((t.BankEntryId != null && batchEntryIds.Contains(t.BankEntryId.Value)) || (t.TransferId != null && batchTransferIds.Contains(t.TransferId.Value))))
            .Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        if (links.Any(k => !batchTransactions.Contains(k.TransactionId)))
        {
            return Error.Conflict(ReconciliationMixedCode,
                "Uma linha que mudou ou saiu do lote está conciliada junto com movimentos de fora do lote. Peça para desfazerem essa conciliação na tela de conciliação bancária do ERP e reenvie o lote.");
        }

        var lineIds = links.Select(k => k.StatementLineId).Distinct().ToList();
        var linkedIds = links.Select(k => k.TransactionId).Distinct().ToList();
        var statementLines = await db.BankStatementLines.Where(l => lineIds.Contains(l.Id) && l.Status == StatementLineStatus.Reconciled).ToListAsync(ct);
        var linked = await db.FinancialTransactions.Where(t => linkedIds.Contains(t.Id)).ToListAsync(ct);
        return new ReplacementPlan(entries, transfers, originals, reconciliations, statementLines, linked);
    }

    /// <summary>
    /// Estorna o lançamento das linhas que saíram ou mudaram (na data do lote, para o dia continuar certo) e desfaz a conciliação delas: a linha do extrato volta a
    /// pendente para casar com o lançamento novo (CA 5).
    /// </summary>
    private void ApplyReplacement(SettlementBatch batch, ReplacementPlan plan, DateTimeOffset now)
    {
        foreach (var entry in plan.Entries)
        {
            var original = plan.Originals.FirstOrDefault(t => t.Id == entry.TransactionId);
            BankMovementService.ReverseSettlementEntry(db, entry, original?.Id ?? entry.TransactionId, batch.Date, ReplaceReason, now, currentUser.UserId);
        }

        foreach (var transfer in plan.Transfers)
        {
            BankMovementService.ReverseSettlementTransfer(db, transfer, plan.Originals.Where(t => t.TransferId == transfer.Id).ToList(), ReplaceReason, now, currentUser.UserId);
        }

        foreach (var line in plan.StatementLines)
        {
            line.Unreconcile();
        }

        foreach (var transaction in plan.LinkedTransactions)
        {
            transaction.Unreconcile();
        }

        foreach (var reconciliation in plan.Reconciliations)
        {
            reconciliation.Undo(currentUser.UserId, now, ReplaceReason);
        }
    }

    private async Task<PartnerSettlementBatchView> ViewAsync(SettlementBatch batch, CancellationToken ct)
    {
        var lines = await db.SettlementBatchLines.AsNoTracking().Where(l => l.BatchId == batch.Id && l.Revision == batch.Revision).OrderBy(l => l.Sequence).ToListAsync(ct);
        var reconciled = await ReconciledAsync(db, batch.BankAccountId, lines, ct);
        var partial = await PartialAsync(db, batch.BankAccountId, lines, ct);

        // INT-14b: o grupo parcial conta como "partially_reconciled"; a conferência sem extrato (CA 6) é do ERP e não muda o que o aplicativo vê.
        var status = SettlementBatchRules.StatusOf(lines.Count, lines.Count(reconciled.Contains), partial.Count, false);
        return new PartnerSettlementBatchView(batch.ExternalId, batch.AccountKey, batch.Date, StatusCode(status), batch.Revision, batch.ReceivedAt, batch.ReplacedAt,
            new PartnerSettlementTotals(batch.TotalIn, batch.TotalOut, batch.Net, batch.LineCount),
            lines.Select(l => new PartnerSettlementLineView(l.Type, l.Amount, l.Count, l.ContractExternalId, l.Category, l.Memo, l.ReceivableExternalIds, l.CounterAccountKey, reconciled.Contains(l))).ToList());
    }

    /// <summary>Linhas cujo lançamento na conta do lote está conciliado com o extrato.</summary>
    internal static async Task<HashSet<SettlementBatchLine>> ReconciledAsync(IFinanceDb db, Guid bankAccountId, IReadOnlyCollection<SettlementBatchLine> lines, CancellationToken ct)
    {
        var entryIds = lines.Where(l => l.BankEntryId is not null).Select(l => l.BankEntryId!.Value).ToList();
        var transferIds = lines.Where(l => l.TransferId is not null).Select(l => l.TransferId!.Value).ToList();
        var done = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.Reconciled && t.ReversesTransactionId == null && t.BankAccountId == bankAccountId
                && ((t.BankEntryId != null && entryIds.Contains(t.BankEntryId.Value)) || (t.TransferId != null && transferIds.Contains(t.TransferId.Value))))
            .Select(t => new { t.BankEntryId, t.TransferId }).ToListAsync(ct);
        var entries = done.Where(d => d.BankEntryId is not null).Select(d => d.BankEntryId!.Value).ToHashSet();
        var transfers = done.Where(d => d.TransferId is not null).Select(d => d.TransferId!.Value).ToHashSet();
        return lines.Where(l => (l.BankEntryId is { } e && entries.Contains(e)) || (l.TransferId is { } t && transfers.Contains(t))).ToHashSet();
    }

    /// <summary>
    /// INT-14b CA 3: linhas cujo lançamento ainda não fechou a soma, mas já tem linhas do extrato ligadas por um grupo parcial ativo ("Parcialmente conciliado").
    /// </summary>
    internal static async Task<HashSet<SettlementBatchLine>> PartialAsync(IFinanceDb db, Guid bankAccountId, IReadOnlyCollection<SettlementBatchLine> lines, CancellationToken ct)
    {
        var entryIds = lines.Where(l => l.BankEntryId is not null).Select(l => l.BankEntryId!.Value).ToList();
        var transferIds = lines.Where(l => l.TransferId is not null).Select(l => l.TransferId!.Value).ToList();
        if (entryIds.Count == 0 && transferIds.Count == 0)
        {
            return [];
        }

        var open = await db.FinancialTransactions.AsNoTracking()
            .Where(t => !t.Reconciled && t.ReversesTransactionId == null && t.BankAccountId == bankAccountId
                && ((t.BankEntryId != null && entryIds.Contains(t.BankEntryId.Value)) || (t.TransferId != null && transferIds.Contains(t.TransferId.Value))))
            .Select(t => new { t.Id, t.BankEntryId, t.TransferId }).ToListAsync(ct);
        if (open.Count == 0)
        {
            return [];
        }

        var openIds = open.Select(t => t.Id).ToList();
        var active = (await db.BankReconciliationLinks.AsNoTracking().Where(k => openIds.Contains(k.TransactionId))
            .Join(db.BankReconciliations.AsNoTracking().Where(r => r.UndoneAt == null), k => k.ReconciliationId, r => r.Id, (k, _) => k.TransactionId)
            .Distinct().ToListAsync(ct)).ToHashSet();
        var touched = open.Where(t => active.Contains(t.Id)).ToList();
        var entries = touched.Where(d => d.BankEntryId is not null).Select(d => d.BankEntryId!.Value).ToHashSet();
        var transfers = touched.Where(d => d.TransferId is not null).Select(d => d.TransferId!.Value).ToHashSet();
        return lines.Where(l => (l.BankEntryId is { } e && entries.Contains(e)) || (l.TransferId is { } t && transfers.Contains(t))).ToHashSet();
    }

    public static string StatusCode(SettlementBatchStatus status) => status switch
    {
        SettlementBatchStatus.Reconciled => "reconciled",
        SettlementBatchStatus.PartiallyReconciled => "partially_reconciled",
        _ => "received",
    };

    /// <summary>Descrição do lançamento resumido: aplicativo, tipo, quantidade e o memo (já conferido sem dado pessoal).</summary>
    public static string Describe(string appName, string type, int count, string? memo)
    {
        var text = $"Liquidação {appName}: {SettlementBatchRules.Labels[type]}"
            + (count > 1 ? $" ({count.ToString(CultureInfo.InvariantCulture)} mov.)" : string.Empty)
            + (string.IsNullOrWhiteSpace(memo) ? string.Empty : " · " + memo);
        return Cut(text, 200);
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Corpo normalizado (o que o aplicativo mandou, sem espaços nem ordem de campos): reenvio idêntico não refaz nada.</summary>
    private static string BodyHash(PartnerSettlementBatchBody body)
    {
        var builder = new StringBuilder();
        builder.Append(body.ExternalId).Append('|').Append(body.AccountKey).Append('|').Append(body.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        foreach (var l in body.Lines!)
        {
            builder.Append('\n').Append(SettlementBatchRules.Fingerprint(l.Type!, l.Amount, l.Count ?? 1, l.ContractExternalId, l.Category, l.Memo, l.CounterAccountKey, l.ReceivableExternalIds));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}
