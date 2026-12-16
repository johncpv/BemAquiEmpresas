using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

public enum TenantLifecycle
{
    Provisioning,
    Active,
    Suspended,
}

/// <summary>Cliente do SaaS (<c>catalog.tenants</c>). A conexão do banco dele fica cifrada (FND-11).</summary>
public sealed class Tenant : Entity, IAuditable
{
    public required string Key { get; init; }

    public required string LegalName { get; set; }

    public string? TradeName { get; set; }

    public string? Document { get; set; }

    public TenantLifecycle Status { get; private set; } = TenantLifecycle.Provisioning;

    public Guid? PlanId { get; set; }

    public required string DbName { get; init; }

    [ProtectedSecret]
    public required string ConnectionSecret { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Última migration aplicada no banco do tenant (o migrator grava; a API compara com a do build).</summary>
    public string? SchemaVersion { get; set; }

    public DateTimeOffset? MigratedAt { get; set; }

    /// <summary>
    /// Chave opaca da URL dos webhooks (FND-16 CA 2, ADR 0031 §1): 128 bits aleatórios em base64url, criada no primeiro provedor
    /// configurado, sem relação com nome, slug ou id. Na auditoria do catálogo aparece só como "alterado".
    /// </summary>
    [ProtectedSecret]
    public string? WebhookKey { get; private set; }

    /// <summary>
    /// Empresa de teste (INT-12a CA 1): marcada só na criação e imutável. O banco garante: gatilho contra mudança de <c>is_sandbox</c>, <c>key</c> e
    /// <c>db_name</c>; <c>CHECK</c> da chave <c>sbx-</c>, do nome do banco derivado da chave, das travas desligadas e do e-mail do Proprietário.
    /// </summary>
    public bool IsSandbox { get; init; }

    /// <summary>
    /// Tipo da empresa (ADR 0063 §1): definido na criação e imutável (o mesmo gatilho de <c>is_sandbox</c>). <c>CHECK</c>: <c>is_sandbox = (kind = Sandbox)</c>; em
    /// <c>Demo</c>, papel e ramo obrigatórios, chave pelo papel, 2FA desligado, fiscal só até homologação e sem cobrança real.
    /// </summary>
    public TenantKind Kind { get; init; } = TenantKind.Live;

    /// <summary>Papel do tenant de demonstração (vitrine, laboratório ou modelo); nulo fora de <see cref="TenantKind.Demo"/>. Imutável.</summary>
    public DemoRole? DemoRole { get; init; }

    /// <summary>Ramo do tenant de demonstração (<see cref="DemoTenants.Branches"/>), que amarra modelo, vitrine e laboratório. Imutável.</summary>
    public string? DemoBranch { get; init; }

    /// <summary>
    /// Modo da verificação em duas etapas (ADR 0063 §4): <c>Rules</c> por padrão; <c>Off</c> obrigatório em demonstração (<c>CHECK</c>). Em empresa real, só o
    /// super admin troca (DEMO-01), com quem, quando e motivo nas colunas abaixo.
    /// </summary>
    public TwoFactorMode TwoFactorMode { get; private set; } = TwoFactorMode.Rules;

    public DateTimeOffset? TwoFactorModeChangedAt { get; private set; }

    public Guid? TwoFactorModeChangedBy { get; private set; }

    public string? TwoFactorModeReason { get; private set; }

    public bool IsDemo => Kind == TenantKind.Demo;

    /// <summary>E-mail do Proprietário da empresa de teste (o desenvolvedor do parceiro, P4), gravado e auditado na criação (CA 4).</summary>
    public string? SandboxOwnerEmail { get; init; }

    /// <summary>
    /// Grava a chave só se ainda não existe (a URL cadastrada nos provedores não muda). Empresa de teste nunca tem chave (INT-12a CA 13): os webhooks de
    /// entrada nunca a resolvem.
    /// </summary>
    public bool AssignWebhookKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (IsSandbox || IsDemo)
        {
            throw new InvalidOperationException("Empresa de teste ou de demonstração não recebe webhooks de entrada.");
        }

        if (WebhookKey is not null)
        {
            return false;
        }

        WebhookKey = key;
        return true;
    }

    /// <summary>
    /// Cobrança real pelo banco liberada (BNK-01a CA 12, ADR 0034): padrão falso; só o super admin liga, na virada (GOL-01b). Antes
    /// disso a integração bancária de produção pode ser salva e testada, mas emitir, registrar webhook e importar extrato respondem 409.
    /// </summary>
    public bool BankProductionAllowed { get; set; }

