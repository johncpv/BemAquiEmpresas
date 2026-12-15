using System.Security.Cryptography;
using System.Text;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>Tipos de liberação para produção (ADR 0064): a cobrança real pelo banco e a emissão com valor fiscal.</summary>
public static class ProductionReleaseKinds
{
    public const string Bank = "bank";
    public const string Fiscal = "fiscal";

    public static readonly IReadOnlyList<string> All = [Bank, Fiscal];

    public static bool IsKnown(string? kind) => kind is Bank or Fiscal;

    /// <summary>Nome na tela ("cobrança real" e "emissão com valor fiscal").</summary>
    public static string Label(string kind) => kind == Fiscal ? "emissão com valor fiscal" : "cobrança real";
}

/// <summary>Uma pré-condição da liberação (ADR 0064 §2): o que se confere, se está atendida e, se não, o que fazer. Sem segredo.</summary>
public sealed record ProductionReleaseCheck(string Code, string Label, bool Ok, string? Detail = null);

/// <summary>Um fato da evidência fotografada no pedido (ex.: "Ambiente" = "Produção"), já em texto para a tela. Sem segredo.</summary>
public sealed record ProductionReleaseFact(string Label, string Value);

/// <summary>
/// Evidência da liberação (ADR 0064 §3), calculada agora no banco do tenant pelo módulo dono: as pré-condições, os fatos para o super admin conferir e a
/// impressão digital da credencial e do certificado. Nunca leva segredo (client secret, certificado, chave, senha, token, chave do Emissor).
/// </summary>
public sealed record ProductionReleaseEvidence(
    string Kind,
    Guid? SubjectId,
    string SubjectName,
    IReadOnlyList<ProductionReleaseCheck> Checks,
    IReadOnlyList<ProductionReleaseFact> Facts,
    string Fingerprint)
{
    public bool Ready => Checks.Count > 0 && Checks.All(c => c.Ok);

    /// <summary>SHA-256 (hex minúsculo) das partes, separadas por <c>|</c>: muda quando a credencial, o certificado ou a configuração mudam.</summary>
    public static string FingerprintOf(params string?[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts.Select(p => p ?? string.Empty)))));
}

/// <summary>
/// Quem calcula, dentro do banco do tenant, a evidência de uma liberação (ADR 0064 §2). A plataforma não lê tabela de tenant: o Financeiro implementa
/// o banco e o Fiscal implementa a nota; a plataforma chama no escopo do tenant (<see cref="Tenancy.ITenantScopeFactory"/>) para conferir antes de aprovar.
/// Só leitura e sem depender de quem está logado (a plataforma chama com a sessão do super admin).
/// </summary>
public interface IProductionReleaseEvidenceSource
{
    string Kind { get; }

    /// <summary>Evidência de agora para a conta ou integração <paramref name="subjectId"/> (nula no fiscal); nula quando não há o que liberar.</summary>
    Task<ProductionReleaseEvidence?> CollectAsync(Guid? subjectId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Documento que o módulo dono fotografa no momento do pedido (LIB-02 CA 3): no fiscal, o PDF "Baixar para a contadora". Roda no escopo do tenant, na
/// requisição de quem pede; a plataforma guarda o arquivo com o pedido e o super admin baixa na fila.
/// </summary>
public interface IProductionReleaseDocumentSource
{
    string Kind { get; }

    /// <summary>Nome do arquivo para o download (ex.: <c>configuracao-fiscal-para-a-contadora.pdf</c>).</summary>
    string FileName { get; }

    Task<byte[]> RenderAsync(CancellationToken cancellationToken = default);
}

/// <summary>Códigos de pré-condição que os dois lados (módulo dono e plataforma) precisam conhecer.</summary>
public static class ProductionReleaseCheckCodes
{
    /// <summary>"Testar conexão" nas últimas 24 horas: conferido só no pedido (a aprovação pode vir um dia depois).</summary>
    public const string TestRecent = "test_recent";
}
