using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Demo;

/// <summary>
/// Seção <c>Platform:Demo</c> (DEMO-02, ADR 0063 §1 e §6). <see cref="Enabled"/> é <c>false</c> por padrão e só o SaaS liga: no dedicado da Konebras, criar tenant
/// de demonstração responde 409 <c>demo_disabled</c> e um tenant de demonstração que apareça no catálogo é tratado como suspenso, com alerta na subida.
/// </summary>
public sealed class DemoOptions
{
    public const string Section = "Platform:Demo";

    public bool Enabled { get; set; }

    /// <summary>Sufixo dos hosts das vitrines (D1: <c>demo.bemaquiapp.com.br</c>); o host é <c>{ramo}.{sufixo}</c>. Reservado: empresa real nunca usa.</summary>
    public string ShowcaseHostSuffix { get; set; } = string.Empty;

    /// <summary>Sufixo dos hosts dos laboratórios (D1: <c>lab.bemaquiapp.com.br</c>).</summary>
    public string LabHostSuffix { get; set; } = string.Empty;

    /// <summary>Consultas de CNPJ e CEP por dia por tenant de demonstração (ADR 0063 §2).</summary>
    public int PublicLookupsPerDay { get; set; } = 30;

    /// <summary>Total de arquivos por tenant de demonstração, em MB (ADR 0063 §2).</summary>
    public int MaxStorageMb { get; set; } = 500;

    /// <summary>Host do tenant de demonstração pelo papel; vazio para o modelo (sem domínio) ou sem sufixo configurado.</summary>
    public string HostFor(DemoRole role, string branch)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var suffix = Normalize(role switch { DemoRole.Showcase => ShowcaseHostSuffix, DemoRole.Lab => LabHostSuffix, _ => string.Empty });
        return suffix.Length == 0 ? string.Empty : branch + "." + suffix;
    }

    /// <summary>O host termina num sufixo reservado à demonstração (ou é o próprio sufixo)? Empresa real ou de teste nunca recebe um host assim.</summary>
    public bool IsReservedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var value = host.Trim().TrimEnd('.').ToLowerInvariant();
        return new[] { Normalize(ShowcaseHostSuffix), Normalize(LabHostSuffix) }
            .Any(s => s.Length > 0 && (value == s || value.EndsWith("." + s, StringComparison.Ordinal)));
    }

    private static string Normalize(string? suffix) => (suffix ?? string.Empty).Trim().Trim('.').ToLowerInvariant();
}

/// <summary>Erros dos ambientes de demonstração (contrato da API): códigos estáveis e mensagens em português (texto de tela da DEMO-02).</summary>
public static class DemoErrors
{
    public const string DisabledCode = "demo_disabled";
    public const string ShowcaseLockedCode = "demo_showcase_locked";
    public const string OnlyHomologationCode = "demo_only_homologation";
    public const string PreparingCode = "demo_preparing";

    public const string ShowcaseLockedMessage = "Na vitrine, os usuários são fixos.";
    public const string OnlyHomologationMessage = "Em ambiente de demonstração, a nota só sai em homologação.";
    public const string BankMessage = "Em ambiente de demonstração, só a conta de teste do banco é aceita.";
    public const string ChannelMessage = "Em ambiente de demonstração, só usuário de teste do canal pode ser conectado.";
    public const string EmailSkippedReason = "Ambiente de demonstração: e-mail não enviado.";
    public const string PreparingMessage = "Ambiente de demonstração em preparo. Volte em alguns minutos.";

    public static Error Disabled { get; } = Error.Conflict(DisabledCode, "Os ambientes de demonstração não estão ligados neste servidor.");

    public static Error ShowcaseLocked { get; } = Error.Conflict(ShowcaseLockedCode, ShowcaseLockedMessage);

    public static Error OnlyHomologation { get; } = Error.Conflict(OnlyHomologationCode, OnlyHomologationMessage);

    public const string QuotaExceededCode = "demo_quota_exceeded";

    /// <summary>Total de arquivos do tenant de demonstração passou do teto: 409.</summary>
    public static Error StorageQuotaExceeded(int maxMb) => Error.Conflict(QuotaExceededCode,
        "O ambiente de demonstração chegou ao limite de " + maxMb + " MB de arquivos. Apague anexos antigos ou peça ao BemAqui para aumentar o limite.");
}
