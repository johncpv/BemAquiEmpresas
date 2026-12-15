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

    /// <summary>Memoriais de cálculo (CFG-03a): cabeçalho, linhas e verificações.</summary>
    DbSet<Domain.Memorials.Configuration> Configurations { get; }

    DbSet<Domain.Memorials.ConfigurationLine> ConfigurationLines { get; }

    DbSet<Domain.Memorials.ConfigurationCheck> ConfigurationChecks { get; }

    /// <summary>Relatórios da conferência na troca de versão do motor (CFG-02c).</summary>
    DbSet<EngineCheck> EngineChecks { get; }

    DbSet<EngineCheckState> EngineCheckStates { get; }

    /// <summary>Para liberar em dois passos numa transação (a anterior sai de <c>Released</c> antes da nova entrar).</summary>
    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}
