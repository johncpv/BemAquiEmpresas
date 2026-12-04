using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace BemAqui.Marketplaces.Application;

/// <summary>Dados do módulo Marketplaces (ADR 0006): os casos de uso só enxergam estas tabelas (schema <c>marketplaces</c>).</summary>
public interface IMarketplacesDb
{
    DbSet<ChannelAccount> ChannelAccounts { get; }

    /// <summary>Cursor de varredura por conta e tipo, fora da linha auditada da conta (A-10).</summary>
    DbSet<SyncCursor> SyncCursors { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}
