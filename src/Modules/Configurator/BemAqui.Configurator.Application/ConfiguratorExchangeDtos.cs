using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Portable;

namespace BemAqui.Configurator.Application;

/// <summary>
/// O que se manda para a prévia e para a importação (CFG-02e CA 3 a 6): o texto do arquivo (<see cref="File"/>) ou a chave de um exemplo embarcado
/// (<see cref="SampleKey"/>), nunca os dois. O texto vai inteiro como texto, para o servidor conferir o tamanho e calcular o hash dos bytes que recebeu.
/// <see cref="Code"/> e <see cref="Name"/> trocam os do arquivo ao criar um configurador novo; <see cref="Mappings"/> são os itens que a pessoa escolheu
/// ("Usar itens meus"). Campo desconhecido é recusado.
/// </summary>
public sealed record ImportInput(string? File, string? SampleKey, string? Code, string? Name, IReadOnlyList<ItemMapping>? Mappings)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Um item do arquivo (pelo código) casado à mão com um item do Estoque do tenant (pelo id, que o servidor confere).</summary>
public sealed record ItemMapping(string? Code, Guid ItemId);

/// <summary>Quantos elementos de cada tipo o arquivo cria.</summary>
public sealed record ImportCounts(int Questions, int Constants, int Tables, int Calculations, int Rules, int Checks, int Scenarios);

/// <summary>Item citado no arquivo e como ele se encontra no Estoque; <see cref="Uses"/> traz onde ficou sem item (regra, célula de tabela, cenário).</summary>
public sealed record ImportItemView(string Code, string? Name, string? Type, string? Unit, ItemSituation Situation, string? MatchedName, IReadOnlyList<ItemUse> Uses);

/// <summary>Problema de conteúdo achado pelo mesmo validador do salvar: <see cref="Path"/> é o lugar no arquivo (<c>questions[2].label</c>).</summary>
public sealed record ImportProblem(string Path, string Message);

/// <summary>
/// A prévia da importação: o que será criado, os itens (casados, escolhidos, não encontrados) e os problemas. <see cref="CanImport"/> é falso enquanto houver
/// problema ou, ao criar um configurador novo, enquanto o código estiver em uso. Nada é gravado até a pessoa confirmar com "Importar".
/// </summary>
public sealed record ImportPreview(
    string Source,
    string? SampleKey,
    string FileHash,
    int FormatVersion,
    int EngineVersion,
    string? ConfiguratorCode,
    string? ConfiguratorName,
    string? Description,
    string? SuggestedCode,
    bool CodeAvailable,
    ImportCounts Counts,
    IReadOnlyList<ImportItemView> Items,
    int RulesWithErrors,
    bool CanImport,
    bool KeyLocked,
    IReadOnlyList<ImportProblem> Problems);

/// <summary>Resultado da importação: o configurador e a revisão em rascunho que nasceram, e quantas regras ficaram "Com erro" a corrigir.</summary>
public sealed record ImportResult(Guid ConfiguratorId, Guid RevisionId, int Revision, bool IsSample, int RulesWithErrors, int ItemsNotFound, string FileHash);

/// <summary>Um exemplo embarcado no produto (CFG-02e CA 12 e 13).</summary>
public sealed record SampleInfo(string Key, string Name, string Explanation, string SuggestedCode);

/// <summary>O arquivo exportado: os bytes, o nome sugerido e o hash (SHA-256) que a auditoria guarda.</summary>
public sealed record ExportedFile(byte[] Content, string FileName, string Hash);
