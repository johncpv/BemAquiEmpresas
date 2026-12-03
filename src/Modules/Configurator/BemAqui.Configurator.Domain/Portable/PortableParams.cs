using System.Text.Json;
using System.Text.Json.Nodes;

namespace BemAqui.Configurator.Domain.Portable;

/// <summary>
/// Os campos de uma regra pronta (<c>ruleParams</c>) entre o documento e o arquivo. Só três nomes de campo carregam referência, sempre como texto:
/// <c>item</c> (o id do item no documento, o código no arquivo), <c>ref</c> (id estável de pergunta, constante ou cálculo) e <c>table</c> (id estável da
/// tabela). O resto passa como está e é conferido depois pelo gerador do tipo, que recusa campo desconhecido e valor fora da forma.
/// </summary>
public static class PortableParams
{
    private const int MaxDepth = 40;

    /// <summary>Documento para arquivo: o id do item vira código (vazio se o item não existe mais). Os ids estáveis ficam.</summary>
    public static JsonElement ToFile(JsonElement parameters, Func<Guid, string?> itemCode) =>
        Rewrite(parameters, (name, value) => name == "item" && Guid.TryParse(value, out var id) ? itemCode(id) ?? string.Empty : null);

    /// <summary>
    /// Arquivo para documento: o código vira o id do item de <paramref name="itemId"/> (<c>null</c> = sem item; vira o id vazio, que a geração recusa como
    /// "o item não existe") e o id estável do arquivo vira o novo, por <paramref name="element"/>.
    /// </summary>
    public static JsonElement FromFile(JsonElement parameters, Func<string, Guid?> itemId, Func<Guid, Guid> element) =>
        Rewrite(parameters, (name, value) => name switch
        {
            "item" => (itemId(value) ?? Guid.Empty).ToString("D"),
            "ref" or "table" when Guid.TryParse(value, out var id) => element(id).ToString("D"),
            _ => null,
        });

    /// <summary>Códigos de item citados nos campos (para ler o Estoque de uma vez), sem repetir.</summary>
    public static void CollectItemCodes(JsonElement parameters, HashSet<string> codes) => Walk(parameters, (name, value) =>
    {
        if (name == "item" && value.Length > 0)
        {
            codes.Add(value);
        }
    }, 0);

    /// <summary>Ids de item citados nos campos de uma regra do documento (para a exportação ler o código deles de uma vez).</summary>
    public static void CollectItemIds(JsonElement parameters, HashSet<Guid> ids) => Walk(parameters, (name, value) =>
    {
        if (name == "item" && Guid.TryParse(value, out var id))
        {
            ids.Add(id);
        }
    }, 0);

    private static JsonElement Rewrite(JsonElement element, Func<string, string, string?> replace)
    {
        var node = Copy(element, replace, 0);
        using var document = JsonDocument.Parse(node?.ToJsonString() ?? "{}");
        return document.RootElement.Clone();
    }

    private static JsonNode? Copy(JsonElement element, Func<string, string, string?> replace, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var result = new JsonObject();
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } text && replace(property.Name, text) is { } replaced)
                    {
                        result[property.Name] = replaced;
                    }
                    else
                    {
                        result[property.Name] = Copy(property.Value, replace, depth + 1);
                    }
                }

                return result;
            case JsonValueKind.Array:
                var list = new JsonArray();
                foreach (var child in element.EnumerateArray())
                {
                    list.Add(Copy(child, replace, depth + 1));
                }

                return list;
            default:
                return JsonNode.Parse(element.GetRawText());
        }
    }

    private static void Walk(JsonElement element, Action<string, string> visit, int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } text)
                    {
                        visit(property.Name, text);
                    }
                    else
                    {
                        Walk(property.Value, visit, depth + 1);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    Walk(child, visit, depth + 1);
                }

                break;
        }
    }
}
