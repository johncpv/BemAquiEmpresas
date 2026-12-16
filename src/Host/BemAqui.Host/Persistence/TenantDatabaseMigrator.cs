using System.Reflection;
using BemAqui.Platform.Application.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BemAqui.Host.Persistence;

/// <summary>Versão de schema que este build espera nos bancos de tenant: a última migration do TenantDbContext.</summary>
public static class TenantSchema
{
    public static string ExpectedVersion { get; } = typeof(TenantDbContext).Assembly.GetTypes()
        .Where(t => t.GetCustomAttribute<DbContextAttribute>()?.ContextType == typeof(TenantDbContext))
        .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
        .OfType<string>()
        .Order(StringComparer.Ordinal)
        .Last();
}

/// <summary>
/// Migra um banco de tenant com advisory lock na mesma conexão (dois migrators nunca migram o mesmo banco em
/// paralelo; FND-03a CA 11). Devolve a versão anterior e a nova.
/// </summary>
public sealed class TenantDatabaseMigrator : ITenantDatabaseMigrator
{
    // Chave fixa do lock de migração (64 bits), igual em todos os bancos de tenant.
    public const long LockKey = 0x42_65_6D_41_71_75_69_4D;

    /// <summary>Migrations aplicadas por contexto (um banco novo tem mais de 200).</summary>
    public const int BatchSize = 25;

    /// <summary>Teto de cada comando de migration (o padrão de 30 s derruba as que copiam ou reindexam tabelas grandes).</summary>
    public const int CommandTimeoutSeconds = 600;

    private static TenantDbContext NewContext(string connectionString) => new(new DbContextOptionsBuilder<TenantDbContext>()
        .UseNpgsql(connectionString, o => o.CommandTimeout(CommandTimeoutSeconds))
        .UseSnakeCaseNamingConvention()
        .Options);

    /// <summary>
    /// Banco novo com 200+ migrations num só contexto acumula modelo, SQL gerado e rastreamento e estourava o limite de memória do contêiner do migrator
    /// (o kernel mata o processo sem mensagem). Por isso a aplicação vai em lotes, cada um com um contexto novo; o lock fica na conexão do primeiro.
    /// </summary>
    public async Task<(string? From, string? To)> MigrateAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var db = NewContext(connectionString);

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock({0})", [LockKey], cancellationToken);
            var from = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).LastOrDefault();
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            foreach (var batch in pending.Chunk(BatchSize))
            {
                await using var step = NewContext(connectionString);
                await step.GetService<IMigrator>().MigrateAsync(batch[^1], cancellationToken);
            }

            var to = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).LastOrDefault();
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock({0})", [LockKey], cancellationToken);
            return (from, to);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}

/// <summary>A versão esperada para quem está fora do middleware de tenant por host (webhooks, FND-16).</summary>
public sealed class TenantSchemaVersion : BemAqui.BuildingBlocks.Webhooks.ITenantSchemaVersion
{
    public string Expected => TenantSchema.ExpectedVersion;
}
