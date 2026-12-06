using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.BuildingBlocks.Persistence;

/// <summary>
/// Travas de transação do PostgreSQL (<c>pg_advisory_xact_lock(hashtextextended(chave, 0))</c>) para várias chaves de uma vez, sempre na mesma ordem (ordinal), para
/// dois chamadores com chaves em comum não se travarem em ciclo. Precisa de transação aberta: a trava solta no fim dela.
/// </summary>
public static class AdvisoryLocks
{
    public static async Task LockAllAsync(DatabaseFacade database, IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(keys);
        var sorted = keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (sorted.Length == 0)
        {
            return;
        }

        if (database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A trava de transação precisa de uma transação aberta.");
        }

        // WITH ORDINALITY: a ordem das travas é a do vetor (ordinal), não a da colação do banco.
        await database.SqlQuery<int>(
                $"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended(t.k, 0)) FROM unnest({sorted}::text[]) WITH ORDINALITY AS t(k, n) ORDER BY t.n) AS l")
            .ToListAsync(cancellationToken);
    }
}
