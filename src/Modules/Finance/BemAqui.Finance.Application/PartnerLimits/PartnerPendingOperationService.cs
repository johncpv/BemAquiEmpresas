using System.Text.Json;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>Operação do aplicativo vista pelo próprio aplicativo (<c>GET /integration/pending-operations/{id}</c>, INT-18 CA 9). Sem nome de pessoa nem texto interno.</summary>
public sealed record PartnerPendingOperationView(
    Guid Id, string ExternalId, string Kind, string Status, string Reason, decimal Amount, DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt, string? RejectCode,
    string? NotExecutedCode);

/// <summary>Linha da fila de aprovação (CA 18): o que falta do teto do dia vem em <c>RemainingCount</c>/<c>RemainingAmount</c> (nulo com o teto desligado).</summary>
public sealed record PartnerPendingOperationRow(
    Guid Id, Guid AppId, string ClientId, string AppName, Guid ReceivableId, string ReceivableNumber, string ExternalId, string Kind, string KindLabel, decimal Amount,
    string Reason, string ReasonText, string Status, string StatusLabel, DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt, string? DecidedByName, string? DecisionText,
    string? RejectCode, string? Note, string? NotExecutedCode, int? RemainingCount, decimal? RemainingAmount);

/// <summary>Recusa (CA 8 e 9): código que vai ao parceiro e o texto interno obrigatório.</summary>
public sealed record PartnerPendingRejectBody(string? Code, string? Note);

/// <summary>Aprovação em lote (CA 8), até <see cref="PartnerPendingOperationService.MaxBatch"/> operações.</summary>
public sealed record PartnerPendingBatchBody(IReadOnlyList<Guid>? Ids);

/// <summary>Resultado de cada operação do lote: <c>approved</c>, <c>not_executed</c> (com a mensagem) ou o erro que barrou a decisão.</summary>
public sealed record PartnerPendingBatchItem(Guid Id, string Status, string? Message);

