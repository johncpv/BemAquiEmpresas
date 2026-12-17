using System.Text.Json;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Messaging;

/// <summary>
/// Processa um lote do outbox de um tenant. As mensagens do lote ficam bloqueadas com
/// FOR UPDATE SKIP LOCKED, então dois dispatchers nunca pegam a mesma. Cada handler roda em
/// escopo e transação próprios, junto com a inbox: a falha de um não desfaz o outro, e uma
/// reentrega não repete o efeito.
/// </summary>
public sealed partial class OutboxProcessor(
    BemAquiDbContext db,
    ITenantScopeFactory scopes,
    IntegrationEventRegistry registry,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    IAlertSink alerts,
    ILogger<OutboxProcessor> logger,
    OutboxDeliveryMetrics? deliveryMetrics = null)
{
    /// <summary>Processa até BatchSize mensagens; devolve quantas pegou.</summary>
    public async Task<int> ProcessBatchAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var settings = options.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var batchSize = settings.BatchSize;
        var batch = await db.OutboxMessages
            .FromSql($"SELECT * FROM shared.outbox_messages WHERE processed_at IS NULL AND dead_lettered_at IS NULL AND next_attempt_at <= {now} ORDER BY occurred_at, id LIMIT {batchSize} FOR UPDATE SKIP LOCKED")
            .ToListAsync(cancellationToken);

        foreach (var message in batch)
        {
            var error = await DeliverAsync(tenant, message, cancellationToken);
            if (error is null)
            {
                message.ProcessedAt = clock.GetUtcNow();
                if (deliveryMetrics is not null && registry.IsDeliveryMeasured(message.Type))
                {
                    deliveryMetrics.Record(message.Type, tenant.Key, message.ProcessedAt.Value - message.OccurredAt);
                }

                message.Error = null;
                continue;
            }

            message.Attempts++;
            message.Error = error;
            if (message.Attempts >= settings.MaxAttempts)
            {
                message.DeadLetteredAt = clock.GetUtcNow();
                LogDeadLettered(logger, message.Id, message.Type, tenant.Key, message.Attempts, error);
                await alerts.RaiseAsync(new Alert(AlertKinds.OutboxDeadLetter, tenant.Key, "Evento " + message.Type + " foi para dead-letter", error), cancellationToken);
                await ObserveDeadLetterAsync(tenant, message, cancellationToken);
            }
            else
            {
                message.NextAttemptAt = clock.GetUtcNow() + settings.BackoffFor(message.Attempts);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return batch.Count;
    }

    /// <summary>
    /// Mensagens vencidas ainda não entregues, inclusive as de um lote que outro processador pegou e ainda não confirmou (a contagem não trava nem
    /// pula linha travada). Zero quer dizer que o outbox do tenant está drenado até agora.
    /// </summary>
    public Task<int> DueCountAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        return db.OutboxMessages.AsNoTracking().CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= now, cancellationToken);
    }

    private async Task<string?> DeliverAsync(TenantInfo tenant, OutboxMessage message, CancellationToken cancellationToken)
    {
        if (!registry.TryGet(message.Type, out var registered))
        {
            return "Tipo de evento não registrado: " + message.Type;
        }

        object integrationEvent;
        try
        {
            integrationEvent = JsonSerializer.Deserialize(message.Payload, registered.EventType)
                ?? throw new JsonException("payload vazio");
        }
        catch (JsonException ex)
        {
            return "Payload inválido: " + ex.Message;
        }

        var errors = new List<string>();
        foreach (var handler in registered.Handlers)
        {
            try
            {
                await RunWithConcurrencyRetryAsync(tenant, message, handler, integrationEvent, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogHandlerFailed(logger, ex, handler.Name, message.Id, tenant.Key);
                errors.Add(handler.Name + ": " + ex.Message);
            }
        }

        return errors.Count == 0 ? null : string.Join(" | ", errors);
    }

    /// <summary>
    /// Conflito de concorrência otimista (<see cref="DbUpdateConcurrencyException"/>, ADR 0019) é transitório: outra transação mudou a
    /// linha entre a leitura e a gravação do handler (outro handler, outro processador ou um comando do usuário). O handler roda de novo
    /// na hora, em escopo e transação novos, e relê o estado; como é idempotente (inbox e regra), a nova leitura decide se ainda há o que
    /// fazer. Só depois de <see cref="OutboxOptions.ConcurrencyRetries"/> novas tentativas o erro conta como falha da mensagem (backoff).
    /// O deadlock (<c>40P01</c>) e a falha de serialização (<c>40001</c>) do PostgreSQL também são transitórios: o banco desfez a transação
    /// inteira do handler, que roda de novo do mesmo jeito. A retentativa é rede de segurança; a ordem de trava (ADR 0023 §3) é a correção.
    /// </summary>
    private async Task RunWithConcurrencyRetryAsync(TenantInfo tenant, OutboxMessage message, RegisteredHandler handler, object integrationEvent, CancellationToken cancellationToken)
    {
        var retries = Math.Max(0, options.Value.ConcurrencyRetries);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await RunHandlerAsync(tenant, message, handler, integrationEvent, cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < retries && IsTransient(ex))
            {
                LogConcurrencyRetry(logger, ex, handler.Name, message.Id, tenant.Key, attempt + 1);
            }
        }
    }

    /// <summary>Conflito otimista do EF ou deadlock/serialização do PostgreSQL, direto ou dentro da exceção do EF.</summary>
    internal static bool IsTransient(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbUpdateConcurrencyException
                || ex is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.DeadlockDetected or Npgsql.PostgresErrorCodes.SerializationFailure })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Avisa os módulos donos (COM-04b CA 5); a falha do aviso só vai para o log.</summary>
    private async Task ObserveDeadLetterAsync(TenantInfo tenant, OutboxMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await scopes.CreateScopeAsync(tenant, cancellationToken);
            var observers = scope.ServiceProvider.GetServices<IDeadLetterObserver>().ToList();
            if (observers.Count == 0)
            {
                return;
            }

            var dead = new DeadLetteredMessage(message.Id, message.Type, message.Payload, message.Error ?? string.Empty);
            foreach (var observer in observers)
            {
                await observer.OnDeadLetteredAsync(dead, cancellationToken);
            }

            await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogHandlerFailed(logger, ex, nameof(IDeadLetterObserver), message.Id, tenant.Key);
        }
    }

    private async Task RunHandlerAsync(TenantInfo tenant, OutboxMessage message, RegisteredHandler handler, object integrationEvent, CancellationToken cancellationToken)
    {
        var messageId = message.Id;
        using var tenantLog = Serilog.Context.LogContext.PushProperty("TenantId", tenant.Id);
        using var messageLog = Serilog.Context.LogContext.PushProperty("MessageId", messageId);
        using var handlerLog = Serilog.Context.LogContext.PushProperty("Handler", handler.Name);
        await using var scope = await scopes.CreateScopeAsync(tenant, cancellationToken);
        var handlerDb = scope.ServiceProvider.GetRequiredService<BemAquiDbContext>();

        // Sem usuário: a auditoria do efeito leva o evento e a mensagem (COM-04b CA 19).
        if (scope.ServiceProvider.GetService<AuditOrigin>() is { } origin)
        {
            origin.Label = "Evento " + message.Type[(message.Type.LastIndexOf('.') + 1)..] + " · mensagem " + messageId;
        }

        await using var transaction = await handlerDb.Database.BeginTransactionAsync(cancellationToken);

        var alreadyDelivered = await handlerDb.InboxMessages.AnyAsync(i => i.MessageId == messageId && i.Handler == handler.Name, cancellationToken);
        if (alreadyDelivered)
        {
            return;
        }

        await handler.Invoke(scope.ServiceProvider.GetRequiredService(handler.HandlerType), integrationEvent, cancellationToken);
        handlerDb.InboxMessages.Add(new InboxMessage { MessageId = messageId, Handler = handler.Name, ProcessedAt = clock.GetUtcNow() });
        await handlerDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handler {Handler} falhou para a mensagem {MessageId} do tenant {Tenant}.")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string handler, Guid messageId, string tenant);

    [LoggerMessage(Level = LogLevel.Information, Message = "Handler {Handler} teve conflito de concorrência na mensagem {MessageId} do tenant {Tenant}; relê e tenta de novo ({Retry}).")]
    private static partial void LogConcurrencyRetry(ILogger logger, Exception exception, string handler, Guid messageId, string tenant, int retry);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mensagem {MessageId} ({Type}) do tenant {Tenant} foi para dead-letter após {Attempts} tentativas: {Error}")]
    private static partial void LogDeadLettered(ILogger logger, Guid messageId, string type, string tenant, int attempts, string error);
}
