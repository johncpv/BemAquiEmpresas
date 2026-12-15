using System.Text.RegularExpressions;
using BemAqui.Platform.Application.Demo;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BemAqui.Platform.Infrastructure.Demo;

/// <summary>
/// Cópia de banco com o role <c>bemaqui_demo_admin</c> (<c>ConnectionStrings:DemoAdmin</c>, B1 da revisão do #484): CREATEDB, sem CREATEROLE nem SUPERUSER,
/// membro só dos roles das demonstrações (concedidos no provisionamento de cada uma). Nunca o <c>bemaqui_provisioner</c>, que é membro dos roles de todos os
/// tenants. Identificadores validados: só bancos <c>tenant_demo_*</c>, <c>tenant_lab_*</c> e <c>tenant_modelo_*</c> (e as cópias <c>_novo</c>,
/// <c>_velho</c> e <c>_antes</c>), nunca outro: falha fechada.
/// </summary>
public sealed partial class PostgresDemoDatabaseAdmin(IConfiguration configuration) : IDemoDatabaseAdmin
{
    public const string ConnectionName = "DemoAdmin";
    public const string KeptSuffix = "_antes";
    public const string NewSuffix = "_novo";
    public const string OldSuffix = "_velho";

    /// <summary>Tentativas de renomear quando alguma conexão volta entre o encerramento e o RENAME.</summary>
    private const int RenameAttempts = 5;

    [GeneratedRegex("^tenant_(demo|lab|modelo)_[a-z][a-z0-9]{1,23}(_antes|_novo|_velho)?$")]
    private static partial Regex DemoDatabaseName();

