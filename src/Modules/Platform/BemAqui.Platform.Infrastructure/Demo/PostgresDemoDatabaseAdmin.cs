using System.Text.RegularExpressions;
using BemAqui.Platform.Application.Demo;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BemAqui.Platform.Infrastructure.Demo;

/// <summary>
/// Cópia de banco com o role de provisionamento (CREATEDB e CREATEROLE, sem SUPERUSER; membro dos roles dos tenants que criou). Identificadores validados;
/// só bancos <c>tenant_demo_*</c>, <c>tenant_lab_*</c> e <c>tenant_modelo_*</c> (a chave da demonstração), nunca outro: falha fechada.
/// </summary>
public sealed partial class PostgresDemoDatabaseAdmin(IConfiguration configuration) : IDemoDatabaseAdmin
{
    public const string CopySuffix = "_antes";

    [GeneratedRegex("^tenant_(demo|lab|modelo)_[a-z][a-z0-9]{1,23}(_antes)?$")]
    private static partial Regex DemoIdentifier();

    private string Provisioner => configuration.GetConnectionString("Provisioner")
        ?? throw new InvalidOperationException("ConnectionStrings:Provisioner não configurada (role bemaqui_provisioner).");

    public async Task CloneAsync(DemoDatabase template, DemoDatabase target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(target);
        Check(template.Name, template.Owner, target.Name, target.Owner);
        if (template.Name == target.Name)
        {
            throw new InvalidOperationException("O banco de origem e o de destino são o mesmo.");
        }

        await using (var connection = await OpenAsync(null, cancellationToken))
        {
            await ExecuteAsync(connection, $"GRANT {target.Owner} TO CURRENT_USER", cancellationToken);
            await ExecuteAsync(connection, $"GRANT {template.Owner} TO CURRENT_USER", cancellationToken);
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {target.Name} WITH (FORCE)", cancellationToken);
            // TEMPLATE exige o modelo sem conexão: derruba as que houver (o modelo não tem host; só o motor conecta nele).
            await ExecuteAsync(connection, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{template.Name}' AND pid <> pg_backend_pid()", cancellationToken);
            await ExecuteAsync(connection, $"CREATE DATABASE {target.Name} OWNER {target.Owner} TEMPLATE {template.Name}", cancellationToken);
            await ExecuteAsync(connection, $"REVOKE CONNECT, TEMPORARY ON DATABASE {target.Name} FROM PUBLIC", cancellationToken);
            await ExecuteAsync(connection, $"GRANT CONNECT ON DATABASE {target.Name} TO {target.Owner}", cancellationToken);
        }

        if (template.Owner == target.Owner)
        {
            return;
        }

        // Os objetos copiados continuam do dono do modelo: passam para o dono do alvo. REASSIGN também move os bancos do role antigo (objeto compartilhado),
        // por isso o banco do modelo volta ao dono dele logo depois.
        await using (var inside = await OpenAsync(target.Name, cancellationToken))
        {
            await ExecuteAsync(inside, $"REASSIGN OWNED BY {template.Owner} TO {target.Owner}", cancellationToken);
        }

        await using var again = await OpenAsync(null, cancellationToken);
        await ExecuteAsync(again, $"ALTER DATABASE {template.Name} OWNER TO {template.Owner}", cancellationToken);
    }

    public async Task KeepCopyAsync(DemoDatabase database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        await CloneAsync(database, database with { Name = database.Name + CopySuffix }, cancellationToken);
    }

    public async Task DropModelAsync(DemoDatabase database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        Check(database.Name, database.Owner);
        if (!database.Name.StartsWith("tenant_modelo_", StringComparison.Ordinal) || !database.Owner.StartsWith("tenant_modelo_", StringComparison.Ordinal))
        {
            throw new ArgumentException("Só o banco do modelo é apagado: " + database.Name);
        }

        await using var connection = await OpenAsync(null, cancellationToken);
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {database.Name} WITH (FORCE)", cancellationToken);
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {database.Name}{CopySuffix} WITH (FORCE)", cancellationToken);
        await ExecuteAsync(connection, $"DROP ROLE IF EXISTS {database.Owner}", cancellationToken);
    }

    private static void Check(params string[] identifiers)
    {
        foreach (var identifier in identifiers)
        {
            if (!DemoIdentifier().IsMatch(identifier) || identifier.Length > 63)
            {
                throw new ArgumentException("Só bancos e roles de demonstração: " + identifier);
            }
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(string? database, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(Provisioner) { Pooling = false };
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
