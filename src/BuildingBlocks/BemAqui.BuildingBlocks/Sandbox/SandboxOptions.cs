namespace BemAqui.BuildingBlocks.Sandbox;

/// <summary>
/// Seção <c>Platform:Sandbox</c> (INT-12a CA 3, 5, 6 e 15). <see cref="Enabled"/> é <c>false</c> por padrão e só o SaaS liga: o ambiente dedicado nunca tem
/// empresa de teste. Desligado, criar empresa de teste responde 409 <c>sandbox_disabled</c>, a credencial de teste não autentica e as rotas
/// <c>/integration/sandbox/*</c> respondem 404.
/// </summary>
public sealed class SandboxOptions
{
    public const string Section = "Platform:Sandbox";

    /// <summary>Prefixo fixo da chave de toda empresa de teste (o <c>CHECK</c> do catálogo amarra a marca a ele).</summary>
    public const string KeyPrefix = "sbx-";

    public bool Enabled { get; set; }

    /// <summary>Sufixo do host fixo <c>{chave}.{HostSuffix}</c> (P13: <c>sandbox.&lt;domínio do SaaS&gt;</c>). Reservado: empresa real nunca usa.</summary>
    public string HostSuffix { get; set; } = string.Empty;

    /// <summary>Teto de empresas de teste, em qualquer situação (P8).</summary>
    public int MaxTenants { get; set; } = 20;

    /// <summary>Teto por arquivo enviado numa empresa de teste, em MB (P8).</summary>
    public int MaxUploadMb { get; set; } = 5;

    /// <summary>Usuários por empresa de teste, contando os convites em aberto (P8).</summary>
    public int MaxUsers { get; set; } = 5;

    /// <summary>Convites por dia por empresa de teste (P8).</summary>
    public int MaxInvitesPerDay { get; set; } = 10;

    /// <summary>Consultas de dados públicos (CNPJ, CEP) por dia por empresa de teste (P8): a cota do provedor é do IP do SaaS.</summary>
    public int PublicLookupsPerDay { get; set; } = 10;

    /// <summary>Total de arquivos guardados por empresa de teste, em MB (revisão de segurança, I3): passou, novo envio responde 409 <c>sandbox_quota_exceeded</c>.</summary>
    public int MaxStorageMb { get; set; } = 200;

    /// <summary>
    /// Escritas na API de integração (<c>/api/v1/integration/*</c>, fora GET e HEAD) por dia UTC por empresa de teste (I3): passou, 429
    /// <c>sandbox_quota_exceeded</c> até a virada do dia. Contador em memória, por processo (como a cota de CNPJ/CEP).
    /// </summary>
    public int IntegrationWritesPerDay { get; set; } = 5000;

    /// <summary>Endereços de convite que o super admin pode aprovar por empresa de teste (CA 14).</summary>
    public const int MaxApprovedInviteAddresses = 3;

    /// <summary>Host fixo da empresa de teste, montado no servidor (CA 5). Sem sufixo configurado: vazio (o provisionamento recusa).</summary>
    public string HostFor(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var suffix = NormalizedSuffix;
        return suffix.Length == 0 ? string.Empty : key + "." + suffix;
    }

    /// <summary>O host termina no sufixo reservado (ou é o próprio sufixo)? Empresa real nunca recebe um host assim (CA 5).</summary>
    public bool IsReservedHost(string? host)
    {
        var suffix = NormalizedSuffix;
        if (suffix.Length == 0 || string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var value = host.Trim().TrimEnd('.').ToLowerInvariant();
        return value == suffix || value.EndsWith("." + suffix, StringComparison.Ordinal);
    }

    private string NormalizedSuffix => (HostSuffix ?? string.Empty).Trim().Trim('.').ToLowerInvariant();
}
