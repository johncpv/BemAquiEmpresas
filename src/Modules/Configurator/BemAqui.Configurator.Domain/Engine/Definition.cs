using System.Text.Json.Serialization;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Tipo estático de uma fórmula (03 §2). <see cref="Any"/> é o do <c>CONSULTAR</c> e o de uma fórmula que já tem erro: combina com qualquer outro.</summary>
public enum FormulaType
{
    Number,
    Text,
    Logical,
    Item,
    Any,
}

#pragma warning disable CA1720 // Os nomes são os do documento da definição (02-modelo-de-dados §2.1)
[JsonConverter(typeof(JsonStringEnumConverter<QuestionKind>))]
public enum QuestionKind
{
    Integer,
    Decimal,
    Option,
    Boolean,
}
#pragma warning restore CA1720

/// <summary>Pergunta. Número e opção entram nas fórmulas como número e texto; sim ou não, como lógico.</summary>
public sealed record QuestionDef(
    string Key,
    QuestionKind Kind,
    bool IsRequired = true,
    decimal? Min = null,
    decimal? Max = null,
    IReadOnlyList<string>? Options = null)
{
    public FormulaType Type => Kind switch
    {
        QuestionKind.Option => FormulaType.Text,
        QuestionKind.Boolean => FormulaType.Logical,
        _ => FormulaType.Number,
    };
}

/// <summary>Constante técnica: número editável; <c>null</c> é "Valor não cadastrado" (estado A definir).</summary>
public sealed record ConstantDef(string Key, decimal? Value);

[JsonConverter(typeof(JsonStringEnumConverter<TableKind>))]
public enum TableKind
{
    /// <summary>Procura pela combinação exata das colunas "Procurar por" (<c>BUSCAR</c>).</summary>
    Exact,

    /// <summary>Primeira linha cujo limite "até" é maior ou igual ao valor (<c>BUSCAR_FAIXA</c>).</summary>
    Range,
}

[JsonConverter(typeof(JsonStringEnumConverter<ColumnRole>))]
public enum ColumnRole
{
    /// <summary>"Procurar por": coluna da chave composta de uma tabela exata.</summary>
    Lookup,

    /// <summary>Coluna de resultado.</summary>
    Value,

    /// <summary>Coluna "até" da tabela por faixa (número, crescente).</summary>
    Upto,
}

/// <summary>Coluna de tabela. <see cref="Type"/> é Number, Text ou Item (o código do item no Estoque, em texto).</summary>
public sealed record ColumnDef(string Key, ColumnRole Role, FormulaType Type);

public enum CellKind
{
    Empty,
    Number,
    Text,
}

/// <summary>Célula de uma tabela técnica. Vazia é "Valor não cadastrado" quando a fórmula a lê.</summary>
public readonly record struct TableCell(CellKind Kind, decimal Number, string? Text)
{
    public static TableCell Empty => new(CellKind.Empty, 0m, null);

    public static TableCell Of(decimal number) => new(CellKind.Number, number, null);

    public static TableCell Of(string text) => new(CellKind.Text, 0m, text ?? throw new ArgumentNullException(nameof(text)));
}

public sealed record TableDef(string Key, TableKind Kind, IReadOnlyList<ColumnDef> Columns, IReadOnlyList<IReadOnlyList<TableCell>> Rows);

/// <summary>Cálculo nomeado. <see cref="Expected"/> (opcional) é o tipo que o lugar de uso exige; sem ele o tipo vem da fórmula.</summary>
public sealed record CalculationDef(string Key, string Formula, FormulaType? Expected = null);

/// <summary>Regra do produto: a fórmula resulta num item (ou em "Depende da Engenharia").</summary>
public sealed record ProductRuleDef(string Formula);

/// <summary>
/// Regra de material (03 §8.3): "qual item", "quanto" e "quando entra" (condição ausente = sempre). <see cref="UnitId"/> é a unidade da
/// quantidade (ausente = a unidade de estoque do item); <see cref="Scrap"/> é a perda em % (número de 0 a 100, em fórmula; ausente = 0).
/// </summary>
public sealed record MaterialRuleDef(
    Guid Id,
    string Item,
    string Quantity,
    string? Condition = null,
    string? Scrap = null,
    string? Group = null,
    Guid? UnitId = null);

[JsonConverter(typeof(JsonStringEnumConverter<CheckSeverity>))]
public enum CheckSeverity
{
    /// <summary>Bloqueia (o vendedor lê "Não pode seguir").</summary>
    Block,

