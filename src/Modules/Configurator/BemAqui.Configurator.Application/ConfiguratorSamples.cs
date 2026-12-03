using System.Reflection;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Exemplos embarcados no produto (CFG-02e CA 12 a 16): arquivos do configurador, genéricos e fictícios, lidos do próprio assembly. Nada é seed: o tenant só
/// recebe o que a pessoa escolher importar. Mais exemplos entram aqui, um arquivo e uma linha, sem mudar o resto.
/// </summary>
public static class ConfiguratorSamples
{
    public const string PortaoKey = "portao-sob-medida";

    private static readonly SampleInfo[] Catalog =
    [
        new(PortaoKey, "Portão sob medida",
            "Um exemplo fictício para aprender: perguntas de largura, altura e abertura; motor escolhido pelo peso; trilho por comprimento. Não é regra de engenharia de ninguém.",
            "EXEMPLO-PORTAO"),
    ];

    public static IReadOnlyList<SampleInfo> All => Catalog;

    public static SampleInfo? Find(string? key) => Catalog.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));

    /// <summary>Os bytes do arquivo do exemplo, ou <c>null</c> se a chave não é de um exemplo (a chave nunca vira caminho: só procura na lista).</summary>
    public static byte[]? Read(string? key)
    {
        if (Find(key) is not { } sample)
        {
            return null;
        }

        using var stream = typeof(ConfiguratorSamples).Assembly.GetManifestResourceStream($"Samples.{sample.Key}.json");
        if (stream is null)
        {
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
