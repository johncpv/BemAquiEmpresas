using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Domain.Portable;

/// <summary>Cabeçalho do configurador no arquivo: o que a importação usa para criar o cadastro (CFG-02e CA 3).</summary>
public sealed record FileHeader(string? Code, string? Name, string? Description, string? ResponsibilityNotice)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// Dica de item do arquivo (só o exemplo embarcado a traz): código, nome, tipo e unidade, para a prévia mostrar o que o item é quando o tenant ainda não o
/// tem. É texto de exibição: nunca decide o casamento, que é sempre pelo código no Estoque do tenant.
/// </summary>
public sealed record FileItemHint(string? Code, string? Name, string? Type, string? Unit)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Constante técnica no arquivo: sem a situação de validação (é do servidor: o que vem de fora entra sempre "A validar").</summary>
public sealed record FileConstant(Guid? Id, string? Key, string? Label, decimal? Value, string? UnitLabel, string? Notes)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Tabela técnica no arquivo: sem a versão da linha; a célula de item guarda o <b>código</b> do item, nunca o id.</summary>
public sealed record FileTable(
    Guid? Id,
    string? Key,
    string? Name,
    TableKind Kind,
    string? Notes,
    IReadOnlyList<ColumnDoc>? Columns,
    IReadOnlyList<IReadOnlyList<string?>?>? Rows)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Regra de material no arquivo: a unidade vai pelo código da unidade, e os campos das três partes pelo tipo, versão e campos.</summary>
public sealed record FileLine
{
    public Guid? Id { get; init; }

    public string? GroupName { get; init; }

    public RulePartDoc? Item { get; init; }

    public RulePartDoc? Quantity { get; init; }

    public RulePartDoc? When { get; init; }

    public string? UnitCode { get; init; }

    public decimal? ScrapPct { get; init; }

    public Guid? ScrapConstantId { get; init; }

    public string? Notes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record FileExpected(string? ItemCode, decimal Quantity)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record FileScenario(Guid? Id, string? Name, string? Notes, IReadOnlyList<ScenarioAnswerDoc?>? Answers, IReadOnlyList<FileExpected?>? Expected)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// O arquivo do configurador (CFG-02e, revisão A-1 e A-2): a forma portátil do documento da revisão. Muda o id de item e o de unidade por código e nada
/// mais de estrutura; os ids estáveis dos elementos (pergunta, constante, cálculo, regra, tabela, cenário) ficam para a reimportação do mesmo configurador
/// preservá-los. Nunca leva custo, usuário, tenant, id de item, de unidade, da revisão ou do cadastro, nem histórico. A fórmula e a frase de regra pronta
/// não saem e, se vierem, são descartadas: o servidor gera de novo.
/// </summary>
public sealed record ConfiguratorFile
{
    public int FormatVersion { get; init; }

    public int EngineVersion { get; init; }

    public FileHeader? Configurator { get; init; }

    public IReadOnlyList<FileItemHint?>? Items { get; init; }

    public IReadOnlyList<QuestionDoc?>? Questions { get; init; }

    public IReadOnlyList<FileConstant?>? Constants { get; init; }

    public IReadOnlyList<FileTable?>? Tables { get; init; }

    public IReadOnlyList<VariableDoc?>? Variables { get; init; }

    public ProductRuleDoc? ProductRule { get; init; }

    public IReadOnlyList<FileLine?>? Lines { get; init; }

    public IReadOnlyList<CheckDoc?>? Checks { get; init; }

    public IReadOnlyList<FileScenario?>? Scenarios { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Limites e opções do arquivo (linguagem §9: o arquivo de importação tem até 2 MB).</summary>
public static class ConfiguratorFileLimits
{
    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>Profundidade máxima do JSON: o documento mais fundo (regra pronta com casos e condições) fica bem abaixo.</summary>
    public const int MaxDepth = 32;

    /// <summary>Dicas de item (só o exemplo as traz).</summary>
    public const int MaxItemHints = 200;

    /// <summary>Códigos de item diferentes que o arquivo pode citar (a leitura no Estoque é em lote).</summary>
    public const int MaxDistinctItemCodes = 5_000;

    public static readonly JsonSerializerOptions Options = Build();

    private static JsonSerializerOptions Build()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = MaxDepth,
            AllowDuplicateProperties = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