/// <summary>
/// Fila das operações do aplicativo acima do teto (INT-18 CA 8, 16, 18, 24 e 25). A decisão é atômica: a operação é tomada com o <c>xmin</c> sob a trava da linha;
/// a segunda decisão concorrente recebe 409. Aprovar executa a operação como se tivesse chegado agora, com as regras da rota e a concessão atual do aplicativo; se uma
/// regra não vale mais, a operação fica "Não executada" com o motivo e nada do título muda (savepoint).
/// </summary>
public sealed class PartnerPendingOperationService(
    IFinanceDb db, PartnerReceivableService receivables, ConnectedAppContext app, IConnectedAppAccess access, IAppDefinitions apps, TenantContextHolder tenant,
    IPermissionChecker permissions, ICurrentUser currentUser, IUserDirectory users, IEventPublisher events, PartnerLimitGate limits, TimeProvider clock)
{
    public const int MaxBatch = 100;
    public const string DecidedCode = "operation_already_decided";
    public const string DecidedMessage = "Esta operação já foi decidida por outra pessoa. Atualize a fila.";
    public const string SegregationMessage =
        "Você alterou o limite de baixa deste aplicativo nas últimas 24 horas e por isso não pode aprovar nem recusar as operações dele. Peça a outra pessoa com finance.approve.";

    /// <summary>Motivo da "Não executada" quando o aplicativo não pode mais agir (desconectado, suspenso, sem escopo ou módulo não liberado).</summary>
    public const string AppUnavailableCode = "app_unavailable";

    private static readonly HashSet<string> RejectCodes = new(StringComparer.Ordinal)
    {
        PartnerRejectCodes.NotRecognized, PartnerRejectCodes.Duplicate, PartnerRejectCodes.WrongAmount, PartnerRejectCodes.Other,
    };

    /// <summary>A operação do próprio aplicativo; de outro aplicativo ou inexistente, null (404 igual, CA 16).</summary>
    public async Task<PartnerPendingOperationView?> GetForAppAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant)
        {
            return null;
        }

        return await db.PartnerPendingOperations.AsNoTracking().Where(o => o.Id == id && o.AppId == grant.AppId)
            .Select(o => new PartnerPendingOperationView(o.Id, o.ExternalId, o.Kind, o.Status, o.Reason, o.Amount, o.RequestedAt, o.DecidedAt, o.RejectCode, o.NotExecutedCode))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>A fila (CA 18): filtros por aplicativo e situação (padrão: aguardando), mais antigas primeiro.</summary>
    public async Task<IReadOnlyList<PartnerPendingOperationRow>> ListAsync(string? clientId, string? status, CancellationToken cancellationToken = default)
    {
        var query = db.PartnerPendingOperations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            query = query.Where(o => o.ClientId == clientId);
        }

        var wanted = string.IsNullOrWhiteSpace(status) ? PartnerOperationStatuses.Pending : status;
        if (wanted != "all")
        {
            query = query.Where(o => o.Status == wanted);
        }

        var rows = await query.OrderBy(o => o.RequestedAt).Take(500)
            .Join(db.Receivables.AsNoTracking(), o => o.ReceivableId, r => r.Id, (o, r) => new { Operation = o, r.Number }).ToListAsync(cancellationToken);
        var deciders = rows.Where(r => r.Operation.DecidedBy is not null).Select(r => r.Operation.DecidedBy!.Value).Distinct().ToList();
        var names = deciders.Count == 0 ? new Dictionary<Guid, string>() : await users.DisplayNamesAsync(deciders, cancellationToken);
        var remaining = new Dictionary<string, (int? Count, decimal? Amount)>(StringComparer.Ordinal);
        foreach (var client in rows.Select(r => r.Operation.ClientId).Distinct(StringComparer.Ordinal))
        {
            remaining[client] = await RemainingAsync(client, cancellationToken);
        }

        return rows.Select(r =>
        {
            var o = r.Operation;
            var left = remaining[o.ClientId];
            return new PartnerPendingOperationRow(o.Id, o.AppId, o.ClientId, o.AppName, o.ReceivableId, r.Number, o.ExternalId, o.Kind, PartnerOperationTexts.Kind(o.Kind),
                o.Amount, o.Reason, PartnerLimitRules.ReasonText(o.Reason), o.Status, PartnerOperationTexts.Status(o.Status), o.RequestedAt, o.DecidedAt,
                o.DecidedBy is { } by && names.TryGetValue(by, out var name) ? name : null, o.DecisionText, o.RejectCode, o.Note, o.NotExecutedCode, left.Count, left.Amount);
        }).ToList();
    }

    private async Task<(int? Count, decimal? Amount)> RemainingAsync(string clientId, CancellationToken ct)
    {
        var settings = await db.PartnerAccountSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == clientId, ct);
        if (settings is not { LimitEnabled: true, LimitDailyCount: { } count, LimitDailyAmount: { } amount })
        {
            return (null, null);
        }

        var usage = await limits.UsageAsync(clientId, BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock), ct);
        return (Math.Max(0, count - usage.Count), Math.Max(0m, amount - usage.Amount));
    }

    /// <summary>
    /// Aprova e executa (CA 8, 24 e 25). <c>approved</c>: executou; <c>not_executed</c>: uma regra não vale mais (o motivo vai em <see cref="Error"/> da visão);
    /// 409 se outra pessoa decidiu antes; 403 pela segregação (D13) ou sem <c>finance.edit</c>/<c>finance.create</c>.
    /// </summary>
    public async Task<Result<PartnerPendingBatchItem>> ApproveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId ?? Guid.Empty;
        var snapshot = await db.PartnerPendingOperations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (snapshot is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Operação não encontrada.");
        }

        if (await DeciderErrorAsync(snapshot, userId, cancellationToken) is { } denied)
        {
            return denied;
        }

        // CA 24: quem aprova também executa: finance.edit, e finance.create quando a operação cria o título (antes de a concessão do aplicativo entrar no request).
        if (!await permissions.HasPermissionAsync("finance", StandardActions.Edit, cancellationToken)
            || (snapshot.CreatesTitle && !await permissions.HasPermissionAsync("finance", StandardActions.Create, cancellationToken)))
        {
            return Error.Forbidden(Error.Codes.Forbidden,
                snapshot.CreatesTitle
                    ? "Para aprovar esta operação você precisa também de finance.edit e finance.create (ela cria o título)."
                    : "Para aprovar esta operação você precisa também de finance.edit.");
        }

        var approverName = await users.DisplayNameAsync(userId, cancellationToken) ?? "usuário";
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var operation = await ClaimAsync(id, cancellationToken);
        if (operation is null)
        {
            return Error.Conflict(DecidedCode, DecidedMessage);
        }

        operation.Status = PartnerOperationStatuses.Approved;
        operation.DecidedAt = now;
        operation.DecidedBy = userId;
        operation.DecisionText = $"Aplicativo {operation.AppName}, aprovado por {approverName}";
        if (!await SaveClaimAsync(cancellationToken))
        {
            return Error.Conflict(DecidedCode, DecidedMessage);
        }

        // CA 24: a execução confere de novo o aplicativo, o escopo e o módulo, com a concessão atual (nunca a da hora do pedido).
        var failure = await GrantErrorAsync(operation, cancellationToken);
        if (failure is null)
        {
            await transaction.CreateSavepointAsync("partner_operation", cancellationToken);
            failure = await ExecuteAsync(operation, cancellationToken);
            if (failure is not null)
            {
                await transaction.RollbackToSavepointAsync("partner_operation", cancellationToken);
            }
        }

        app.Current = null;
        var result = PartnerOperationStatuses.Approved;
        if (failure is not null)
        {
            db.ChangeTracker.Clear();
            var tracked = await db.PartnerPendingOperations.FirstAsync(o => o.Id == id, cancellationToken);
            tracked.Status = PartnerOperationStatuses.NotExecuted;
            tracked.NotExecutedCode = failure.Code.Length <= 60 ? failure.Code : failure.Code[..60];
            var note = $"Não executada: {failure.Message}";
            tracked.Note = note.Length <= PartnerPendingOperation.MaxNoteLength ? note : note[..PartnerPendingOperation.MaxNoteLength];
            events.Publish(new PartnerOperationDecided(PartnerOperationNoticeTypes.NotExecuted, tracked.AppId, tracked.Id, tracked.ExternalId, tracked.Status,
                tracked.NotExecutedCode, now));
            await db.SaveChangesAsync(cancellationToken);
            result = PartnerOperationStatuses.NotExecuted;
        }

        await transaction.CommitAsync(cancellationToken);
        if (failure is not null)
        {
            await ResumeCollectionAsync(snapshot.PartnerReceivableId, cancellationToken);
        }

        return new PartnerPendingBatchItem(id, result, failure?.Message);
    }

    /// <summary>Aprova várias (CA 8): cada uma na própria transação; a falha de uma não desfaz as outras.</summary>
    public async Task<Result<IReadOnlyList<PartnerPendingBatchItem>>> ApproveBatchAsync(PartnerPendingBatchBody body, CancellationToken cancellationToken = default)
    {
        var ids = body?.Ids?.Distinct().ToList() ?? [];
        if (ids.Count == 0 || ids.Count > MaxBatch)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {MaxBatch} operações.",
                new Dictionary<string, string[]> { ["ids"] = [$"Escolha de 1 a {MaxBatch} operações."] });
        }

        var items = new List<PartnerPendingBatchItem>(ids.Count);
        foreach (var id in ids)
        {
            var one = await ApproveAsync(id, cancellationToken);
            items.Add(one.IsSuccess ? one.Value : new PartnerPendingBatchItem(id, one.Error!.Code, one.Error.Message));
            db.ChangeTracker.Clear();
        }

        return items;
    }

    /// <summary>Recusa (CA 8 e 9): código para o parceiro, texto interno obrigatório; o título não muda e a régua volta (P1).</summary>
    public async Task<Result<PartnerPendingBatchItem>> RejectAsync(Guid id, PartnerPendingRejectBody body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (body.Code is null || !RejectCodes.Contains(body.Code))
        {
            errors["code"] = ["Escolha o motivo da recusa: não reconhecida, duplicada, valor errado ou outro."];
        }

        var note = body.Note?.Trim();
        if (string.IsNullOrEmpty(note))
        {
            errors["note"] = ["Escreva o motivo da recusa (fica só no ERP)."];
        }
        else if (note.Length > PartnerPendingOperation.MaxNoteLength)
        {
            errors["note"] = [$"O motivo tem no máximo {PartnerPendingOperation.MaxNoteLength} caracteres."];
        }

        if (errors.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira o motivo da recusa.", errors);
        }

        var userId = currentUser.UserId ?? Guid.Empty;
        var snapshot = await db.PartnerPendingOperations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (snapshot is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Operação não encontrada.");
        }

        if (await DeciderErrorAsync(snapshot, userId, cancellationToken) is { } denied)
        {
            return denied;
        }

        var name = await users.DisplayNameAsync(userId, cancellationToken) ?? "usuário";
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var operation = await ClaimAsync(id, cancellationToken);
        if (operation is null)
        {
            return Error.Conflict(DecidedCode, DecidedMessage);
        }

        operation.Status = PartnerOperationStatuses.Rejected;
        operation.DecidedAt = now;
        operation.DecidedBy = userId;
        operation.DecisionText = $"Aplicativo {operation.AppName}, recusado por {name}";
        operation.RejectCode = body.Code;
        operation.Note = note;
        events.Publish(new PartnerOperationDecided(PartnerOperationNoticeTypes.Rejected, operation.AppId, operation.Id, operation.ExternalId, operation.Status, body.Code, now));
        if (!await SaveClaimAsync(cancellationToken))
        {
            return Error.Conflict(DecidedCode, DecidedMessage);
        }

        await transaction.CommitAsync(cancellationToken);
        await ResumeCollectionAsync(operation.PartnerReceivableId, cancellationToken);
        return new PartnerPendingBatchItem(id, PartnerOperationStatuses.Rejected, null);
    }

    /// <summary>D13: quem alterou o limite deste aplicativo nas últimas 24 h não decide as operações dele (403).</summary>
    private async Task<Error?> DeciderErrorAsync(PartnerPendingOperation operation, Guid userId, CancellationToken ct)
    {
        if (operation.Status != PartnerOperationStatuses.Pending)
        {
            return Error.Conflict(DecidedCode, DecidedMessage);
        }

        var since = clock.GetUtcNow().AddHours(-24);
        return await db.PartnerLimitChanges.AsNoTracking().AnyAsync(c => c.ClientId == operation.ClientId && c.ChangedBy == userId && c.ChangedAt >= since, ct)
            ? Error.Forbidden(Error.Codes.Forbidden, SegregationMessage)
            : null;
    }

    /// <summary>A operação ainda aguardando, rastreada (a decisão grava com o <c>xmin</c> lido: a concorrente perde com 409).</summary>
    private Task<PartnerPendingOperation?> ClaimAsync(Guid id, CancellationToken ct) =>
        db.PartnerPendingOperations.FirstOrDefaultAsync(o => o.Id == id && o.Status == PartnerOperationStatuses.Pending, ct);

    private async Task<bool> SaveClaimAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>CA 24: aplicativo ainda conhecido, disponível no tenant, com o módulo liberado e a conexão com o escopo; monta a concessão atual no request.</summary>
    private async Task<Error?> GrantErrorAsync(PartnerPendingOperation operation, CancellationToken ct)
    {
        var resolved = tenant.Resolved;
        if (apps.Find(operation.ClientId) is not { } definition || !PartnerAppRules.IsAvailable(definition, resolved))
        {
            return Error.Conflict(AppUnavailableCode, "O aplicativo está suspenso ou não está mais liberado nesta empresa.");
        }

        if (resolved is null || !resolved.IsReleased("finance") || !resolved.IsReleased(BemAqui.BuildingBlocks.Modules.ModuleCatalog.PartnerAppsCode)
            || (!string.IsNullOrEmpty(definition.RequiredModule) && !resolved.IsReleased(definition.RequiredModule)))
        {
            return Error.Conflict(AppUnavailableCode, "O módulo do aplicativo ou o Financeiro não está liberado nesta versão do sistema.");
        }

        foreach (var scope in operation.CreatesTitle ? new[] { "finance.edit", "finance.create" } : ["finance.edit"])
        {
            if (await access.DenyReasonAsync(operation.ConnectionId, scope, ct) is { } reason)
            {
                return Error.Conflict(AppUnavailableCode, $"O aplicativo não pode mais fazer esta operação: {reason}.");
            }
        }

        var granted = await access.GrantedScopesAsync(operation.ConnectionId, ct);
        var scopes = granted.Where(s => definition.IsFirstParty || definition.AllowedScopes.Contains(s, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var grantorName = await users.DisplayNameAsync(operation.GrantorId, ct) ?? string.Empty;
        app.Current = new ConnectedAppGrant(operation.ConnectionId, operation.AppId, operation.ClientId, definition.Name, operation.GrantorId, grantorName, scopes,
            definition.RequiredModule, definition.IsFirstParty, definition.Contracts);
        return null;
    }

    /// <summary>A operação rodando pela mesma escrita da rota (CA 8), sem o teto (CA 14). Null se executou.</summary>
    private async Task<Error?> ExecuteAsync(PartnerPendingOperation operation, CancellationToken ct)
    {
        try
        {
            if (operation.Kind == PartnerOperationKinds.Cancel)
            {
                var cancel = JsonSerializer.Deserialize<PartnerReceivableCancelBody>(operation.Body, PartnerReceivableService.BodyJson)!;
                var cancelled = await receivables.CancelCoreAsync(operation.ExternalId, cancel, operation, ct);
                return cancelled.IsFailure ? cancelled.Error : null;
            }

            var body = JsonSerializer.Deserialize<PartnerReceivableBody>(operation.Body, PartnerReceivableService.BodyJson)!;
            var written = await receivables.UpsertCoreAsync(operation.ExternalId, body, operation, ct);
            return written.IsFailure ? written.Error : null;
        }
        catch (DbUpdateException)
        {
            return Error.Conflict("concurrency_conflict", "O título mudou durante a aprovação. A operação não foi executada.");
        }
    }

    /// <summary>P1: decidida a operação, a cobrança do título volta ao normal (o título criado em aberto pelo teto ganha o boleto agora).</summary>
    private async Task ResumeCollectionAsync(Guid partnerReceivableId, CancellationToken ct)
    {
        var partner = await db.PartnerReceivables.FirstOrDefaultAsync(p => p.Id == partnerReceivableId, ct);
        if (partner is null)
        {
            return;
        }

        try
        {
            await receivables.EnsureCollectionAsync(partner, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // O job da cobrança mexeu na ligação ao mesmo tempo; ele mesmo segue a cobrança.
        }
    }
}
