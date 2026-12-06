namespace BemAqui.Production.Application;

/// <summary>Linha da BOM liberada da OS de origem com item fabricado, como a prévia mostra (CFG-05b B-1). Quantidades na unidade de estoque.</summary>
public sealed record ComponentOrderCandidate(
    Guid BomLineId, Guid ItemId, string ItemCode, string ItemName, string UnitCode, decimal Required, decimal Covered, decimal Available, decimal Shortage,
    decimal InComponentOrders, IReadOnlyList<ComponentOrderRef> ExistingOrders, decimal Suggested, decimal MaxQuantity, bool HasStandardStructure);

/// <summary>OS do conjunto já ligada à OS de origem para o item (B-1 e B-4).</summary>
public sealed record ComponentOrderRef(Guid Id, string Number, decimal Quantity, string Status);

/// <summary>Prévia "Gerar OS dos conjuntos" (B-1): a OS de origem, se a BOM está liberada e as linhas de itens fabricados.</summary>
public sealed record ComponentOrderPreview(Guid OrderId, string OrderNumber, bool BomReleased, int? BomRevision, IReadOnlyList<ComponentOrderCandidate> Lines);

/// <summary>Linha pedida: só o id da linha da BOM liberada e a quantidade; o item vem da BOM no servidor (B-11).</summary>
public sealed record ComponentOrderLineInput(Guid BomLineId, decimal Quantity);

/// <summary>"Gerar N OS" (B-2) ou "Gerar o complemento" (B-4, <c>Complement</c>).</summary>
public sealed record ComponentOrderGenerateInput(IReadOnlyList<ComponentOrderLineInput>? Lines, bool Complement = false);

public sealed record ComponentOrderGenerated(int Count, IReadOnlyList<ComponentOrderRef> Orders);

/// <summary>OS do conjunto no bloco "OS dos conjuntos" da OS de origem (B-5): situação, etapa atual e a previsão de término.</summary>
public sealed record ComponentOrderRow(
    Guid Id, string Number, Guid? ProductId, string? ProductCode, string? ProductName, decimal Quantity, string Status, IReadOnlyList<string> Codes, int CurrentStepIndex,
    string? CurrentStepName, DateOnly? ForecastEnd, string? NoForecastReason, bool LateForParent, short Seq);

/// <summary>
/// Bloco "OS dos conjuntos" (B-5 e B-6): as OS dos conjuntos ligadas a esta OS, quantas linhas da BOM liberada são de item fabricado (sem nenhuma, o
/// botão "Gerar OS dos conjuntos" não aparece, B-10) e, na OS do conjunto, a OS de origem.
/// </summary>
public sealed record ComponentOrdersView(
    Guid OrderId, Guid? ParentOrderId, string? ParentOrderNumber, bool BomReleased, int FabricatedLines, IReadOnlyList<ComponentOrderRow> Orders, int OpenOrders, int Depth);

/// <summary>Regras da OS do conjunto sem banco (CFG-05b B-1, B-4 e B-11).</summary>
public static class ComponentOrderRules
{
    /// <summary>Folga acima da necessidade (decisão 8 do PO, ADR 0061: fixa nesta versão).</summary>
    public const decimal Tolerance = 0.20m;

    /// <summary>Níveis de OS de conjunto (o mesmo limite das estruturas, <c>StandardBomRules.MaxDepth</c>).</summary>
    public const int MaxDepth = 5;

    private const int Decimals = 4;

    /// <summary>O que falta: necessidade − (reservado + baixado) − disponível livre no estoque, nunca negativo.</summary>
    public static decimal Shortage(decimal required, decimal covered, decimal available) =>
        Math.Round(Math.Max(required - Math.Max(covered, 0m) - Math.Max(available, 0m), 0m), Decimals, MidpointRounding.AwayFromZero);

    /// <summary>Quantidade sugerida (B-1): o que falta menos o que já está em OS do conjunto aberta para esta OS.</summary>
    public static decimal Suggested(decimal shortage, decimal inComponentOrders) =>
        Math.Round(Math.Max(shortage - Math.Max(inComponentOrders, 0m), 0m), Decimals, MidpointRounding.AwayFromZero);

    /// <summary>Máximo aceito (B-11): necessidade + 20%, menos o que já está em OS do conjunto aberta (o complemento só completa).</summary>
    public static decimal MaxQuantity(decimal required, decimal inComponentOrders) =>
        Math.Round(Math.Max(required * (1m + Tolerance) - Math.Max(inComponentOrders, 0m), 0m), Decimals, MidpointRounding.AwayFromZero);

    /// <summary>Mensagem do 422 da quantidade (B-11).</summary>
    public static string TooMuch(decimal max, string unit) =>
        max <= 0m
            ? "As OS dos conjuntos já cobrem a necessidade desta OS (mais 20%)."
            : $"Informe até {max.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} {unit} (a necessidade da OS mais 20%).";

    /// <summary>Próximo número da geração (B-4): 1 na primeira, o maior + 1 no complemento.</summary>
    public static short NextSeq(IEnumerable<short> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var list = existing.ToList();
        return (short)(list.Count == 0 ? 1 : list.Max() + 1);
    }

    /// <summary>
    /// Parte do custo do conjunto concluído que ainda não chegou ao projeto ("Em conjuntos", ADR 0061 §4): 1 − baixado na OS de origem ÷ produzido,
    /// entre 0 e 1.
    /// </summary>
    public static decimal PendingShare(decimal produced, decimal issuedToParent) =>
        produced <= 0m ? 0m : Math.Clamp((produced - Math.Max(issuedToParent, 0m)) / produced, 0m, 1m);

    /// <summary>"Conjunto da OS-…" (lista, Kanban e resumo do projeto, ADR 0061 §5).</summary>
    public static string ParentLabel(string parentNumber) => $"Conjunto da {parentNumber}";
}
