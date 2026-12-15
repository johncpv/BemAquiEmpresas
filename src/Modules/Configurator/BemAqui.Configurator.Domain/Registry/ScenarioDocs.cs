using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Resposta guardada num cenário (CFG-02b): a chave da pergunta e o valor em texto invariável (número com ponto, opção, <c>true</c> ou <c>false</c>),
/// o mesmo formato do valor inicial da pergunta. A chave pode já não existir (pergunta excluída depois): o cenário continua e a tela avisa.
/// </summary>
public sealed record ScenarioAnswerDoc(string Key, string Value)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Linha da lista esperada: o item (pelo id; na exportação, pelo código) e a quantidade na unidade de estoque, com até 4 casas.</summary>
public sealed record ExpectedLineDoc(Guid ItemId, decimal Quantity)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// Cenário (CFG-02b, revisão E-3): um conjunto de respostas com nome, guardado na definição do rascunho, com a lista esperada opcional. Não entra no
/// <c>definition_hash</c>: mudar cenário não muda resultado. <see cref="Id"/> é o identificador estável (o cliente manda <c>null</c> num cenário novo).
/// </summary>
public sealed record ScenarioDoc(Guid? Id, string Name, string? Notes, IReadOnlyList<ScenarioAnswerDoc>? Answers, IReadOnlyList<ExpectedLineDoc>? Expected)
{
    /// <summary>
    /// Caso de teste (CFG-02c): o cenário promovido, que entra na trava da liberação. Os quatro campos de caso são do servidor: o que o cliente manda nesses
    /// campos é descartado e o valor gravado volta (só "Promover", "Voltar a cenário" e "Gravar o resultado atual" os mudam).
    /// </summary>
    public bool IsTestCase { get; init; }

    /// <summary>O resultado esperado completo (produto, linhas e pendências) que uma pessoa conferiu. Nunca leva custo.</summary>
    public CaseExpectationDoc? TestExpected { get; init; }

    public Guid? CheckedBy { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Linha do resultado esperado de um caso: o item (pelo id), a quantidade na unidade de estoque (4 casas; <c>null</c> quando é pendência) e o tipo da pendência.</summary>
public sealed record CaseLineDoc(Guid ItemId, decimal? Quantity, PendingKind Pending);

/// <summary>
/// Resultado esperado de um caso (CFG-02c CA 1 e 5): o item do produto (ou a pendência dele), as linhas por item e quantas pendências sem item definido
/// (que não casam com nenhuma linha) o resultado tem. A pendência esperada é parte legítima do resultado (D-24).
/// </summary>
public sealed record CaseExpectationDoc(Guid? ProductItemId, PendingKind ProductPending, IReadOnlyList<CaseLineDoc> Lines, int UnidentifiedPending);
