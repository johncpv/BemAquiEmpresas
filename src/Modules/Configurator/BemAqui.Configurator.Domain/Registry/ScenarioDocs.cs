using System.Text.Json;
using System.Text.Json.Serialization;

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
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}
