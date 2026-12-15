using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>Detalhe de um pedido de chamada, para a Saúde da integração (MKT-00d2). Só ids, tipo, situação e a mensagem segura.</summary>
public sealed record SyncRequestDetail(
    Guid Id, Guid AccountId, string Kind, string Key, string Status, string Origin, int Priority, int Attempts, DateTimeOffset NotBefore, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

/// <summary>Tipos de pedido que o núcleo aceita: a varredura e o tipo de cada executor registrado (CA 2: tipo desconhecido é recusado).</summary>
public sealed class SyncKindCatalog(IEnumerable<ISyncExecutor> executors)
{
    private readonly Dictionary<string, ISyncExecutor> _executors = executors.ToDictionary(e => e.Kind, StringComparer.Ordinal);

    public IReadOnlyCollection<string> ExecutorKinds => _executors.Keys;

    public ISyncExecutor? Executor(string kind) => _executors.GetValueOrDefault(kind);

    public bool IsKnown(string kind) => kind == SyncKinds.Sweep || _executors.ContainsKey(kind);

    public IReadOnlyCollection<string> PayloadKeys(string kind) => kind == SyncKinds.Sweep ? SyncKinds.PayloadKeys : _executors[kind].PayloadKeys;

    public SyncPriority PriorityOf(string kind) => kind == SyncKinds.Sweep ? SyncPriority.Sweep : _executors[kind].Priority;

    /// <summary>Lista fechada de assuntos que o tipo aceita ao virar varredura (a varredura em si aceita os assuntos de qualquer executor).</summary>
    public IReadOnlyCollection<string> SubjectsOf(string kind) => kind == SyncKinds.Sweep ? _executors.Values.SelectMany(e => e.Subjects).Distinct().ToList() : _executors[kind].Subjects;
}

/// <summary>
/// Enfileirar, reenviar e consultar pedidos de chamada (MKT-00d1 CA 4, 6, 15 e 20). A junção é o <c>ON CONFLICT DO NOTHING</c> do índice único parcial: dez pedidos
/// iguais viram uma linha. Com o teto de pendentes nascidos de aviso atingido, o aviso seguinte não é descartado: a fila garante <b>um</b> pedido de varredura do
/// assunto. Reenviar e o detalhe só enxergam pedidos do banco do tenant (outro tenant ou outra conta inexistente: 404, IDOR).
/// </summary>
public sealed class SyncQueueService(
    IMarketplacesDb db, SyncKindCatalog kinds, ConnectorResolver connectors, IChannelHealth health, IChannelQueueDispatcher dispatcher, ChannelBudget budget, IAuditWriter audit,
    TenantContextHolder tenant, IOptions<ChannelQueueOptions> options, TimeProvider clock) : ISyncQueue
{
    public async Task<Result<SyncEnqueueOutcome>> EnqueueAsync(SyncEnqueueRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!kinds.IsKnown(request.Kind))
        {
            return Error.Validation(Error.Codes.Validation, "Tipo de pedido desconhecido.");
        }

        if (!SyncKinds.IsKey(request.Key))
        {
            return Error.Validation(Error.Codes.Validation, "Chave de pedido inválida.");
        }

        var channel = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == request.AccountId && a.Status != ChannelAccountStatus.Disconnected).Select(a => a.Channel).FirstOrDefaultAsync(cancellationToken);
        if (channel is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        var payload = SyncPayload.Validate(request.Payload, kinds.PayloadKeys(request.Kind));
        if (payload.IsFailure)
        {
            return payload.Error!;
        }

        if (request.Origin == SyncRequestOrigin.Webhook && request.Kind != SyncKinds.Sweep)
        {
            var pending = await db.SyncRequests.CountAsync(
                r => r.AccountId == request.AccountId && r.Origin == SyncRequestOrigin.Webhook && r.Status == SyncRequestStatus.Pending && r.Kind != SyncKinds.Sweep, cancellationToken);
            if (pending >= options.Value.NoticePendingCeiling)
            {
                return await SweepInsteadAsync(request, now, cancellationToken);
            }
        }

        // Teto geral de pendentes da conta, de qualquer origem (a varredura fica de fora: o número dela é limitado pela lista fechada de assuntos).
        if (request.Kind != SyncKinds.Sweep
            && await db.SyncRequests.CountAsync(r => r.AccountId == request.AccountId && r.Status == SyncRequestStatus.Pending, cancellationToken) >= options.Value.PendingCeilingPerAccount)
        {
            return Error.TooManyRequests(
                "marketplaces.queue_full", "A fila de chamadas desta conta está cheia. Aguarde as chamadas pendentes terminarem e tente de novo.");
        }

        var inserted = await InsertAsync(request.AccountId, request.Kind, request.Key, payload.Value, request.Priority ?? kinds.PriorityOf(request.Kind), request.Origin, request.NotBefore ?? now, now, cancellationToken);
        return inserted ? SyncEnqueueOutcome.Created : SyncEnqueueOutcome.Merged;
    }

    private async Task<Result<SyncEnqueueOutcome>> SweepInsteadAsync(SyncEnqueueRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var subject = request.Subject ?? request.Kind;
        if (!SyncKinds.IsKey(subject) || !kinds.SubjectsOf(request.Kind).Contains(subject, StringComparer.Ordinal))
        {
            return Error.Validation(Error.Codes.Validation, "Assunto do aviso inválido.");
        }

        if (kinds.Executor(request.Kind)?.Overflow is { } overflow && kinds.Executor(overflow.Kind) is { } sweeper)
        {
            // O tipo tem varredura própria (MKT-00j1: pedidos): ela confere tudo de uma vez, nunca descarta (S-2).
            var own = SyncPayload.Validate(new Dictionary<string, string>(), sweeper.PayloadKeys);
            await InsertAsync(request.AccountId, overflow.Kind, overflow.Key, own.Value, sweeper.Priority, SyncRequestOrigin.System, now, now, cancellationToken);
        }
        else
        {
            var payload = SyncPayload.Validate(new Dictionary<string, string> { ["subject"] = subject }, SyncKinds.PayloadKeys);
            await InsertAsync(request.AccountId, SyncKinds.Sweep, subject, payload.Value, SyncPriority.Sweep, SyncRequestOrigin.System, now, now, cancellationToken);
        }

        await health.RecordAsync(request.AccountId, HealthKinds.TooManyNotices, subject, HealthSeverity.Warning, "Muitos avisos do canal: conferindo tudo de uma vez.", cancellationToken);
        return SyncEnqueueOutcome.SweepInstead;
    }

    private async Task<bool> InsertAsync(
        Guid accountId, string kind, string key, string payload, SyncPriority priority, SyncRequestOrigin origin, DateTimeOffset notBefore, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var originText = origin.ToString();
        var level = (short)priority;
        var rows = await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO marketplaces.sync_requests (id, account_id, kind, ""key"", payload, priority, origin, status, not_before, attempts, created_at, updated_at)
               VALUES ({id}, {accountId}, {kind}, {key}, {payload}, {level}, {originText}, 'Pending', {notBefore}, 0, {now}, {now})
               ON CONFLICT (account_id, kind, ""key"") WHERE status = 'Pending' DO NOTHING", cancellationToken);
        return rows == 1;
    }

    public async Task<Result<SyncRequestDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var request = await db.SyncRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        return request is null ? NotFound() : ToDetail(request);
    }

    /// <summary>"Reenviar" (CA 20): só <c>Failed</c> ou <c>DeadLettered</c>, com as tentativas zeradas; auditado; com o módulo do canal desligado, 403.</summary>
    public async Task<Result<SyncRequestDetail>> ResendAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var request = await db.SyncRequests.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (request is null)
        {
            return NotFound();
        }

        var channel = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == request.AccountId).Select(a => a.Channel).FirstAsync(cancellationToken);
        if (!connectors.IsChannelReleased(channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        var previous = request.Status.ToString();
        var resent = request.Resend(clock.GetUtcNow());
        if (resent.IsFailure)
        {
            return resent.Error!;
        }

        await audit.RecordEventAsync(nameof(SyncRequest), request.Id.ToString(), "Resent", new Dictionary<string, object?> { ["kind"] = request.Kind, ["accountId"] = request.AccountId, ["from"] = previous }, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, SyncRequest.PendingIndex))
        {
            db.Entry(request).State = EntityState.Detached;
            return Error.Conflict(Error.Codes.Conflict, "Já existe um pedido igual esperando a vez.");
        }

        await DispatchAsync(request.AccountId, cancellationToken);
        return ToDetail(request);
    }

    /// <summary>"Tentar agora": o que esperava uma nova tentativa passa a valer já; a pausa e o orçamento continuam mandando. Devolve quantos pedidos foram adiantados.</summary>
    public async Task<Result<int>> RunNowAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var channel = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Channel).FirstOrDefaultAsync(cancellationToken);
        if (channel is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (!connectors.IsChannelReleased(channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        var now = clock.GetUtcNow();
        var moved = await db.SyncRequests.Where(r => r.AccountId == accountId && r.Status == SyncRequestStatus.Pending && r.NotBefore > now)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.NotBefore, now), cancellationToken);
        await audit.RecordEventAsync(nameof(ChannelAccount), accountId.ToString(), "RunNow", new Dictionary<string, object?> { ["affected"] = moved }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await DispatchAsync(accountId, cancellationToken);
        return moved;
    }

    /// <summary>
    /// Acorda a conta, mas só enfileira o job se a reserva dele (um por conta) for conseguida: com um job já esperando ou rodando, ele mesmo pega o pedido novo. Reenviar
    /// ou "Tentar agora" em laço não abre execuções paralelas da mesma conta (e não reserva cota do aplicativo em duplicidade).
    /// </summary>
    private async Task DispatchAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (tenant.Tenant is not { } info)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var until = now + ChannelQueueJob.QueueLease(options.Value);
        if (await budget.TryReserveJobAsync(accountId, SyncPolicy.WindowOf(now), now, until, cancellationToken))
        {
            dispatcher.Dispatch(info.Id, accountId, until);
        }
    }

    private static SyncRequestDetail ToDetail(SyncRequest r) =>
        new(r.Id, r.AccountId, r.Kind, r.Key, r.Status.ToString(), r.Origin.ToString(), (int)r.Priority, r.Attempts, r.NotBefore, r.LastError, r.CreatedAt, r.UpdatedAt, r.CompletedAt);

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.");
}