    /// <summary>
    /// Ambiente fiscal permitido (FIS-01 CA 9, ADR 0027 §6): <c>None</c> por padrão; o <c>demo</c> em homologação; produção só ligada
    /// no checklist da GOL-01b (ADR 0034). A integração com o EmissorFiscal num ambiente acima deste é recusada.
    /// </summary>
    public BemAqui.Platform.Contracts.FiscalEnvironmentAllowance FiscalEnvironmentAllowed { get; set; } = BemAqui.Platform.Contracts.FiscalEnvironmentAllowance.None;

    public List<TenantDomain> Domains { get; } = [];

    /// <summary>Tenant novo, em Provisioning, com o id já definido (o id entra no propósito do segredo).</summary>
    public static Tenant Create(Guid id, string key, string legalName, string dbName, string connectionSecret, DateTimeOffset createdAt) =>
        new() { Id = id, Key = key, LegalName = legalName, DbName = dbName, ConnectionSecret = connectionSecret, CreatedAt = createdAt };

    /// <summary>Empresa de teste nova (INT-12a CA 4): a marca nasce aqui e não muda; travas de banco e fiscal ficam no padrão (desligadas).</summary>
    public static Tenant CreateSandbox(Guid id, string key, string legalName, string dbName, string connectionSecret, DateTimeOffset createdAt, string ownerEmail) =>
        new()
        {
            Id = id, Key = key, LegalName = legalName, DbName = dbName, ConnectionSecret = connectionSecret, CreatedAt = createdAt, IsSandbox = true, Kind = TenantKind.Sandbox,
            SandboxOwnerEmail = ownerEmail,
        };

    /// <summary>
    /// Tenant de demonstração novo (ADR 0063 §1): tipo, papel e ramo nascem aqui e não mudam; 2FA desligado, fiscal só em homologação e cobrança real desligada
    /// (o banco confere de novo por <c>CHECK</c>).
    /// </summary>
    public static Tenant CreateDemo(Guid id, DemoRole role, string branch, string legalName, string dbName, string connectionSecret, DateTimeOffset createdAt) =>
        new()
        {
            Id = id, Key = DemoTenants.KeyFor(role, branch), LegalName = legalName, DbName = dbName, ConnectionSecret = connectionSecret, CreatedAt = createdAt,
            Kind = TenantKind.Demo, DemoRole = role, DemoBranch = branch, TwoFactorMode = TwoFactorMode.Off,
            FiscalEnvironmentAllowed = BemAqui.Platform.Contracts.FiscalEnvironmentAllowance.Homologation,
        };

    public void Activate() => Status = TenantLifecycle.Active;

    public void Suspend() => Status = TenantLifecycle.Suspended;

    /// <summary>Vitrine ou laboratório em preparo (DEMO-03 CA 10): a API responde 503 <c>demo_preparing</c> até a fumaça passar. Só demonstração.</summary>
    public void BeginDemoPreparation() =>
        Status = IsDemo ? TenantLifecycle.Provisioning : throw new InvalidOperationException("Só ambiente de demonstração entra em preparo.");
}

/// <summary>Host que resolve o tenant (<c>catalog.tenant_domains</c>), ex.: <c>app.konebras.com.br</c> (ADR 0004).</summary>
public sealed class TenantDomain : Entity
{
    public Guid TenantId { get; init; }

    /// <summary>Host normalizado: minúsculas, sem porta.</summary>
    public required string Host { get; init; }

    public bool IsPrimary { get; set; }

    public DateTimeOffset? VerifiedAt { get; set; }

    public static string Normalize(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var value = host.Trim().TrimEnd('.').ToLowerInvariant();
        var colon = value.LastIndexOf(':');
        return colon > 0 && !value.EndsWith(']') ? value[..colon] : value;
    }
}

/// <summary>Plano/versão contratada (<c>catalog.plans</c>); os módulos liberados chegam na FND-06.</summary>
public sealed class Plan : Entity
{
    /// <summary>
    /// Plano fixo das empresas de teste (INT-12a P9; revisão de segurança, M9): gravado pela migration <c>SandboxTenants</c> com este id e achado sempre por ele,
    /// nunca pelo nome.
    /// </summary>
    public static readonly Guid SandboxId = new("019ae512-0000-7000-8000-00000000512a");

    public required string Name { get; set; }

    /// <summary>JSONB: limites (usuários, armazenamento).</summary>
    public string Limits { get; set; } = "{}";

    public decimal Price { get; set; }
}

public enum ProvisioningStatus
{
    Started,
    Succeeded,
    Failed,
}

/// <summary>Uma linha por etapa e tentativa do provisionamento (<c>catalog.provisioning_logs</c>). Nunca contém segredo.</summary>
public sealed class ProvisioningLog : Entity
{
    public Guid TenantId { get; init; }

