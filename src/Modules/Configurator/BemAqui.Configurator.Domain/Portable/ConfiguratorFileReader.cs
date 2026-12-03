using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Portable;

/// <summary>Por que o arquivo foi recusado: código estável, mensagem em português e, quando há, o lugar (caminho no JSON e linha e coluna).</summary>
public sealed record FileRefusal(string Code, string Message, string? Location = null);

/// <summary>Resultado da leitura: o arquivo já convertido para a versão atual, ou a recusa.</summary>
public sealed record FileReadResult(ConfiguratorFile? File, FileRefusal? Refusal)
{
    public bool IsSuccess => File is not null;
}

/// <summary>
/// Versões do formato do arquivo (<see cref="ConfiguratorFile.FormatVersion"/>): <see cref="Current"/> é a que o servidor grava; as anteriores são
/// aceitas e convertidas, uma a uma, pelos passos de <see cref="FileUpgrader"/> (CFG-02e CA 11). Arquivo de versão mais nova é recusado.
/// </summary>
public static class FileFormat
{
    public const int Current = 1;

    public const int Oldest = 1;
}

/// <summary>
/// Conversor de versão do formato: cada passo leva a versão N para a N + 1 sobre o JSON (antes de virar objeto), então um campo renomeado ou movido numa
/// versão futura se resolve aqui e o resto do código só conhece a versão atual. <see cref="Default"/> não tem passos, porque só existe a versão 1.
/// </summary>
public sealed class FileUpgrader
{
    private readonly IReadOnlyDictionary<int, Action<JsonObject>> _steps;

    private FileUpgrader(int current, int oldest, IReadOnlyDictionary<int, Action<JsonObject>> steps)
    {
        Current = current;
        Oldest = oldest;
        _steps = steps;
    }

    public static FileUpgrader Default { get; } = new(FileFormat.Current, FileFormat.Oldest, new Dictionary<int, Action<JsonObject>>());

    public int Current { get; }

    public int Oldest { get; }

    /// <summary>Conversor de laboratório (a prova da conversão, sem esperar a versão 2): <paramref name="steps"/> leva da versão da chave à seguinte.</summary>
    public static FileUpgrader Of(int current, int oldest, IReadOnlyDictionary<int, Action<JsonObject>> steps) =>
        new(current, oldest, steps ?? throw new ArgumentNullException(nameof(steps)));

    /// <summary>Leva o objeto da versão <paramref name="from"/> até a atual e grava <c>formatVersion</c> nela. Falta de passo é defeito do produto, não do arquivo.</summary>
    public void Upgrade(JsonObject root, int from)
    {
        ArgumentNullException.ThrowIfNull(root);
        for (var version = from; version < Current; version++)
        {
            if (!_steps.TryGetValue(version, out var step))
            {
                throw new InvalidOperationException($"Falta o passo de conversão da versão {version} do formato do arquivo.");
            }

            step(root);
            root["formatVersion"] = version + 1;
        }
    }
}

/// <summary>
/// Leitura do arquivo do configurador (CFG-02e CA 9 a 11). Entrada hostil: confere o teto de tamanho, que é JSON (e não planilha, ZIP ou XML com a extensão
/// trocada), a profundidade, a chave repetida e a versão antes de montar qualquer objeto, e só então desserializa. Nada é gravado aqui.
/// </summary>
public static class ConfiguratorFileReader
{
    public const string FormatMessage = "Este arquivo não é um arquivo do configurador. Use um arquivo exportado pelo BemAqui, em JSON.";

    public static FileReadResult Read(ReadOnlyMemory<byte> bytes, FileUpgrader? upgrader = null)
    {
        upgrader ??= FileUpgrader.Default;
        if (bytes.Length > ConfiguratorFileLimits.MaxBytes)
        {
            return Refuse("file_too_large", "O arquivo passa de 2 MB. Um arquivo do configurador é menor que isso.");
        }

        ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
        var offset = bytes.Span.StartsWith(bom) ? bom.Length : 0;
        var span = bytes.Span[offset..];

        // Só JSON de objeto: a primeira marca que não é espaço precisa ser "{". Planilha (xlsx é ZIP, "PK"), XML ("<") e binário caem aqui, qualquer que seja a extensão.
        ReadOnlySpan<byte> blanks = [0x20, 0x09, 0x0D, 0x0A];
        var first = span.IndexOfAnyExcept(blanks);
        if (first < 0 || span[first] != (byte)'{')
        {
            return Refuse("not_json", FormatMessage);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes[offset..], new JsonDocumentOptions
            {
                MaxDepth = ConfiguratorFileLimits.MaxDepth,
                AllowDuplicateProperties = false,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException ex)
        {
            return Refuse(Classify(ex), Describe(ex), Position(ex));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Refuse("not_json", FormatMessage);
            }

            if (!TryInt(root, "formatVersion", out var format))
            {
                return Refuse("format_version", "O arquivo não informa a versão do formato (formatVersion).", "$.formatVersion");
            }

            if (format > upgrader.Current)
            {
                return Refuse("newer_version", "Este arquivo é de uma versão mais nova do sistema. Atualize o BemAqui para importá-lo.", "$.formatVersion");
            }

            if (format < upgrader.Oldest)
            {
                return Refuse("format_version", "A versão do formato deste arquivo não é aceita.", "$.formatVersion");
            }

            if (!TryInt(root, "engineVersion", out var engine) || engine < 1)
            {
                return Refuse("engine_version", "O arquivo não informa a versão do motor de cálculo (engineVersion).", "$.engineVersion");
            }

            if (engine > EngineLimits.EngineVersion)
            {
                return Refuse("newer_version", "Este arquivo é de uma versão mais nova do sistema. Atualize o BemAqui para importá-lo.", "$.engineVersion");
            }

            try
            {
                var element = root;
                if (format < upgrader.Current)
                {
                    var node = JsonNode.Parse(root.GetRawText(), documentOptions: new JsonDocumentOptions { MaxDepth = ConfiguratorFileLimits.MaxDepth, AllowDuplicateProperties = false })!.AsObject();
                    upgrader.Upgrade(node, format);
                    using var upgraded = JsonDocument.Parse(node.ToJsonString());
                    return Build(upgraded.RootElement);
                }

                return Build(element);
            }
            catch (JsonException ex)
            {
                return Refuse("invalid_file", Describe(ex), ex.Path is { } at ? at : Position(ex));
            }
        }
    }

    private static FileReadResult Build(JsonElement element)
    {
        var file = element.Deserialize<ConfiguratorFile>(ConfiguratorFileLimits.Options);
        return file is null ? Refuse("not_json", FormatMessage) : new FileReadResult(file, null);
    }

    private static bool TryInt(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    private static FileReadResult Refuse(string code, string message, string? location = null) => new(null, new FileRefusal(code, message, location));

    private static string Classify(JsonException ex)
    {
        var message = ex.Message;
        if (message.Contains("depth", StringComparison.OrdinalIgnoreCase))
        {
            return "too_deep";
        }

        return message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ? "duplicate_key" : "invalid_json";
    }

    private static string Describe(JsonException ex) => Classify(ex) switch
    {
        "too_deep" => $"O arquivo tem mais de {ConfiguratorFileLimits.MaxDepth} níveis de profundidade.",
        "duplicate_key" => "O arquivo tem uma chave repetida no mesmo objeto.",
        _ => "O arquivo não é um JSON válido ou tem um campo no formato errado.",
    };

    private static string? Position(JsonException ex) =>
        ex.LineNumber is { } line && ex.BytePositionInLine is { } column ? $"linha {line + 1}, coluna {column + 1}" : null;
}
