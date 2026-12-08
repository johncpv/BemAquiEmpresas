using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Aceitar o fechamento (CA 1): o resultado que a pessoa viu na tela e, quando algum contrato não está mais ativo, a confirmação explícita.</summary>
public sealed record PartnerClosingAcceptInput(decimal? Result, bool ConfirmInactiveContracts = false);

/// <summary>Recusar o fechamento (CA 2), com o motivo que vai para o aplicativo.</summary>
public sealed record PartnerClosingRejectInput(string? Reason);

/// <summary>"Aceitar sozinho quando não há divergência" (CA 3): só o Proprietário, com o código do autenticador; <c>Seen</c> é o valor que a tela mostrava.</summary>
public sealed record PartnerClosingAutoAcceptInput(bool Enabled, bool? Seen, string? Code);

/// <summary>Saldo de adiantamentos anterior à integração (decisão do PO): aplicativo, contrato, valor e a competência em que passa a valer (<c>AAAA-MM</c>).</summary>
public sealed record PartnerAdvanceOpeningInput(string? ClientId, string? ContractExternalId, decimal? Amount, string? Competence);

public sealed record PartnerAdvanceOpeningView(Guid Id, string ClientId, string ContractExternalId, Guid ContractId, string Competence, decimal Amount, DateTimeOffset InformedAt, bool Locked);

/// <summary>Resultado da decisão: a situação nova e, no aceite, quantos lançamentos entraram.</summary>
public sealed record PartnerClosingDecision(Guid Id, PartnerClosingStatus Status, int Entries, bool AutoAccepted);

