using BemAqui.Configurator.Contracts;
using BemAqui.Production.Domain;

namespace BemAqui.Production.Application;

/// <summary>Item "Conforme contrato" pronto para gravar: texto já cortado no limite do checklist e a marca de diferença do vendido (CFG-04c).</summary>
public sealed record ContractChecklistDraft(string Text, bool Differs);

/// <summary>Os itens do memorial que cabem no checklist da etapa, e quantos ficaram de fora (CFG-04c CA 7).</summary>
public sealed record ContractChecklistFit(IReadOnlyList<ContractChecklistDraft> Items, int Dropped);

/// <summary>
/// O memorial validado de uma OS para o checklist (CFG-04c): só id, número, revisão e os itens de conferência (rótulo, valor e unidade; nunca custo, preço nem
/// cliente). Leitura pelo contrato do Configurador, pelo item do projeto que a própria OS já tem (A-4).
/// </summary>
public sealed record ContractMemorialInfo(Guid ConfigurationId, string Number, int Revision, IReadOnlyList<ValidatedMemorialCheck> Checks, bool CommercialChanged);

/// <summary>Regras puras do checklist "Conforme contrato" (CFG-04c).</summary>
public static class ContractChecklistRules
{
    /// <summary>Rótulo da seção e da marca de diferença, textos de tela.</summary>
    public const string SectionTitle = "Conforme contrato";

    public const string DiffersMark = "difere do contrato: aditivo pendente";

    /// <summary>
    /// Corta o texto no limite de 120 caracteres (com reticências) e respeita o teto de 30 itens por etapa: os itens do roteiro têm prioridade, e o que
    /// não couber é contado para o aviso (CA 7). Texto vazio é ignorado.
    /// </summary>
    public static ContractChecklistFit Fit(IReadOnlyList<ValidatedMemorialCheck> checks, int routingCount)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var room = Math.Max(0, FabricationRules.MaxChecklist - routingCount);
        var usable = checks.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToList();
        var items = usable.Take(room).Select(c => new ContractChecklistDraft(Cut(c.Text.Trim()), c.DiffersFromContract)).ToList();
        return new ContractChecklistFit(items, usable.Count - items.Count);
    }

    public static string Cut(string text) =>
        text.Length <= FabricationRules.MaxChecklistText ? text : string.Concat(text.AsSpan(0, FabricationRules.MaxChecklistText - 1).TrimEnd(), "…");

    /// <summary>A etapa que recebe a conferência: a última etapa de qualidade do roteiro (a inspeção final). Nenhuma: -1.</summary>
    public static int QualityIndex(IReadOnlyList<bool> isQualityStep)
    {
        ArgumentNullException.ThrowIfNull(isQualityStep);
        for (var i = isQualityStep.Count - 1; i >= 0; i--)
        {
            if (isQualityStep[i])
            {
                return i;
            }
        }

        return -1;
    }

    public static string DroppedNotice(int dropped, string orderNumber) =>
        $"{dropped} {(dropped == 1 ? "item" : "itens")} da especificação não {(dropped == 1 ? "coube" : "couberam")} no checklist da OS {orderNumber}.";

    public static string NoQualityNotice(string orderNumber, string memorialNumber) =>
        $"OS {orderNumber}: o roteiro não tem etapa de qualidade; a conferência do memorial {memorialNumber} não entrou no checklist.";

    public static ProductionOrderChecklistItem Row(Guid orderId, Guid stepId, int sequence, ContractChecklistDraft draft, Guid configurationId, int attempt = 1) => new()
    {
        OrderId = orderId, StepId = stepId, Sequence = sequence, Text = draft.Text, Attempt = attempt, Origin = ChecklistItemOrigin.Contract, ConfigurationId = configurationId,
        DiffersFromContract = draft.Differs,
    };
}

/// <summary>Lê o memorial validado pelo contrato do Configurador (só leitura) e os números dele para as telas (CFG-04c).</summary>
public sealed class ContractChecklistSource(IProductConfigurations configurations)
{
    public async Task<ContractMemorialInfo?> ForProjectItemAsync(Guid? projectItemId, CancellationToken cancellationToken = default)
    {
        if (projectItemId is not { } id || await configurations.ValidatedForProjectItemAsync(id, cancellationToken) is not { } memorial)
        {
            return null;
        }

        var checks = memorial.QualityChecks ?? [];
        return checks.Count == 0 ? null : new ContractMemorialInfo(memorial.ConfigurationId, memorial.Number, memorial.Revision, checks, memorial.CommercialChanged);
    }

    /// <summary>"Número (revisão N)" de cada memorial de origem; módulo desligado ou memorial desconhecido: fica de fora.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(IEnumerable<Guid?> configurationIds, CancellationToken cancellationToken = default)
    {
        var ids = configurationIds.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return (await configurations.OriginsAsync(ids, cancellationToken)).ToDictionary(o => o.Key, o => $"{o.Value.Number} (revisão {o.Value.Revision})");
    }
}
