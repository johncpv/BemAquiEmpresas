namespace BemAqui.SharedKernel;

/// <summary>
/// Tipo da empresa no catálogo (<c>catalog.tenants.kind</c>, ADR 0063 §1): definido na criação e imutável (gatilho no banco). <see cref="Sandbox"/> é a empresa
/// de teste da INT-12a (<c>is_sandbox</c> continua, amarrado a este valor por <c>CHECK</c>); <see cref="Demo"/> é o ambiente de demonstração.
/// </summary>
public enum TenantKind
{
    Live,
    Sandbox,
    Demo,
}

/// <summary>Papel do tenant de demonstração (<c>catalog.tenants.demo_role</c>, ADR 0063 §1): vitrine, laboratório ou banco-modelo (sem domínio).</summary>
public enum DemoRole
{
    Showcase,
    Lab,
    Model,
}

/// <summary>
/// Modo da verificação em duas etapas (<c>catalog.tenants.two_factor_mode</c>, ADR 0063 §4): <see cref="Rules"/> (as regras de hoje) ou <see cref="Off"/>.
/// Empresa de demonstração é sempre <see cref="Off"/> (<c>CHECK</c>). Só o catálogo escreve; o tenant não muda sozinho.
/// </summary>
public enum TwoFactorMode
{
    Rules,
    Off,
}

/// <summary>Regras puras dos tenants de demonstração (ADR 0063 §1 e §6): chave por papel, ramo e host.</summary>
public static class DemoTenants
{
    /// <summary>Ramos com roteiro (ADR 0063, plano). Ramo novo entra aqui e no roteiro; nada muda na infraestrutura.</summary>
    public static IReadOnlyList<string> Branches { get; } = ["lanchonete", "restaurante", "supermercado", "oficina", "loja", "industria"];

    public static bool IsKnownBranch(string? branch) => branch is not null && Branches.Contains(branch, StringComparer.Ordinal);

    /// <summary>Prefixo da chave pelo papel: <c>demo-</c>, <c>lab-</c> ou <c>modelo-</c> (o <c>CHECK</c> do catálogo confere o mesmo).</summary>
    public static string KeyPrefix(DemoRole role) => role switch
    {
        DemoRole.Showcase => "demo-",
        DemoRole.Lab => "lab-",
        _ => "modelo-",
    };

    public static string KeyFor(DemoRole role, string branch) => KeyPrefix(role) + branch;

    /// <summary>A chave usa um prefixo reservado aos tenants de demonstração? (empresa real ou de teste nunca usa).</summary>
    public static bool IsReservedKey(string? key) =>
        key is not null && (key.StartsWith("demo-", StringComparison.Ordinal) || key.StartsWith("lab-", StringComparison.Ordinal) || key.StartsWith("modelo-", StringComparison.Ordinal));

    /// <summary>Domínio dos e-mails dos usuários de demonstração (decisão do PO de 15/12/2026): as travas da DEMO-02 não deixam e-mail sair de tenant de demonstração.</summary>
    public const string UserDomain = "demo.bemaquiapp.com.br";

    /// <summary>E-mail do Proprietário de todo tenant de demonstração.</summary>
    public const string OwnerEmail = "dono@" + UserDomain;

    /// <summary>Texto do papel para a faixa e para a Plataforma.</summary>
    public static string RoleLabel(DemoRole role) => role switch
    {
        DemoRole.Showcase => "Vitrine",
        DemoRole.Lab => "Laboratório",
        _ => "Modelo",
    };

    public static string ToCode(DemoRole role) => role switch
    {
        DemoRole.Showcase => "showcase",
        DemoRole.Lab => "lab",
        _ => "model",
    };

    public static DemoRole? ParseRole(string? code) => code switch
    {
        "showcase" => DemoRole.Showcase,
        "lab" => DemoRole.Lab,
        "model" => DemoRole.Model,
        _ => null,
    };
}
