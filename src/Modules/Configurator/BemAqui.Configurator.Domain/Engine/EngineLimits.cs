namespace BemAqui.Configurator.Domain.Engine;

/// <summary>
/// Limites do motor (03-linguagem-de-formulas §9). São constantes do código, conferidas ao salvar e ao calcular; nenhum vem de
/// configuração do tenant nem de entrada do usuário.
/// </summary>
public static class EngineLimits
{
    /// <summary>Versão da semântica do cálculo. Mudança de resultado para as mesmas entradas sobe este número (CA 30).</summary>
    public const int EngineVersion = 1;

    public const int MaxFormulaLength = 1_000;

    /// <summary>Profundidade da árvore n-ária: arestas da raiz à folha mais distante (uma folha sozinha tem 0).</summary>
    public const int MaxTreeDepth = 32;

    public const int MaxNodes = 300;

    /// <summary>Aninhamento de parênteses e de argumentos de função aceito pelo analisador (limita a pilha antes de recursar).</summary>
    public const int MaxNesting = 32;

    public const int MaxNameLength = 40;

    public const int MaxNumberLength = 30;

    public const int MaxQuestions = 100;

    public const int MaxConstants = 200;

    public const int MaxCalculations = 300;

    public const int MaxMaterialRules = 500;

    public const int MaxChecks = 100;

    /// <summary>Regras de roteiro (CFG-06): uma por letra de etapa, de A a Z.</summary>
    public const int MaxRoutingRules = 26;

    /// <summary>Teto das horas de uma etapa calculadas pela regra de roteiro (CFG-06 CA 7); acima disso vale a hora do roteiro.</summary>
    public const decimal MaxRoutingHours = 9_999m;

    public const int MaxTables = 50;

    public const int MaxColumnsPerTable = 30;

    public const int MaxRowsPerTable = 2_000;

    public const int MaxOptionsPerQuestion = 50;

    /// <summary>Células de tabela somadas na definição inteira (as 50 tabelas de 2.000 x 30 passariam de 3 milhões).</summary>
    public const int MaxCellsPerDefinition = 200_000;

    /// <summary>Bytes (UTF-8) de texto de célula, de opção e de fórmula somados na definição inteira.</summary>
    public const int MaxTextBytesPerDefinition = 4 * 1024 * 1024;

    public const int MaxTextValueLength = 200;

    /// <summary>Passos de interpretação por cálculo completo (CA 31 e 32).</summary>
    public const int MaxCalculationSteps = 200_000;

    /// <summary>O interpretador confere o <see cref="System.Threading.CancellationToken"/> a cada tantos passos (CA 33).</summary>
    public const int CancellationCheckInterval = 256;

    /// <summary>Casas da normalização numérica da versão 1 (CA 20).</summary>
    public const int NormalizationDecimals = 12;

    public const int MaxFunctionArguments = 8;
}
