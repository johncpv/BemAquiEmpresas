using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;

namespace BemAqui.Platform.Application.Provisioning;

/// <summary>
/// Pedido de provisionamento (CLI ou tela da FND-03b). <c>Profiles</c> são os perfis de negócio escolhidos (PERF-02); nulo aplica
/// Fábrica, como antes. <c>RequestedBy</c> é o super admin que pediu pela tela (nulo na CLI: o sistema). <c>Sandbox</c> (INT-12a CA 4): empresa de teste,
/// com chave <c>sbx-</c>, host fixo, plano e perfil fixos e o pacote de exemplo; o 2FA fica no endpoint (o código nunca entra no pedido, que vai para o
/// Hangfire).
/// </summary>
public sealed record ProvisionRequest(string Key, string LegalName, string? Document, string Host, string OwnerEmail, string? Plan, bool Resume = false, string? TradeName = null,
    IReadOnlyList<ProfileChoice>? Profiles = null, Guid? RequestedBy = null, bool Sandbox = false, BemAqui.SharedKernel.DemoRole? DemoRole = null, string? DemoBranch = null)
{
    /// <summary>Pedido de tenant de demonstração (DEMO-02 CA 4): papel e ramo; a chave e o host são montados pelo serviço.</summary>
    public bool IsDemo => DemoRole is not null;
}

/// <summary>Catálogo visto pelo provisionamento.</summary>
public interface IProvisioningCatalog
{
    Task<Tenant?> FindByKeyAsync(string key, CancellationToken cancellationToken);

    Task<bool> HostInUseAsync(string host, CancellationToken cancellationToken);

    Task<Guid?> EnsurePlanAsync(string? name, CancellationToken cancellationToken);

    Task AddTenantAsync(Tenant tenant, CancellationToken cancellationToken);

    /// <summary>
    /// Grava a empresa de teste conferindo o teto (INT-12a CA 6): contar e inserir na mesma transação, sob <c>pg_advisory_xact_lock</c> numa chave fixa. Na
    /// mesma trava: grava o sufixo do ambiente de teste no catálogo (o gatilho de domínio usa, M3) e alinha o plano fixo (<see cref="Plan.SandboxId"/>, criado
    /// pela migration, M9) aos <paramref name="planModules"/>; o tenant recebe esse plano. Falso quando o teto já foi atingido (nada é gravado).
    /// </summary>
    Task<bool> AddSandboxTenantAsync(Tenant tenant, int maxTenants, string hostSuffix, IReadOnlyCollection<string> planModules, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);

    Task<IReadOnlySet<string>> CompletedStepsAsync(Guid tenantId, CancellationToken cancellationToken);

    Task LogAsync(Guid tenantId, string step, ProvisioningStatus status, string? message, CancellationToken cancellationToken);
}

/// <summary>Operações no servidor PostgreSQL com o role de provisionamento (sem SUPERUSER).</summary>
public interface ITenantDatabaseAdmin
{
    /// <summary>Cria (ou alinha a senha de) um role LOGIN sem SUPERUSER, CREATEDB ou CREATEROLE; a senha vem da connection string do tenant.</summary>
    Task EnsureRoleAsync(string role, string tenantConnectionString, CancellationToken cancellationToken);

    /// <summary>Cria o banco com dono = role, se não existir, e aplica REVOKE CONNECT FROM PUBLIC.</summary>
    Task EnsureDatabaseAsync(string database, string ownerRole, CancellationToken cancellationToken);

    /// <summary>
    /// Torna o role <c>bemaqui_demo_admin</c> (<c>ConnectionStrings:DemoAdmin</c>) membro do role de um tenant de demonstração (B1): ele copia e troca só os
    /// bancos das demonstrações. Sem a connection string, falha (a demonstração não nasce sem o role próprio).
    /// </summary>
    Task GrantToDemoAdminAsync(string role, CancellationToken cancellationToken);

    /// <summary>Connection string do banco do tenant, com o role dele.</summary>
    string TenantConnectionString(string database, string role, string password);
}

/// <summary>Aplica as migrations do TenantDbContext num banco (implementado no Host, onde estão as migrations).</summary>
public interface ITenantDatabaseMigrator
{
    Task<(string? From, string? To)> MigrateAsync(string connectionString, CancellationToken cancellationToken);
}

