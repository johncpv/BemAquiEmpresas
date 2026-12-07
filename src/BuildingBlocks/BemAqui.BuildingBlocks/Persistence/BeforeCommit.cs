using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BemAqui.BuildingBlocks.Persistence;

/// <summary>
/// Trabalho que precisa rodar <b>dentro</b> da transação, logo antes do commit (MKT-00f): juntar o que mudou na transação inteira e publicar no
/// outbox uma vez só. Com transação aberta no DbContext do escopo, a ação roda no <c>COMMIT</c> dela e, se deixou mudança no contexto (o evento
/// no outbox), o interceptor grava antes de confirmar; no rollback, some. Sem transação, roda no início do próximo <c>SaveChanges</c> (que tem a
/// transação interna dele) e o que ela acrescentar sai nesse mesmo <c>SaveChanges</c>. A chave evita registrar a mesma ação duas vezes.
/// </summary>
public sealed class BeforeCommitActions
{
    private readonly List<Pending> _pending = [];

    private sealed record Pending(Guid? TransactionId, object Key, Func<CancellationToken, Task> Action, Action? Discarded);

    public int Count => _pending.Count;

    /// <summary>Registra a ação para a transação (nula: o próximo <c>SaveChanges</c> sem transação); a mesma chave na mesma transação entra uma vez.</summary>
    public bool TryAdd(Guid? transactionId, object key, Func<CancellationToken, Task> action, Action? discarded = null)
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
    public async Task RunAsync(Guid? transactionId, CancellationToken cancellationToken = default)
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
        foreach (var other in _pending.Where(p => p.TransactionId is { } id && id != transactionId).Select(p => p.TransactionId).Distinct().ToList())
        {
            Discard(other);
        }
    }

    /// <summary>Rollback ou falha: descarta as ações da transação e avisa quem as registrou.</summary>
    public void Discard(Guid? transactionId)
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

    /// <summary>Registra a ação para a transação corrente (uma vez por chave e transação).</summary>
    bool Register(object key, Func<CancellationToken, Task> action, Action? discarded = null);
}

public sealed class BeforeCommit(BeforeCommitActions queue, BemAquiDbContext db) : IBeforeCommit
{
    public Guid? CurrentTransactionId => db.Database.CurrentTransaction?.TransactionId;

    public bool Register(object key, Func<CancellationToken, Task> action, Action? discarded = null) => queue.TryAdd(CurrentTransactionId, key, action, discarded);
}

/// <summary>
/// Roda a <see cref="BeforeCommitActions"/> no <c>COMMIT</c> (e grava o que elas acrescentaram, ainda na transação) e no início do
/// <c>SaveChanges</c> sem transação; descarta no rollback. Sem ação registrada, não faz nada: o commit segue como antes.
/// </summary>
public sealed class BeforeCommitInterceptor(BeforeCommitActions queue) : SaveChangesInterceptor, IDbTransactionInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (queue.Count > 0 && NoTransaction(eventData))
        {
            queue.RunAsync(null).GetAwaiter().GetResult();
        }

        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (queue.Count > 0 && NoTransaction(eventData))
        {
            await queue.RunAsync(null, cancellationToken);
        }

        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (NoTransaction(eventData))
        {
            queue.Discard(null);
        }
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        SaveChangesFailed(eventData);
        return Task.CompletedTask;
    }

    public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (queue.Count > 0)
        {
            queue.DiscardOthers(eventData.TransactionId);
            queue.RunAsync(eventData.TransactionId).GetAwaiter().GetResult();
            if (eventData.Context is { } context && context.ChangeTracker.HasChanges())
            {
                context.SaveChanges();
            }
        }

        return result;
    }

    public async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (queue.Count > 0)
        {
            queue.DiscardOthers(eventData.TransactionId);
            await queue.RunAsync(eventData.TransactionId, cancellationToken);
            if (eventData.Context is { } context && context.ChangeTracker.HasChanges())
            {
                await context.SaveChangesAsync(cancellationToken);
            }
        }

        return result;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => queue.Discard(eventData?.TransactionId);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        queue.Discard(eventData?.TransactionId);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => queue.Discard(eventData?.TransactionId);

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        queue.Discard(eventData?.TransactionId);
        return Task.CompletedTask;
    }

    private static bool NoTransaction(DbContextEventData eventData) => eventData.Context?.Database.CurrentTransaction is null;
}