    /// <summary>Só alerta.</summary>
    Warn,
}

/// <summary>Verificação: fórmula lógica; falsa, mostra a mensagem (aceita <c>{chave}</c> de valor do configurador, só troca de texto).</summary>
public sealed record CheckDef(Guid Id, string Formula, CheckSeverity Severity, string Message);

/// <summary>
/// Regra de roteiro (CFG-06): pela letra da etapa, "Quando entra" (lógico; ausente = sempre) e "Horas" (número; ausente = as horas do roteiro). O motor
/// só calcula; quem aplica as proteções (etapa de qualidade, limites) é a aplicação, com as etapas que a Produção passa.
/// </summary>
public sealed record RoutingRuleDef(Guid Id, string Code, string? Condition = null, string? Hours = null);

/// <summary>A definição que o motor recebe para conferir e calcular. Nesta história é montada em memória (CFG-01b grava e carrega).</summary>
public sealed record ConfiguratorDefinition
{
    public IReadOnlyList<QuestionDef> Questions { get; init; } = [];

    public IReadOnlyList<ConstantDef> Constants { get; init; } = [];

    public IReadOnlyList<TableDef> Tables { get; init; } = [];

    public IReadOnlyList<CalculationDef> Calculations { get; init; } = [];

    public ProductRuleDef? Product { get; init; }

    public IReadOnlyList<MaterialRuleDef> Rules { get; init; } = [];

    public IReadOnlyList<CheckDef> Checks { get; init; } = [];

    /// <summary>Regras de roteiro (CFG-06), fora do hash do resultado.</summary>
    public IReadOnlyList<RoutingRuleDef> Routing { get; init; } = [];
}

/// <summary>Item do Estoque como o motor o vê: id, código, se está ativo e a unidade de estoque.</summary>
public sealed record ItemInfo(Guid Id, string Code, bool IsActive, Guid StockUnitId);

/// <summary>Porta de existência de item (CA 16). A <c>Application</c> a implementa sobre o <c>Inventory.Contracts</c>; o motor não conhece banco.</summary>
public interface IItemLookup
{
    /// <summary>O item pelo código exato, ou <c>null</c> se não existe.</summary>
    ItemInfo? Find(string code);
}

/// <summary>Porta de conversão de unidade (CA 27, revisão M-3), implementada pela <c>Application</c> sobre o <c>Inventory.Contracts</c>.</summary>
public interface IUnitConverter
{
    /// <summary>Converte a quantidade do item de uma unidade para outra; <c>null</c> se não há conversão cadastrada.</summary>
    decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId);
}

public enum LocationKind
{
    Definition,
    Question,
    Constant,
    Table,
    Calculation,
    ProductRule,
    MaterialRule,
    Check,
    RoutingRule,
}

/// <summary>Onde está um erro: qual cálculo, linha ou verificação, e em qual campo da regra.</summary>
public sealed record FormulaLocation(LocationKind Kind, string? Key = null, Guid? Id = null, string? Field = null)
{
    public override string ToString()
    {
        var what = Kind switch
        {
            LocationKind.Question => $"pergunta '{Key}'",
            LocationKind.Constant => $"constante técnica '{Key}'",
            LocationKind.Table => $"tabela '{Key}'",
            LocationKind.Calculation => $"cálculo '{Key}'",
            LocationKind.ProductRule => "regra do produto",
            LocationKind.MaterialRule => $"regra de material {Id}",
            LocationKind.Check => $"verificação {Id}",
            LocationKind.RoutingRule => $"regra de roteiro da etapa {Key}",
            _ => "definição",
        };
        return Field is null ? what : $"{what} ({Field})";
    }
}

/// <summary>Um erro ou aviso da conferência, com a regra e o trecho do texto (início inclusivo, fim exclusivo).</summary>
public sealed record DefinitionIssue(string Code, string Message, FormulaLocation Location, int Start, int End, bool IsWarning = false)
{
    /// <summary>Regras de material envolvidas, quando o erro cita mais de uma (<c>scrap_mismatch</c>).</summary>
    public IReadOnlyList<Guid> RelatedRules { get; init; } = [];
}

/// <summary>Opções da conferência: <see cref="ForRelease"/> liga as regras que só a liberação exige (item inativo e perda divergente).</summary>
public sealed record CheckOptions(bool ForRelease = false);