    [GeneratedRegex("^tenant_(demo|lab|modelo)_[a-z][a-z0-9]{1,23}$")]
    private static partial Regex DemoRoleName();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration.GetConnectionString(ConnectionName));

    internal static string ConnectionOf(IConfiguration configuration) =>
        configuration.GetConnectionString(ConnectionName) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("ConnectionStrings:DemoAdmin não configurada (role bemaqui_demo_admin): a demonstração não roda sem ela.");

    public async Task CloneAsync(DemoDatabase template, DemoDatabase target, bool keepPrevious, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(target);
        CheckRole(template.Owner, target.Owner);
        CheckRole(template.Name, target.Name); // origem e destino sem sufixo
        if (template.Name == target.Name)
        {
            throw new InvalidOperationException("O banco de origem e o de destino são o mesmo.");
        }

        var fresh = target.Name + NewSuffix;
        var previous = target.Name + (keepPrevious ? KeptSuffix : OldSuffix);
        CheckDatabase(fresh, previous);

        // 1. A cópia nasce ao lado (M2): até a troca de nomes, o alvo continua como estava.
        await using (var connection = await OpenAsync(null, cancellationToken))
        {
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {fresh} WITH (FORCE)", cancellationToken);
            // TEMPLATE exige o modelo sem conexão: derruba as que houver (o modelo não tem host; só o motor conecta nele).
            await TerminateAsync(connection, template.Name, cancellationToken);
            await ExecuteAsync(connection, $"CREATE DATABASE {fresh} OWNER {target.Owner} TEMPLATE {template.Name}", cancellationToken);
            await ExecuteAsync(connection, $"REVOKE CONNECT, TEMPORARY ON DATABASE {fresh} FROM PUBLIC", cancellationToken);
            await ExecuteAsync(connection, $"GRANT CONNECT ON DATABASE {fresh} TO {target.Owner}", cancellationToken);
        }

        // 2. Posse (B2): numa transação só, dentro da cópia. REASSIGN passa os objetos copiados para o dono do alvo e também leva o banco do modelo (objeto
        // compartilhado), que volta ao dono dele na mesma transação. DROP OWNED tira o que sobrou de privilégio do role do modelo na cópia, para o modelo
        // poder ser refeito sem dependência pendurada.
        if (template.Owner != target.Owner)
        {
            await using var inside = await OpenAsync(fresh, cancellationToken);
            await using var transaction = await inside.BeginTransactionAsync(cancellationToken);
            // Os schemas primeiro: mudar o dono de uma tabela exige que o novo dono tenha CREATE no schema dela, e o REASSIGN não garante a ordem (o
            // schema audit falhava com 42501). Nomes de role já validados pelo CheckRole.
            await ExecuteAsync(inside, $"""
                DO $$ DECLARE s text; BEGIN
                  FOR s IN SELECT nspname FROM pg_namespace WHERE nspowner = '{template.Owner}'::regrole LOOP
                    EXECUTE format('ALTER SCHEMA %I OWNER TO %I', s, '{target.Owner}');
                  END LOOP;
                END $$;
                """, cancellationToken);
            await ExecuteAsync(inside, $"REASSIGN OWNED BY {template.Owner} TO {target.Owner}", cancellationToken);
            await ExecuteAsync(inside, $"DROP OWNED BY {template.Owner}", cancellationToken);
            await ExecuteAsync(inside, $"ALTER DATABASE {template.Name} OWNER TO {template.Owner}", cancellationToken);
            await ExecuteAsync(inside, $"GRANT CONNECT ON DATABASE {template.Name} TO {template.Owner}", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // 3. Troca de nomes: o atual sai (para _antes no laboratório, para _velho na vitrine) e a cópia entra. Só aqui o alvo muda.
        await using (var connection = await OpenAsync(null, cancellationToken))
        {
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {previous} WITH (FORCE)", cancellationToken);
            if (await ExistsAsync(connection, target.Name, cancellationToken))
            {
                await RenameAsync(connection, target.Name, previous, cancellationToken);
            }

            await RenameAsync(connection, fresh, target.Name, cancellationToken);
            if (!keepPrevious)
            {
                await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {previous} WITH (FORCE)", cancellationToken);
            }
        }

        // As conexões do pool apontavam para o banco que saiu (encerradas acima): sem limpar, o próximo uso do tenant pega uma morta (57P01). Fecha só as
        // ociosas; as em uso são descartadas ao voltar para o pool.
        NpgsqlConnection.ClearAllPools();
    }

    public async Task DropModelAsync(DemoDatabase database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        CheckRole(database.Name, database.Owner);
        if (!database.Name.StartsWith("tenant_modelo_", StringComparison.Ordinal) || !database.Owner.StartsWith("tenant_modelo_", StringComparison.Ordinal))
        {
            throw new ArgumentException("Só o banco do modelo é apagado: " + database.Name);
        }

        await using var connection = await OpenAsync(null, cancellationToken);
        foreach (var name in new[] { database.Name, database.Name + KeptSuffix, database.Name + NewSuffix, database.Name + OldSuffix })
        {
            CheckDatabase(name);
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)", cancellationToken);
        }
    }

    private static void CheckDatabase(params string[] names)
    {
        foreach (var name in names)
        {
            if (name.Length > 63 || !DemoDatabaseName().IsMatch(name))
            {
                throw new ArgumentException("Só bancos de demonstração: " + name);
            }
        }
    }

    private static void CheckRole(params string[] roles)
    {
        foreach (var role in roles)
        {
            if (role.Length > 63 || !DemoRoleName().IsMatch(role))
            {
                throw new ArgumentException("Só bancos e roles de demonstração: " + role);
            }
        }
    }

    private static async Task RenameAsync(NpgsqlConnection connection, string from, string to, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await TerminateAsync(connection, from, cancellationToken);
            try
            {
                await ExecuteAsync(connection, $"ALTER DATABASE {from} RENAME TO {to}", cancellationToken);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ObjectInUse && attempt < RenameAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }
    }

    private static async Task TerminateAsync(NpgsqlConnection connection, string database, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = $1 AND pid <> pg_backend_pid()", connection)
        {
            Parameters = { new() { Value = database } },
        };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string database, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)", connection) { Parameters = { new() { Value = database } } };
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task<NpgsqlConnection> OpenAsync(string? database, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionOf(configuration)) { Pooling = false };
        if (database is not null)
        {
            builder.Database = database;
        }

        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// Trava por ramo (M1) no PostgreSQL: <c>pg_try_advisory_lock</c> numa conexão própria, sem pool, aberta enquanto a operação roda. Caiu o processo, a conexão
/// cai e a trava vai junto.
/// </summary>
public sealed class PostgresDemoBranchLock(IConfiguration configuration) : IDemoBranchLock
{
    /// <summary>Primeira metade da chave (<c>pg_try_advisory_lock(int, int)</c>): o espaço das demonstrações.</summary>
    private const int LockSpace = 0x0DE30;

    public async Task<IAsyncDisposable?> TryAcquireAsync(string branch, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(PostgresDemoDatabaseAdmin.ConnectionOf(configuration)) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1, hashtext($2))", connection)
        {
            Parameters = { new() { Value = LockSpace }, new() { Value = branch } },
        };
        if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
        {
            return connection;
        }

        await connection.DisposeAsync();
        return null;
    }
}
