using BemAqui.Configurator.Domain.Registry;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Configurator.Application;

/// <summary>Dados do módulo Configurator (ADR 0006): os casos de uso só enxergam estas tabelas.</summary>
public interface IConfiguratorDb
{
    DbSet<ProductConfigurator> Configurators { get; }

    DbSet<ConfiguratorRevision> ConfiguratorRevisions { get; }

    DbSet<ConfiguratorTable> ConfiguratorTables { get; }

    /// <summary>Para liberar em dois passos numa transação (a anterior sai de <c>Released</c> antes da nova entrar).</summary>
    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}