/// <summary>
/// Aceite e recusa do fechamento de competência por pessoa, aceite automático e saldo de abertura dos adiantamentos (INT-09b, plano §4.3 e §5.2). Segregação: só
/// usuário do tenant com <c>finance.approve</c> decide (nunca concedida a aplicativo; a chamada com o token de um aplicativo é recusada aqui também). Concorrência:
/// aceitar, recusar e receber fechamento do mesmo aplicativo pegam a mesma trava (<c>pg_advisory_xact_lock</c> do aplicativo), e o lote de liquidação a pega
/// compartilhada; quem chega depois relê a situação (409 <c>concurrency_conflict</c>). Cada contrato é travado com a chave do contrato externo, como na entrada.
/// </summary>
public sealed class PartnerClosingDecisionService(
    IFinanceDb db, IPartnerContractDirectory contracts, IEventPublisher events, ICurrentUser currentUser, IUserDirectory users, INotificationService notifications,
    IStepUpTwoFactor stepUp, ConnectedAppContext app, TimeProvider clock) : IPartnerPeriodLocks
{
    public const string AutoAcceptKey = "finance.partner_closing_auto_accept";
    public const string AutoAcceptQuestion = "Aceitar sozinho o fechamento do aplicativo quando não há divergência?";
    public const string NotificationType = "finance.partner_closing";

    /// <summary>Chave da trava de transação do aplicativo: a mesma da entrada do fechamento (INT-09a) e, compartilhada, a do lote de liquidação.</summary>
    public static string AppLockKey(Guid appId) => appId.ToString("N") + ":period-closing";

    public static Task LockAppAsync(IFinanceDb db, Guid appId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var key = AppLockKey(appId);
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>Trava compartilhada (lote de liquidação): vários lotes em paralelo, mas nenhum no meio de um aceite ou de uma entrada de fechamento.</summary>
    public static Task LockAppSharedAsync(IFinanceDb db, Guid appId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var key = AppLockKey(appId);
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", ct);
    }

    // ---------- trava da competência (CA 4) ----------

    public Task<bool> IsClosedAsync(Guid appId, DateOnly date, CancellationToken cancellationToken = default)
    {
        var month = new DateOnly(date.Year, date.Month, 1);
        return db.PartnerPeriodClosings.AsNoTracking().AnyAsync(c => c.AppId == appId && c.Status == PartnerClosingStatus.Accepted && c.Competence >= month, cancellationToken);
    }

    // ---------- aceite e recusa por pessoa ----------

    public async Task<Result<PartnerClosingDecision>> AcceptAsync(Guid id, PartnerClosingAcceptInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Person() is { } refused)
        {
            return refused;
        }

        if (input.Result is null)
        {
            return PartnerClosingAcceptanceRules.Invalid("result", "Confirme o resultado do fechamento.");
        }

        var appId = await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.Id == id).Select(c => (Guid?)c.AppId).FirstOrDefaultAsync(cancellationToken);
        if (appId is not { } owner)
        {
            return NotFound();
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAppAsync(db, owner, cancellationToken);
        var closing = await db.PartnerPeriodClosings.FirstAsync(c => c.Id == id, cancellationToken);
        if (closing.Status != PartnerClosingStatus.AwaitingAcceptance)
        {
            return await DecidedAsync(closing, cancellationToken);
        }

        if (input.Result != closing.Result)
        {
            return PartnerClosingAcceptanceRules.Invalid("result", "O resultado confirmado não é o do fechamento. Recarregue a tela e confira os totais.");
        }

        // INT-18 CA 28: operações do aplicativo aguardando aprovação na competência são resolvidas antes do aceite (o resultado ainda pode mudar).
        if (await PendingOperationsAsync(db, owner, closing.Competence, cancellationToken) is var waiting and > 0)
        {
            return Error.Conflict(OperationsPendingCode, PendingOperationsMessage(waiting));
        }

        var rows = await db.PartnerPeriodClosingContracts.Where(c => c.ClosingId == id).ToListAsync(cancellationToken);
        var links = await LockContractsAsync(owner, rows, cancellationToken);
        var inactive = PartnerClosingAcceptanceRules.InactiveContracts(rows, links, closing.Competence);
        if (inactive.Count > 0 && !input.ConfirmInactiveContracts)
        {
            // Decisão da INT-09b (pendente de confirmação do PO): contrato cancelado ou concluído depois do envio só entra no resultado com a confirmação explícita.
            return Error.Conflict(PartnerClosingAcceptanceRules.InactiveContractsCode,
                $"{inactive.Count} contrato(s) do fechamento não estão mais ativos. Confira e confirme para lançar o resultado neles.") with
            {
                Data = new Dictionary<string, object?> { ["contracts"] = inactive },
            };
        }

        var count = await AcceptCoreAsync(closing, rows, currentUser.UserId, automatically: false, inactive.Count > 0, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new PartnerClosingDecision(closing.Id, closing.Status, count, false);
    }

    public async Task<Result<PartnerClosingDecision>> RejectAsync(Guid id, PartnerClosingRejectInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Person() is { } refused)
        {
            return refused;
        }

        if (PartnerClosingAcceptanceRules.ValidateReason(input.Reason) is { } invalid)
        {
            return invalid;
        }

        var appId = await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.Id == id).Select(c => (Guid?)c.AppId).FirstOrDefaultAsync(cancellationToken);
        if (appId is not { } owner)
        {
            return NotFound();
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAppAsync(db, owner, cancellationToken);
        var closing = await db.PartnerPeriodClosings.FirstAsync(c => c.Id == id, cancellationToken);
        if (closing.Status != PartnerClosingStatus.AwaitingAcceptance)
        {
            return await DecidedAsync(closing, cancellationToken);
        }

        var reason = input.Reason!.Trim();
        closing.Reject(currentUser.UserId!.Value, reason, clock.GetUtcNow());
        events.Publish(new PartnerPeriodClosingRejected(closing.Id, closing.AppId, closing.ExternalId, PartnerClosingRules.FormatCompetence(closing.Competence)));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return new PartnerClosingDecision(closing.Id, closing.Status, 0, false);
    }

    /// <summary>
    /// Aceite automático na chegada (CA 3), chamado pela entrada do fechamento já com a trava do aplicativo e dos contratos: só com o parâmetro ligado e sem divergência.
    /// Devolve true se aceitou.
    /// </summary>
    internal async Task<bool> TryAutoAcceptAsync(PartnerPeriodClosing closing, IReadOnlyDictionary<string, PartnerContractRef> links, CancellationToken ct)
    {
        if (!await AutoAcceptEnabledAsync(ct))
        {
            return false;
        }

        if (await PendingOperationsAsync(db, closing.AppId, closing.Competence, ct) > 0)
        {
            return false; // INT-18 CA 28: com operação aguardando aprovação, o aceite é de pessoa.
        }

        var rows = await db.PartnerPeriodClosingContracts.Where(c => c.ClosingId == closing.Id).ToListAsync(ct);
        var hasAdjustments = await db.PartnerPeriodClosingLines.AnyAsync(l => l.ClosingId == closing.Id && l.LineType == PartnerClosingRules.Adjustment, ct);
        if (!PartnerClosingAcceptanceRules.CanAutoAccept(true, closing, PartnerClosingAcceptanceRules.InactiveContracts(rows, links, closing.Competence).Count, hasAdjustments))
        {
            return false;
        }

        await AcceptCoreAsync(closing, rows, by: null, automatically: true, inactiveConfirmed: false, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>INT-18 CA 28: operações do aplicativo aguardando aprovação na competência.</summary>
    public const string OperationsPendingCode = "operations_pending";

    public static string PendingOperationsMessage(int count) =>
        (count == 1 ? "1 operação do aplicativo aguardando aprovação" : $"{count} operações do aplicativo aguardando aprovação")
        + " nesta competência. Aprove ou recuse na fila (Financeiro > Aprovações > Baixas de aplicativos) antes de fechar.";

    public static Task<int> PendingOperationsAsync(IFinanceDb db, Guid appId, DateOnly competence, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PartnerPendingOperations.AsNoTracking().CountAsync(o => o.AppId == appId && o.Competence == competence && o.Status == PartnerOperationStatuses.Pending, ct);
    }

    /// <summary>Avisa quem pode aceitar que há fechamento aguardando (próximo passo, R-PRP-5): uma notificação por pessoa com <c>finance.approve</c>.</summary>
    internal async Task NotifyAwaitingAsync(PartnerPeriodClosing closing, CancellationToken ct)
    {
        var title = $"Fechamento {PartnerClosingRules.Label(closing.Competence)} de {closing.AppName} aguardando aceite";
        foreach (var user in await users.UsersWithPermissionAsync("finance.approve", ct))
        {
            notifications.Notify(user, NotificationType, title, "/app/financeiro/fechamentos/" + closing.Id);
        }
    }

    /// <summary>
    /// O aceite (CA 1, 1b, 5, 6 e 7): grava os lançamentos de resultado e o consumo dos adiantamentos na competência, marca "Aceito" (a competência trava para o aplicativo,
    /// CA 4) e publica <see cref="PartnerPeriodClosingAccepted"/> na mesma transação (outbox).
    /// </summary>
    private async Task<int> AcceptCoreAsync(PartnerPeriodClosing closing, List<PartnerPeriodClosingContract> rows, Guid? by, bool automatically, bool inactiveConfirmed, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lines = await db.PartnerPeriodClosingLines.AsNoTracking().Where(l => l.ClosingId == closing.Id).ToListAsync(ct);
        var consumers = rows.Where(r => r.AdvancesConsumed is > 0).Select(r => r.ContractId).ToList();
        var centers = new Dictionary<Guid, Guid?>();
        if (consumers.Count > 0)
        {
            // O centro do consumo é o da recarga mais recente do contrato (o filtro por centro de custo do DRE fecha o saldo de adiantamentos).
            var topups = await (from l in db.SettlementBatchLines.AsNoTracking()
                                join b in db.SettlementBatches.AsNoTracking() on l.BatchId equals b.Id
                                where b.AppId == closing.AppId && l.SupersededAt == null && l.Type == SettlementBatchRules.CustomerAdvance
                                    && l.ContractId != null && consumers.Contains(l.ContractId.Value)
                                orderby b.Date descending, l.CreatedAt descending
                                select new { ContractId = l.ContractId!.Value, l.CostCenterId }).ToListAsync(ct);
            foreach (var t in topups)
            {
                centers.TryAdd(t.ContractId, t.CostCenterId);
            }
        }

        var entries = PartnerClosingAcceptanceRules.Entries(closing, lines, rows, centers, now);
        db.PartnerClosingEntries.AddRange(entries);
        closing.Accept(by, automatically, inactiveConfirmed, now);
        events.Publish(new PartnerPeriodClosingAccepted(closing.Id, closing.AppId, closing.ExternalId, PartnerClosingRules.FormatCompetence(closing.Competence), closing.Result,
            automatically));
        return entries.Count;
    }

    private async Task<IReadOnlyDictionary<string, PartnerContractRef>> LockContractsAsync(Guid appId, List<PartnerPeriodClosingContract> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.ContractExternalId).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal);
        }

        var known = await contracts.FindAsync(appId, ids, ct);
        await AdvisoryLocks.LockAllAsync(db.Database, PartnerClosingService.LockKeys(appId, known), ct);
        return known.Count == 0 ? known : await contracts.FindAsync(appId, known.Keys.ToList(), ct);
    }

    /// <summary>Segundo aceite ou recusa (CA 8): um vence; o outro recebe 409 com quem decidiu.</summary>
    private async Task<Error> DecidedAsync(PartnerPeriodClosing closing, CancellationToken ct)
    {
        var who = closing.AutoAccepted ? "o aceite automático" : closing.DecidedBy is { } by ? await users.DisplayNameAsync(by, ct) ?? "outra pessoa" : "outra pessoa";
        var what = closing.Status == PartnerClosingStatus.Accepted ? "aceito" : "recusado";
        return Error.Conflict(PartnerClosingAcceptanceRules.ConcurrencyCode, $"Este fechamento já foi {what} por {who}. Recarregue a tela.");
    }

    /// <summary>Segregação: decide só usuário do tenant; o token de aplicativo nunca aceita nem recusa (mesmo que a rota escape do filtro de permissão).</summary>
    private Error? Person() =>
        app.Current is not null || currentUser.UserId is null ? Error.Forbidden(Error.Codes.Forbidden, "Só uma pessoa do Financeiro aceita ou recusa o fechamento.") : null;

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Fechamento não encontrado.");

    // ---------- aceite automático (CA 3) ----------

    public async Task<bool> AutoAcceptEnabledAsync(CancellationToken cancellationToken = default) =>
        await db.FinanceParameters.AsNoTracking().Where(p => p.Key == AutoAcceptKey).Select(p => (decimal?)p.Value).FirstOrDefaultAsync(cancellationToken) is > 0;

    /// <summary>
    /// Liga ou desliga o aceite automático, nesta ordem (como a FIN-10a): só o Proprietário; o valor visto ainda é o gravado; 2FA ativo; o código foi mandado e vale. A
    /// auditoria (antes e depois) vem do interceptor do parâmetro; os outros Proprietários são avisados.
    /// </summary>
    public async Task<Result<bool>> SetAutoAcceptAsync(PartnerClosingAutoAcceptInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me || app.Current is not null || !(await users.OwnerIdsAsync(cancellationToken)).Contains(me))
        {
            return Error.Forbidden(Error.Codes.Forbidden, FinanceParametersService.OnlyOwnerMessage);
        }

        var parameter = await db.FinanceParameters.FirstOrDefaultAsync(p => p.Key == AutoAcceptKey, cancellationToken);
        var current = parameter?.Value > 0;
        if (input.Seen is { } seen && seen != current)
        {
            return Error.Conflict(FinanceParametersService.ChangedCode, FinanceParametersService.ChangedMessage);
        }

        if (input.Enabled == current)
        {
            return current;
        }

        if (!await stepUp.IsEnrolledAsync(me, cancellationToken))
        {
            return Error.Forbidden(FinanceParametersService.TwoFactorRequiredCode, FinanceParametersService.EnrollMessage) with
            {
                Data = new Dictionary<string, object?> { ["enrolled"] = false },
            };
        }

        if (string.IsNullOrWhiteSpace(input.Code))
        {
            return Error.Forbidden(FinanceParametersService.TwoFactorRequiredCode, FinanceParametersService.CodeMissingMessage) with
            {
                Data = new Dictionary<string, object?> { ["enrolled"] = true },
            };
        }

        if (!await stepUp.VerifyAsync(me, input.Code, cancellationToken))
        {
            return Error.Forbidden(FinanceParametersService.TwoFactorInvalidCode, FinanceParametersService.CodeInvalidMessage);
        }

        var now = clock.GetUtcNow();
        if (parameter is null)
        {
            db.FinanceParameters.Add(new FinanceParameter { Key = AutoAcceptKey, Value = input.Enabled ? 1 : 0, UpdatedAt = now });
        }
        else
        {
            parameter.Value = input.Enabled ? 1 : 0;
            parameter.UpdatedAt = now;
        }

        var who = await users.DisplayNameAsync(me, cancellationToken) ?? "Um usuário";
        var title = $"{who} {(input.Enabled ? "ligou" : "desligou")} \"{AutoAcceptQuestion}\"";
        foreach (var owner in (await users.OwnerIdsAsync(cancellationToken)).Where(o => o != me))
        {
            notifications.Notify(owner, "finance.parameters", title, "/app/financeiro/fechamentos");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            return Error.Conflict(FinanceParametersService.ChangedCode, FinanceParametersService.ChangedMessage);
        }

        return input.Enabled;
    }

    // ---------- saldo de abertura dos adiantamentos (decisão do PO) ----------

    public async Task<IReadOnlyList<PartnerAdvanceOpeningView>> OpeningsAsync(string? clientId, CancellationToken cancellationToken = default)
    {
        var query = db.PartnerAdvanceOpenings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            query = query.Where(o => o.ClientId == clientId);
        }

        var rows = await query.OrderBy(o => o.ClientId).ThenBy(o => o.ContractExternalId).Take(500).ToListAsync(cancellationToken);
        var locked = await LockedOpeningsAsync(rows.Select(r => r.ContractId).ToList(), cancellationToken);
        return rows.Select(o => View(o, locked.Contains(o.ContractId))).ToList();
    }

    /// <summary>
    /// Informa (ou corrige, enquanto nenhum fechamento aceito usou) o saldo de adiantamentos anterior à integração de um contrato do aplicativo. O aplicativo é achado
    /// pelo <c>client_id</c> entre os que já mandaram fechamento; o contrato precisa ser dele (404 igual ao inexistente).
    /// </summary>
    public async Task<Result<PartnerAdvanceOpeningView>> SaveOpeningAsync(PartnerAdvanceOpeningInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Person() is { } refused)
        {
            return refused;
        }

        if (input.Amount is not { } amount || amount < 0 || decimal.Round(amount, 2) != amount || amount > PartnerClosingRules.MaxAmount)
        {
            return PartnerClosingAcceptanceRules.Invalid("amount", "Informe o saldo em reais, com até 2 casas, maior ou igual a zero.");
        }

        if (PartnerClosingRules.ParseCompetence(input.Competence) is not { } asOf)
        {
            return PartnerClosingAcceptanceRules.Invalid("competence", "Informe a competência no formato AAAA-MM.");
        }

        if (string.IsNullOrWhiteSpace(input.ClientId) || string.IsNullOrWhiteSpace(input.ContractExternalId) || input.ContractExternalId.Length > 80)
        {
            return PartnerClosingAcceptanceRules.Invalid("contractExternalId", "Informe o aplicativo e o contrato.");
        }

        var appId = await db.PartnerClosingRefusals.AsNoTracking().Where(r => r.ClientId == input.ClientId).Select(r => (Guid?)r.AppId).FirstOrDefaultAsync(cancellationToken)
            ?? await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.ClientId == input.ClientId).Select(c => (Guid?)c.AppId).FirstOrDefaultAsync(cancellationToken);
        if (appId is not { } owner)
        {
            return Error.NotFound(Error.Codes.NotFound, "Aplicativo ou contrato não encontrado.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAppAsync(db, owner, cancellationToken);
        var link = (await contracts.FindAsync(owner, [input.ContractExternalId], cancellationToken)).GetValueOrDefault(input.ContractExternalId);
        if (link is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Aplicativo ou contrato não encontrado.");
        }

        if ((await LockedOpeningsAsync([link.ContractId], cancellationToken)).Count > 0)
        {
            return Error.Conflict(PartnerClosingAcceptanceRules.OpeningLockedCode,
                "Um fechamento aceito já usou o saldo de adiantamentos deste contrato. A correção agora é por ajuste no próximo fechamento.");
        }

        // Revisão de segurança B1: o fechamento aguardando aceite foi conferido contra o saldo de abertura atual; trocar agora faria o aceite lançar sobre um saldo
        // que a conferência não viu.
        if (await (from row in db.PartnerPeriodClosingContracts.AsNoTracking()
                   join pending in db.PartnerPeriodClosings.AsNoTracking() on row.ClosingId equals pending.Id
                   where pending.Status == PartnerClosingStatus.AwaitingAcceptance && row.AdvancesOpening != null && row.ContractId == link.ContractId
                   select row.Id).AnyAsync(cancellationToken))
        {
            return Error.Conflict(PartnerClosingAcceptanceRules.OpeningPendingCode,
                "Há um fechamento aguardando aceite que já usou o saldo de abertura deste contrato. Recuse ou aceite esse fechamento antes de mudar o saldo.");
        }

        var now = clock.GetUtcNow();
        var opening = await db.PartnerAdvanceOpenings.FirstOrDefaultAsync(o => o.AppId == owner && o.ContractExternalId == input.ContractExternalId, cancellationToken);
        if (opening is null)
        {
            opening = new PartnerAdvanceOpening { AppId = owner, ClientId = input.ClientId, ContractExternalId = input.ContractExternalId, ContractId = link.ContractId };
            db.PartnerAdvanceOpenings.Add(opening);
        }

        (opening.Amount, opening.AsOf, opening.InformedBy, opening.InformedAt) = (amount, asOf, currentUser.UserId, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict(PartnerClosingAcceptanceRules.ConcurrencyCode, "Outra pessoa informou o saldo deste contrato agora. Recarregue a tela.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return View(opening, false);
    }

    /// <summary>Contratos cujo saldo de adiantamentos já entrou num fechamento aceito: o saldo de abertura deles não muda mais.</summary>
    private async Task<HashSet<Guid>> LockedOpeningsAsync(List<Guid> contractIds, CancellationToken ct) =>
        contractIds.Count == 0
            ? []
            : (await (from row in db.PartnerPeriodClosingContracts.AsNoTracking()
                      join closing in db.PartnerPeriodClosings.AsNoTracking() on row.ClosingId equals closing.Id
                      where closing.Status == PartnerClosingStatus.Accepted && row.AdvancesOpening != null && contractIds.Contains(row.ContractId)
                      select row.ContractId).Distinct().ToListAsync(ct)).ToHashSet();

    private static PartnerAdvanceOpeningView View(PartnerAdvanceOpening o, bool locked) =>
        new(o.Id, o.ClientId, o.ContractExternalId, o.ContractId, PartnerClosingRules.FormatCompetence(o.AsOf), o.Amount, o.InformedAt, locked);
}
