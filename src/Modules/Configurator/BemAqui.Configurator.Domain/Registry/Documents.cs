using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Situação da revisão (mesmo ciclo da BOM e da estrutura padrão: <c>Draft</c> → <c>Released</c> → <c>Superseded</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RevisionStatus>))]
public enum RevisionStatus
{
    Draft,
    Released,
    Superseded,
}

/// <summary>Quem responde à pergunta: o Comercial (na proposta) ou a Engenharia (na visita técnica).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AnsweredBy>))]
public enum AnsweredBy
{
    Sales,
    Engineering,
}

/// <summary>"A validar" (valor novo ou mudado) ou "Validado" por quem tem <c>configurator.approve</c> (revisão E-4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ValidationStatus>))]
public enum ValidationStatus
{
    ToValidate,
    Validated,
}

/// <summary>Tipo da coluna da tabela técnica: número, texto ou item do Estoque (a célula guarda o id do item).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ColumnKind>))]
public enum ColumnKind
{
    Number,
    Text,
    Item,
}

/// <summary>Opção de uma pergunta de escolha: <see cref="Value"/> é o que entra nas fórmulas; <see cref="Label"/>, o que a tela mostra.</summary>
public sealed record OptionDoc(string Value, string Label);

/// <summary>
/// Pergunta do configurador (02-modelo-de-dados §2.1). <see cref="Id"/> é o identificador estável: o cliente manda <c>null</c> numa pergunta nova
/// ou um id que já existe na revisão; o servidor atribui os novos (revisão A-2). <see cref="DefaultValue"/> é o valor inicial em texto
/// invariável (número com ponto, opção, <c>true</c> ou <c>false</c>). <see cref="Extra"/> recebe o que o cliente mandou a mais: campo
/// desconhecido é recusado (422).
/// </summary>
public sealed record QuestionDoc(
    Guid? Id,
    string Key,
    string Label,
    QuestionKind Kind,
    string? UnitLabel,
    bool IsRequired,
    decimal? Min,
    decimal? Max,
    IReadOnlyList<OptionDoc>? Options,
    string? DefaultValue,
    string? GroupName,
    AnsweredBy AnsweredBy,
    bool IsCommercial,
    bool InSpecification,
    bool CheckOnQuality,
    string? HelpText)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// Constante técnica (decimal; <c>null</c> é "Valor não cadastrado"). A situação de validação (<see cref="ValidationStatus"/>, quando e por quem)
/// é do servidor: o que o cliente manda nesses campos é ignorado.
/// </summary>
public sealed record ConstantDoc(
    Guid? Id,
    string Key,
    string Label,
    decimal? Value,
    string? UnitLabel,
    string? Notes,
    ValidationStatus ValidationStatus = ValidationStatus.ToValidate,
    DateTimeOffset? ValidatedAt = null,
    Guid? ValidatedBy = null)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>A definição de uma revisão (<c>configurator_revisions.definition</c>). As partes das histórias seguintes entram aqui, de forma aditiva.</summary>
public sealed record DefinitionDoc(int SchemaVersion, IReadOnlyList<QuestionDoc> Questions, IReadOnlyList<ConstantDoc> Constants)
{
    /// <summary>
    /// Versão mais nova do formato do documento (o leitor aceita de <see cref="BaseSchemaVersion"/> até ela). A 2 (CFG-06) é a 1 com a seção
    /// <see cref="RoutingRules"/>: o documento sem roteiro continua gravado na 1, para o <c>definition_hash</c> de quem não usa roteiro não mudar.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>A primeira versão do formato (CFG-01b a CFG-05).</summary>
    public const int BaseSchemaVersion = 1;

    public static DefinitionDoc Empty => new(BaseSchemaVersion, [], []);

    /// <summary>A versão com que o documento é gravado: a 2 só quando usa a seção de roteiro (CFG-06).</summary>
    public static int SchemaVersionFor(DefinitionDoc doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return doc.RoutingRules.Count > 0 || doc.RoutingReference is not null ? CurrentSchemaVersion : BaseSchemaVersion;
    }

    /// <summary>Cálculos nomeados (CFG-02a): aba Cálculos.</summary>
    public IReadOnlyList<VariableDoc> Variables { get; init; } = [];

    /// <summary>Regra do Produto (CFG-02a): qual item acabado o memorial resulta.</summary>
    public ProductRuleDoc? ProductRule { get; init; }

    /// <summary>Regras de material, na ordem da tela (CFG-02a).</summary>
    public IReadOnlyList<LineDoc> Lines { get; init; } = [];

    /// <summary>Verificações que bloqueiam ou alertam (CFG-02a).</summary>
    public IReadOnlyList<CheckDoc> Checks { get; init; } = [];

    /// <summary>Cenários de teste (CFG-02b): respostas com nome e a lista esperada. Fora do <c>definition_hash</c>.</summary>
    public IReadOnlyList<ScenarioDoc> Scenarios { get; init; } = [];

    /// <summary>Regras de roteiro (CFG-06): "Quando entra" e "Horas" por letra de etapa, no máximo uma por letra.</summary>
    public IReadOnlyList<RoutingRuleDoc> RoutingRules { get; init; } = [];

    /// <summary>O roteiro de referência da aba Roteiro (CFG-06): só apoio de tela; o servidor nunca o consulta.</summary>
    public RoutingReferenceDoc? RoutingReference { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Coluna da tabela técnica: papel "Procurar por", "Até" ou "Valor" (revisão §4).</summary>
public sealed record ColumnDoc(Guid? Id, string Key, string Label, ColumnKind Kind, ColumnRole Role, string? UnitLabel)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// Tabela técnica. <see cref="Id"/> é o id estável (o mesmo em todas as revisões); <see cref="Version"/> é a versão da linha lida, que o cliente devolve
/// ao salvar a tabela. Cada linha é a lista das células na ordem das colunas, em texto invariável: número com ponto, texto normalizado (NFC) ou o id do
/// item; <c>null</c> é "Valor não cadastrado".
/// </summary>
public sealed record TableDoc(
    Guid? Id,
    uint? Version,
    string Key,
    string Name,
    TableKind Kind,
    string? Notes,
    IReadOnlyList<ColumnDoc> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}