    public required string Step { get; init; }

    public ProvisioningStatus Status { get; init; }

    public string? Message { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>Deduplicação de alertas (<c>catalog.platform_alerts</c>): um envio por chave (tipo + tenant) por janela.</summary>
public sealed class PlatformAlert : Entity
{
    public required string Key { get; init; }

    public DateTimeOffset LastSentAt { get; set; }

    /// <summary>Ocorrências desde o último envio (inclusive as suprimidas pela janela).</summary>
    public int Occurrences { get; set; }

    public string? LastSummary { get; set; }
}

/// <summary>
/// Endereço de convite aprovado pelo super admin numa empresa de teste (<c>catalog.sandbox_invite_addresses</c>, INT-12a CA 14): até 3 por empresa, com 2FA,
/// para quem não é do domínio do Proprietário nem do contato técnico do aplicativo liberado.
/// </summary>
public sealed class SandboxInviteAddress : Entity
{
    public Guid TenantId { get; init; }

    /// <summary>Endereço em minúsculas.</summary>
    public required string Email { get; init; }

    public DateTimeOffset ApprovedAt { get; init; }

    public Guid? ApprovedByAdminId { get; init; }
}

/// <summary>
/// Estado do tenant-modelo de um ramo (<c>catalog.demo_models</c>, DEMO-03): a versão do roteiro que o gerou e o primeiro e o último dia simulados. Mudou a
/// versão, o modelo é refeito do zero.
/// </summary>
public sealed class DemoModel
{
    /// <summary>O tenant-modelo (papel <c>Model</c>): um por ramo.</summary>
    public Guid TenantId { get; init; }

    public required string Branch { get; init; }

    public int ScriptVersion { get; set; }

    public DateOnly? FirstDay { get; set; }

    public DateOnly? LastDay { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Tipo de execução do motor de demonstração.</summary>
public enum DemoRunKind
{
    ModelBuild,
    ModelAdvance,
    ShowcaseRestore,
    LabReload,
}

public enum DemoRunStatus
{
    Running,
    Succeeded,
    Failed,
}

/// <summary>
/// Uma execução do motor (<c>catalog.demo_runs</c>, DEMO-03 CA 10): o tenant alvo, as etapas com início, fim e resultado (uma linha por etapa no
/// <see cref="Steps"/>) e o erro, como o log do provisionamento.
/// </summary>
public sealed class DemoRun : Entity
{
    public const int MaxSteps = 8000;

    /// <summary>
    /// Execução "em andamento" sem sinal de vida há mais que isso é órfã (16/12/2026: o Hangfire entregou o job de novo após 30 min, a primeira execução
    /// foi abortada e o registro ficou em andamento). O motor dá sinal a cada etapa (um dia simulado leva ~1,5 min; a cópia do banco, poucos minutos).
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

    public const string InterruptedMessage = "Execução interrompida (job abortado ou cancelado, ou API reiniciada) antes de terminar.";

    public Guid TenantId { get; init; }

    public DemoRunKind Kind { get; init; }

    public DemoRunStatus Status { get; private set; } = DemoRunStatus.Running;

    /// <summary>Quem pediu: <c>job</c>, <c>cli</c> ou o e-mail do super admin.</summary>
    public required string RequestedBy { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public string Steps { get; private set; } = string.Empty;

    public string? Error { get; private set; }

    /// <summary>Último sinal de vida da execução (cada etapa); null nas execuções anteriores à coluna, que contam pelo início.</summary>
    public DateTimeOffset? HeartbeatAt { get; private set; }

    /// <summary>Em andamento e sem sinal de vida há mais de <see cref="StaleAfter"/>: o processo que a rodava não existe mais.</summary>
    public bool IsOrphan(DateTimeOffset now) => Status == DemoRunStatus.Running && (HeartbeatAt ?? StartedAt) <= now - StaleAfter;

    public void Step(string step, DateTimeOffset started, DateTimeOffset finished, string result)
    {
        var line = $"{started:O} {step} {(finished - started).TotalSeconds:0.0}s {result}\n";
        Steps = (Steps + line).Length <= MaxSteps ? Steps + line : Steps;
        HeartbeatAt = finished;
    }

    public void Succeed(DateTimeOffset now)
    {
        Status = DemoRunStatus.Succeeded;
        FinishedAt = now;
    }

    public void Fail(DateTimeOffset now, string error)
    {
        Status = DemoRunStatus.Failed;
        FinishedAt = now;
        Error = error.Length > 2000 ? error[..2000] : error;
    }
}
