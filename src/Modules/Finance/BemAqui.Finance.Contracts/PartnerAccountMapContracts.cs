using System.Text.Json.Serialization;

namespace BemAqui.Finance.Contracts;

/// <summary>Caminho da API de integração por onde a linha chega (INT-13 CA 1): cada um tem o seu mapa e a sua regra de conta.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartnerMapPath>))]
public enum PartnerMapPath
{
    /// <summary>Título a receber (INT-08a): conta de receita ou transitória.</summary>
    Receivable,

    /// <summary>Lote de liquidação (INT-14a): só contas do grupo Fora da DRE (CA 4).</summary>
    Settlement,

    /// <summary>Fechamento de competência (INT-09a): só contas de resultado (CA 4).</summary>
    Closing,
}

/// <summary>Tipos de linha que cada caminho aceita (ADR 0058 §10 a §12; plano §4): o mapa só tem linhas para eles.</summary>
public static class PartnerLineTypes
{
    public static readonly IReadOnlyDictionary<PartnerMapPath, IReadOnlyList<string>> ByPath = new Dictionary<PartnerMapPath, IReadOnlyList<string>>
    {
        [PartnerMapPath.Receivable] = ["receita_propria", "repasse_terceiros"],
        [PartnerMapPath.Settlement] = ["recebimento", "adiantamento_cliente", "repasse_terceiros", "taxa_gateway", "ajuste"],
        [PartnerMapPath.Closing] = ["receita", "deducao_imposto", "custo_repasse", "taxa", "ajuste"],
    };

    public static bool IsKnown(PartnerMapPath path, string? type) => type is not null && ByPath.TryGetValue(path, out var types) && types.Contains(type);
}

/// <summary>Uma linha a traduzir: caminho, tipo e categoria opcional (a do parceiro, minúsculas e <c>_</c>).</summary>
public sealed record PartnerLineKey(PartnerMapPath Path, string Type, string? Category);

/// <summary>Conta e centro de custo que valem para a linha; o centro vem do mapa da linha ou, sem ele, do padrão do aplicativo.</summary>
public sealed record ResolvedPartnerLine(PartnerLineKey Key, Guid AccountId, Guid? CostCenterId);

/// <summary>
/// Consulta do mapa de contas do aplicativo (INT-13), usada pelos caminhos Título, Liquidação e Fechamento (INT-08a, INT-14a, INT-09a). Falha com 422
/// <c>account_mapping_missing</c> (com as chaves em <c>keys</c>) ou <c>unknown_account_key</c> (com <c>accountKeys</c>) e registra o que faltou como pendente na
/// tela, mesmo que a requisição seja recusada (por SQL próprio, sem <c>SaveChanges</c> no contexto do chamador); o que já entrou nunca é reclassificado (CA 7).
/// <para>O <c>clientId</c> vem sempre da concessão do token do aplicativo, nunca do corpo da requisição. Tipo fora do caminho, categoria ou chave fora do formato
/// e excesso de linhas ou chaves por chamada são recusados (422 <c>validation</c>) sem gravar pendência; há no máximo 200 pendências por aplicativo.</para>
/// </summary>
public interface IPartnerAccountMap
{
    /// <summary>Resolve todas as linhas de uma vez: a linha vale pelo mapa da categoria; sem ele, pelo do tipo (CA 2); sem nenhum, a recusa lista todas as chaves faltantes (CA 3).</summary>
    Task<SharedKernel.Result<IReadOnlyList<ResolvedPartnerLine>>> ResolveLinesAsync(string clientId, IReadOnlyCollection<PartnerLineKey> lines, CancellationToken cancellationToken = default);

    /// <summary>Conta financeira ligada a cada chave de conta (CA 6b); chave sem conta (ou com conta inativa): 422 <c>unknown_account_key</c> com todas as faltantes.</summary>
    Task<SharedKernel.Result<IReadOnlyDictionary<string, Guid>>> ResolveAccountKeysAsync(string clientId, IReadOnlyCollection<string> accountKeys, CancellationToken cancellationToken = default);

    /// <summary>Centro de custo padrão do aplicativo (CA 6), que recebe a linha sem contrato; null enquanto não definido.</summary>
    Task<Guid?> DefaultCostCenterAsync(string clientId, CancellationToken cancellationToken = default);
}
