using System.Data.Common;
using BemAqui.BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BemAqui.BuildingBlocks.Persistence;

/// <summary>
/// Trabalho que precisa rodar <b>dentro</b> da transação, logo antes do commit (MKT-00f): juntar o que mudou na transação inteira e publicar no
/// outbox uma vez só. Só existe com transação explícita aberta no DbContext do escopo: a ação roda no <c>COMMIT</c> dela e o interceptor grava,
/// ainda na transação, <b>só</b> as mensagens de outbox que ela acrescentou; no rollback, some. A chave evita registrar a mesma ação duas vezes.
/// </summary>
public sealed class BeforeCommitActions
{
    private readonly List<Pending> _pending = [];

    private sealed record Pending(Guid TransactionId, object Key, Func<CancellationToken, Task> Action, Action? Discarded);

    public int Count => _pending.Count;

    /// <summary>Há ação registrada para a transação?</summary>
    public bool HasPending(Guid transactionId) => _pending.Exists(p => p.TransactionId == transactionId);

    /// <summary>Registra a ação para a transação; a mesma chave na mesma transação entra uma vez.</summary>
    public bool TryAdd(Guid transactionId, object key, Func<CancellationToken, Task> action, Action? discarded = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(action);
        if (_pending.Exists(p => p.TransactionId == transactionId && Equals(p.Key, key)))
        {
            return false;
        }

        _pending.Add(new Pending(transactionId, key, action, discarded));
        return true;
    }

    /// <summary>Roda as ações da transação (na ordem em que entraram) e as tira da fila. Ação que registra outra na mesma transação roda também.</summary>
    public async Task RunAsync(Guid transactionId, CancellationToken cancellationToken = default)
    {
        while (_pending.Find(p => p.TransactionId == transactionId) is { } next)
        {
            _pending.Remove(next);
            await next.Action(cancellationToken);
        }
    }

    /// <summary>
    /// Commit de <paramref name="transactionId"/>: as ações de outras transações do escopo (descartadas sem commit nem rollback explícito) já não têm
    /// para onde ir e saem da fila.
    /// </summary>
    public void DiscardOthers(Guid transactionId)
    {
        foreach (var other in _pending.Where(p => p.TransactionId != transactionId).Select(p => p.TransactionId).Distinct().ToList())
        {
            Discard(other);
        }
    }

    /// <summary>Rollback ou falha: descarta as ações da transação e avisa quem as registrou.</summary>
    public void Discard(Guid transactionId)
    {
        var gone = _pending.Where(p => p.TransactionId == transactionId).ToList();
        _pending.RemoveAll(p => p.TransactionId == transactionId);
        foreach (var pending in gone)
        {
            pending.Discarded?.Invoke();
        }
    }
}

/// <summary>Dá acesso à fila para quem não conhece o DbContext: registra na transação corrente do contexto do escopo.</summary>
public interface IBeforeCommit
{
    /// <summary>A transação corrente do contexto do escopo (nula: sem transação explícita).</summary>
    Guid? CurrentTransactionId { get; }

    /// <summary>Registra a ação para a transação corrente (uma vez por chave e transação). Sem transação aberta, lança: o chamador é dono dela.</summary>
    bool Register(object key, Func<CancellationToken, Task> action, Action? discarded = null);
}

public sealed class BeforeCommit(BeforeCommitActions queue, BemAquiDbContext db) : IBeforeCommit
{
    public Guid? CurrentTransactionId => db.Database.CurrentTransaction?.TransactionId;

    public bool Register(object key, Func<CancellationToken, Task> action, Action? discarded = null) =>
        queue.TryAdd(
            CurrentTransactionId ?? throw new InvalidOperationException("IBeforeCommit exige transação aberta: o chamador é dono da transação (ADR 0023 §3)."),
            key, action, discarded);
}

/// <summary>
/// Roda a <see cref="BeforeCommitActions"/> no <c>COMMIT</c> e grava, ainda na transação, só as mensagens de outbox que as ações acrescentaram;
/// descarta no rollback. Sem ação registrada para a transação, não faz nada: o commit segue como antes. Com ação registrada, o contexto precisa
/// chegar ao commit sem mudança pendente (o gancho nunca grava o que o chamador não salvou) e as ações só podem acrescentar mensagens de outbox.
/// </summary>
public sealed class BeforeCommitInterceptor(BeforeCommitActions queue) : DbTransactionInterceptor
{
    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (queue.Count > 0)
        {
            queue.DiscardOthers(eventData.TransactionId);
            if (queue.HasPending(eventData.TransactionId))
            {
                EnsureNoPendingChanges(eventData.Context);
                queue.RunAsync(eventData.TransactionId).GetAwaiter().GetResult();
                if (OnlyOutboxAdded(eventData.Context))
                {
                    eventData.Context!.SaveChanges();
                }
            }
        }

        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (queue.Count > 0)
        {
            queue.DiscardOthers(eventData.TransactionId);
            if (queue.HasPending(eventData.TransactionId))
            {
                EnsureNoPendingChanges(eventData.Context);
                await queue.RunAsync(eventData.TransactionId, cancellationToken);
                if (OnlyOutboxAdded(eventData.Context))
                {
                    await eventData.Context!.SaveChangesAsync(cancellationToken);
                }
            }
        }

        return result;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => queue.Discard(eventData.TransactionId);

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        queue.Discard(eventData.TransactionId);
        return Task.CompletedTask;
    }

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => queue.Discard(eventData.TransactionId);

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        queue.Discard(eventData.TransactionId);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Antes das ações: o contexto não pode ter mudança pendente. Gravar no commit o que o chamador não salvou mudaria o comportamento do commit
    /// (antes, era descartado em silêncio); por isso o gancho recusa em vez de gravar.
    /// </summary>
    public static void EnsureNoPendingChanges(DbContext? context)
    {
        if (context is not null && context.ChangeTracker.HasChanges())
        {
            var types = string.Join(", ", Changed(context).Select(e => e.Metadata.ClrType.Name).Distinct().Order());
            throw new InvalidOperationException(
                $"Há mudanças não salvas antes do commit ({types}): chame SaveChanges antes de confirmar a transação; o gancho de antes do commit não as grava.");
        }
    }

    /// <summary>
    /// Depois das ações: só mensagens de outbox novas podem estar pendentes (devolve se há alguma a gravar). Qualquer outra entidade mudada pelas
    /// ações faz lançar, para que nada além do outbox seja gravado pelo gancho.
    /// </summary>
    public static bool OnlyOutboxAdded(DbContext? context)
    {
        if (context is null || !context.ChangeTracker.HasChanges())
        {
            return false;
        }

        var others = Changed(context).Where(e => !(e.Entity is OutboxMessage && e.State == EntityState.Added)).ToList();
        if (others.Count > 0)
        {
            var types = string.Join(", ", others.Select(e => e.Metadata.ClrType.Name).Distinct().Order());
            throw new InvalidOperationException($"A ação de antes do commit só pode acrescentar mensagens de outbox; mudou também: {types}.");
        }

        return true;
    }

    private static IEnumerable<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry> Changed(DbContext context) =>
        context.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
}
