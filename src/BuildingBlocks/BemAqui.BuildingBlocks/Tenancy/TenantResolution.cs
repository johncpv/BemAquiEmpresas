using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.BuildingBlocks.Tenancy;

/// <summary>
/// Tenant resolvido: dados públicos, host primário (para links absolutos), a conexão ainda cifrada e os módulos
/// liberados (FND-06). Recarrega quando o catálogo avisa por NOTIFY, então mudar a liberação vale no próximo request.
/// </summary>
public sealed record ResolvedTenant(TenantInfo Tenant, string LegalName, string? TradeName, string PrimaryHost, string ConnectionCipher, string? SchemaVersion = null)
{
    public IReadOnlySet<string> ReleasedModules { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public bool IsReleased(string moduleCode) => ReleasedModules.Contains(moduleCode);

    /// <summary>
    /// Módulos fora de todos os perfis de negócio do tenant e não liberados (PERF-01, ADR 0046): somem do menu, da busca e da ajuda.
    /// Só apresentação: quem barra é <see cref="ReleasedModules"/> (camada 1).
    /// </summary>
    public IReadOnlySet<string> HiddenModules { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public bool IsHidden(string moduleCode) => HiddenModules.Contains(moduleCode);

    /// <summary>Perfis de negócio ativos do tenant (ADR 0046): decidem os recursos por perfil dentro de um módulo comum (adendo da PAG-01).</summary>
    public IReadOnlySet<string> Profiles { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Segmentos dos perfis ativos do tenant (ADR 0046 §4): só os pacotes de dados iniciais (PERF-04) e os padrões de tela leem.</summary>
    public IReadOnlySet<string> Segments { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Recurso por perfil liberado: o tenant tem algum dos perfis do recurso (<see cref="Modules.BusinessProfileCatalog.Features"/>).</summary>
    public bool HasFeature(string feature) => Modules.BusinessProfileCatalog.HasFeature(Profiles, feature);

    /// <summary>
    /// Módulo não liberado com parte aberta por um recurso do perfil (EXE-RH: Cargos e Funcionários do RH no perfil Serviços). Só as rotas com
    /// <c>RequireModuleOrProfileFeature</c> respondem; o resto do módulo continua 403 <c>module_not_released</c>.
    /// </summary>
    public bool IsPartiallyReleased(string moduleCode) =>
        !IsReleased(moduleCode) && Modules.BusinessProfileCatalog.PartialModuleFeatures.Any(f => f.Value == moduleCode && HasFeature(f.Key));

    /// <summary>Liberado ou com parte aberta pelo recurso: as ações do módulo entram na permissão efetiva e no editor de grupos.</summary>
    public bool IsAccessible(string moduleCode) => IsReleased(moduleCode) || IsPartiallyReleased(moduleCode);

    /// <summary>
    /// Vocabulário dos perfis do tenant (PERF-03, ADR 0046 §6), só com o que difere do padrão: a fábrica recebe vazio. Vem de
    /// <c>tenant_profiles</c>, então troca de perfil chega pelo mesmo NOTIFY que recarrega o tenant.
    /// </summary>
    public IReadOnlyDictionary<string, string> Vocabulary { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Cobrança real pelo banco liberada (<c>catalog.tenants.bank_production_allowed</c>, ligada só pelo super admin na GOL-01b, ADR 0034):
    /// sem ela, a integração bancária de produção só é salva e testada (BNK-01a CA 12).
    /// </summary>
    public bool BankProductionAllowed { get; init; }

    /// <summary>
    /// Aplicativos parceiros liberados para a empresa (<c>catalog.tenant_partner_apps</c>, ADR 0058 §3), pelo <c>client_id</c>. Vem do mesmo NOTIFY que recarrega
    /// o tenant, então liberar ou tirar vale na requisição seguinte (INT-06a-2 CA 9).
    /// </summary>
    public IReadOnlySet<string> ReleasedPartnerApps { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public bool IsPartnerAppReleased(string clientId) => ReleasedPartnerApps.Contains(clientId);

    /// <summary>
    /// Empresa de teste (INT-12a CA 2): lida só de <c>catalog.tenants.is_sandbox</c> pelo resolvedor do catálogo. Nenhum cabeçalho, corpo, parâmetro, claim nem
    /// configuração de tenant decide isto. Com <c>Platform:Sandbox:Enabled</c> desligado, a empresa de teste chega como suspensa (CA 3).
    /// </summary>
    public bool IsSandbox { get; init; }

    /// <summary>
    /// Tipo da empresa (DEMO-02, ADR 0063 §1), só do catálogo. A empresa só é "real" com <c>Live</c> e sem a marca de teste (<see cref="Sandbox.SandboxEffects.IsLive"/>):
    /// qualquer outra combinação se comporta como a mais restrita. Obrigatório (revisão de segurança do #483, B4): ninguém monta um tenant sem dizer o tipo.
    /// </summary>
    public required SharedKernel.TenantKind Kind { get; init; }

    /// <summary>Papel do tenant de demonstração (vitrine, laboratório ou modelo); nulo fora da demonstração.</summary>
    public SharedKernel.DemoRole? DemoRole { get; init; }

    /// <summary>Ramo do tenant de demonstração (<see cref="SharedKernel.DemoTenants.Branches"/>).</summary>
    public string? DemoBranch { get; init; }

    /// <summary>Modo do 2FA do catálogo (ADR 0063 §4). Quem decide é a <see cref="Identity.TwoFactorPolicy"/>, nunca o chamador.</summary>
    public SharedKernel.TwoFactorMode TwoFactorMode { get; init; } = SharedKernel.TwoFactorMode.Rules;

    /// <summary>Tenant de demonstração (ADR 0063).</summary>
    public bool IsDemo => Kind == SharedKernel.TenantKind.Demo;

    /// <summary>Vitrine de demonstração: usuários compartilhados e fixos (ADR 0063 §2).</summary>
    public bool IsDemoShowcase => IsDemo && DemoRole == SharedKernel.DemoRole.Showcase;

    /// <summary>
    /// Usa os simuladores de banco e de emissor (INT-12b) no lugar dos provedores: empresa de teste e, enquanto o sandbox do Inter e a homologação pelo emitente
    /// de teste não estiverem ligados (D5), a demonstração.
    /// </summary>
    public bool UsesSimulators => IsSandbox || IsDemo;
}

/// <summary>Resolve o tenant pelo host ou pelo id, com cache; <see cref="Invalidate"/> é chamado ao mudar o catálogo.</summary>
public interface ITenantResolver
{
    Task<ResolvedTenant?> ResolveByHostAsync(string host, CancellationToken cancellationToken = default);

    Task<ResolvedTenant?> FindByIdAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Invalidate();
}

/// <summary>Contexto de tenant do escopo, preenchido pelo middleware (request) ou pela fábrica de escopo (job/outbox).</summary>
public sealed class TenantContextHolder : ITenantContext
{
    public TenantInfo? Tenant => Resolved?.Tenant;

    public ResolvedTenant? Resolved { get; private set; }

    public void Set(ResolvedTenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (Resolved is not null && Resolved.Tenant.Id != tenant.Tenant.Id)
        {
            throw new InvalidOperationException("O escopo já pertence a outro tenant.");
        }

        Resolved = tenant;
    }
}

/// <summary>Escopo novo já ligado ao tenant: o TenantDbContext do escopo usa o banco dele (FND-02 CA 8).</summary>
public sealed class TenantScopeFactory(IServiceScopeFactory scopes, ITenantResolver resolver) : ITenantScopeFactory
{
    public async Task<AsyncServiceScope> CreateScopeAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var resolved = await resolver.FindByIdAsync(tenant.Id, cancellationToken)
            ?? throw new InvalidOperationException($"Tenant {tenant.Id} não encontrado no catálogo.");

        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContextHolder>().Set(resolved);
        return scope;
    }
}
