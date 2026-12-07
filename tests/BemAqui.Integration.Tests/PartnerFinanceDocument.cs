using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BemAqui.Integration.Tests;

/// <summary>
/// INT-16: o documento público <c>partner-finance-v1</c> é derivado, sem mão, do contrato <c>integration-v1</c> (só as rotas do contrato financeiro dos parceiros,
/// as que declaram <c>partner-finance-v1</c>) e do arquivo de exemplos versionado (<c>partner-finance-v1.exemplos.json</c>: escopos, erros, um exemplo por rota e por
/// aviso). Puro (só JSON): o <c>OpenApiDocumentTests</c> deriva do documento vivo e o <c>PartnerFinanceDocumentationTests</c> confere o versionado sem Docker.
/// </summary>
internal static partial class PartnerFinanceDocument
{
    public const string Folder = "docs/integracoes/api-financeira";
    public const string DocumentFile = "partner-finance-v1.json";
    public const string ExamplesFile = "partner-finance-v1.exemplos.json";
    public const string ChangelogFile = "CHANGELOG.md";
    public const string GuideFile = "guia-do-integrador.md";
    public const string EnvelopeSchema = "PartnerWebhookEnvelope";
    public const string SecurityScheme = "partnerApp";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string PathOf(string root, string file) => Path.Combine(root, Folder.Replace('/', Path.DirectorySeparatorChar), file);

    public static string Serialize(JsonNode document) => document.ToJsonString(Indented).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    /// <summary>Rota do ASP.NET (<c>{id:guid}</c>, <c>{x?}</c>) no formato do OpenAPI (<c>{id}</c>).</summary>
    public static string OpenApiPath(string raw) => RouteParameter().Replace(raw.Length > 1 ? raw.TrimEnd('/') : raw, m => "{" + m.Groups[1].Value + "}");

    /// <summary>As operações (método em minúsculas, caminho) de um documento OpenAPI, na ordem dele.</summary>
    public static List<(string Method, string Path)> Operations(JsonObject document) =>
        [.. document["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject().Select(o => (o.Key, p.Key)))];

    public static JsonObject Derive(JsonObject integration, IReadOnlyCollection<(string Method, string Path)> routes, JsonObject examples)
    {
        var wanted = routes.Select(r => (r.Method.ToLowerInvariant(), r.Path)).ToHashSet();
        var operationExamples = examples["operations"]!.AsObject();
        var paths = new JsonObject();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (route, item) in integration["paths"]!.AsObject())
        {
            var methods = new JsonObject();
            foreach (var (method, operation) in item!.AsObject())
            {
                if (!wanted.Remove((method, route)))
                {
                    continue;
                }

                var copy = operation!.DeepClone().AsObject();
                var id = copy["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException($"{method} {route} sem operationId");
                if (method != "get")
                {
                    // Toda escrita do contrato exige Idempotency-Key (plano §4.2, RequireIdempotencyKey em todas as rotas de escrita do contrato).
                    var parameters = copy["parameters"] as JsonArray ?? [];
                    copy.Remove("parameters");
                    parameters.Insert(0, new JsonObject { ["$ref"] = "#/components/parameters/IdempotencyKey" });
                    copy = Reorder(copy, "parameters", parameters, after: "operationId");
                }

                if (operationExamples[id] is not JsonObject example)
                {
                    throw new InvalidOperationException($"Rota sem exemplo em {ExamplesFile}: {id} ({method.ToUpperInvariant()} {route}).");
                }

                used.Add(id);
                ApplyExample(copy, id, example);
                methods[method] = copy;
            }

            if (methods.Count > 0)
            {
                paths[route] = methods;
            }
        }

        if (wanted.Count > 0)
        {
            throw new InvalidOperationException("Rota do contrato fora do integration-v1: " + string.Join(", ", wanted.Select(w => w.Item1.ToUpperInvariant() + " " + w.Path)));
        }

        var stale = operationExamples.Select(e => e.Key).Where(k => !used.Contains(k)).ToList();
        if (stale.Count > 0)
        {
            throw new InvalidOperationException($"Exemplo de rota que não é do contrato em {ExamplesFile}: " + string.Join(", ", stale));
        }

        var known = integration["x-error-codes"]!.AsArray().Select(c => c!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var errors = examples["errorCodes"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        if (errors.FirstOrDefault(c => !known.Contains(c)) is { } unknown)
        {
            throw new InvalidOperationException($"Código de erro fora do x-error-codes do integration-v1: {unknown}.");
        }

        var schemas = new JsonObject();
        var all = integration["components"]!["schemas"]!.AsObject();
        var needed = new HashSet<string>(StringComparer.Ordinal);
        Collect(paths, all, needed);
        foreach (var (name, schema) in all)
        {
            if (needed.Contains(name))
            {
                schemas[name] = schema!.DeepClone();
            }
        }

        schemas[EnvelopeSchema] = Envelope();
        var webhooks = new JsonObject();
        foreach (var (type, hook) in examples["webhooks"]!.AsObject())
        {
            webhooks[type] = new JsonObject
            {
                ["post"] = new JsonObject
                {
                    ["operationId"] = "Webhook_" + type.Replace('.', '_'),
                    ["summary"] = hook!["summary"]!.DeepClone(),
                    ["description"] = "Aviso assinado (HMAC-SHA256 de \"{timestamp}.{corpo}\" com o segredo de avisos da conexão). Veja o guia: validar a assinatura dos avisos.",
                    ["parameters"] = new JsonArray(
                        Header("BemAqui-Event-Id", "Id do aviso (o mesmo do corpo). Guarde para não processar duas vezes.", true),
                        Header("BemAqui-Event-Type", "Tipo do aviso.", true),
                        Header("BemAqui-Timestamp", "Segundos desde 1970 (UTC), parte da assinatura. Recuse diferença maior que 5 minutos.", true),
                        Header("BemAqui-Signature", "v1=<hex>; na troca de segredo, v1=<nova>,v1=<antiga>.", true),
                        Header("BemAqui-Connection", "Id da conexão, fora da assinatura: use para achar o segredo antes de ler o corpo.", true),
                        Header("BemAqui-Environment", "test ou live, fora da assinatura: só para roteamento e log.", false)),
                    ["requestBody"] = new JsonObject
                    {
                        ["required"] = true,
                        ["content"] = new JsonObject
                        {
                            ["application/json"] = new JsonObject
                            {
                                ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + EnvelopeSchema },
                                ["example"] = hook["example"]!.DeepClone(),
                            },
                        },
                    },
                    ["responses"] = new JsonObject
                    {
                        ["200"] = new JsonObject { ["description"] = "Recebido. Responda qualquer 2xx em até 10 segundos; fora disso, o ERP tenta de novo." },
                    },
                },
            };
        }

        var server = examples["server"]!;
        var tags = new JsonArray();
        var tagNames = paths.SelectMany(p => p.Value!.AsObject()).SelectMany(o => o.Value!["tags"]?.AsArray().Select(t => t!.GetValue<string>()) ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var tag in integration["tags"]?.AsArray() ?? [])
        {
            if (tagNames.Contains(tag!["name"]!.GetValue<string>()))
            {
                tags.Add(tag.DeepClone());
            }
        }

        return new JsonObject
        {
            ["openapi"] = integration["openapi"]!.DeepClone(),
            ["info"] = examples["info"]!.DeepClone(),
            ["servers"] = new JsonArray(new JsonObject
            {
                ["url"] = server["url"]!.DeepClone(),
                ["description"] = server["description"]!.DeepClone(),
                ["variables"] = new JsonObject { ["empresa"] = new JsonObject { ["default"] = server["default"]!.DeepClone() } },
            }),
            ["security"] = new JsonArray(new JsonObject { [SecurityScheme] = new JsonArray() }),
            ["paths"] = paths,
            ["webhooks"] = webhooks,
            ["components"] = new JsonObject
            {
                ["schemas"] = schemas,
                ["parameters"] = new JsonObject
                {
                    ["IdempotencyKey"] = new JsonObject
                    {
                        ["name"] = "Idempotency-Key",
                        ["in"] = "header",
                        ["required"] = true,
                        ["description"] = "Chave única por escrita, escolhida pelo aplicativo. Repetir a mesma chave com o mesmo corpo devolve a mesma resposta; com outro corpo, 409.",
                        ["schema"] = new JsonObject { ["type"] = "string" },
                    },
                },
                ["securitySchemes"] = new JsonObject
                {
                    [SecurityScheme] = new JsonObject
                    {
                        ["type"] = "oauth2",
                        ["description"] = "Authorization code com PKCE S256, cliente confidencial (client_secret_basic). A conexão começa no ERP (Configurações → Integrações → o aplicativo → Conectar) e o Proprietário confirma com o código do autenticador. Token de acesso bqa_ de 15 minutos; refresh bqr_ rotativo.",
                        ["flows"] = new JsonObject
                        {
                            ["authorizationCode"] = new JsonObject
                            {
                                ["authorizationUrl"] = "/oauth/authorize",
                                ["tokenUrl"] = "/api/v1/oauth/token",
                                ["refreshUrl"] = "/api/v1/oauth/token",
                                ["scopes"] = examples["scopes"]!.DeepClone(),
                            },
                        },
                    },
                },
            },
            ["tags"] = tags,
            ["x-error-codes"] = new JsonArray([.. errors.Select(e => (JsonNode)JsonValue.Create(e)!)]),
            ["x-guide"] = "/developers",
            ["x-changelog"] = "/developers/changelog",
        };
    }

    /// <summary>
    /// Impressão da superfície do contrato (CA 5): rotas, escopos, parâmetros, campos e enums dos schemas, erros e avisos (com os campos do exemplo). Texto livre e valores
    /// de exemplo não entram. Mudou a impressão, o <c>CHANGELOG</c> ganha uma linha datada com a nova.
    /// </summary>
    public static string Fingerprint(JsonObject document)
    {
        var lines = new List<string>();
        foreach (var (route, item) in document["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                lines.Add($"op {method} {route} {operation!["x-scope"]?.GetValue<string>()}");
                lines.AddRange((operation["parameters"]?.AsArray() ?? []).Select(p => $"param {method} {route} {p!["name"]?.GetValue<string>() ?? p["$ref"]?.GetValue<string>()}"));
            }
        }

        foreach (var (name, schema) in document["components"]!["schemas"]!.AsObject())
        {
            foreach (var (property, value) in schema!["properties"]?.AsObject() ?? [])
            {
                lines.Add($"field {name}.{property}");
                lines.AddRange((value!["enum"]?.AsArray() ?? []).Select(e => $"enum {name}.{property}={e?.ToJsonString()}"));
            }

            lines.AddRange((schema["enum"]?.AsArray() ?? []).Select(e => $"enum {name}={e?.ToJsonString()}"));
        }

        lines.AddRange(document["x-error-codes"]!.AsArray().Select(c => "error " + c!.GetValue<string>()));
        foreach (var (type, hook) in document["webhooks"]!.AsObject())
        {
            lines.Add("webhook " + type);
            var data = hook!["post"]!["requestBody"]!["content"]!["application/json"]!["example"]!["data"]!.AsObject();
            lines.AddRange(data.Select(d => $"webhook {type}.{d.Key}"));
        }

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..12];
    }

    /// <summary>Confere um exemplo contra o schema: campo fora do schema, tipo, enum e (com <paramref name="strict"/>) os obrigatórios. Devolve os problemas.</summary>
    public static void CheckExample(JsonNode? example, JsonNode? schema, JsonObject schemas, string at, bool strict, List<string> problems)
    {
        if (schema is null)
        {
            return;
        }

        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            CheckExample(example, schemas[reference.Split('/')[^1]], schemas, at, strict, problems);
            return;
        }

        if ((schema["oneOf"] ?? schema["anyOf"]) is JsonArray branches)
        {
            if (example is null && branches.Any(b => Types(b).Contains("null")))
            {
                return;
            }

            CheckExample(example, branches.FirstOrDefault(b => !Types(b).SequenceEqual(["null"])), schemas, at, strict, problems);
            return;
        }

        var types = Types(schema);
        if (schema["enum"] is JsonArray values)
        {
            if (!values.Any(v => JsonNode.DeepEquals(v, example)))
            {
                problems.Add($"{at}: {example?.ToJsonString() ?? "null"} fora do enum");
            }

            return;
        }

        if (example is null)
        {
            if (types.Count > 0 && !types.Contains("null"))
            {
                problems.Add($"{at}: null em campo que não aceita null");
            }

            return;
        }

        if (types.Contains("object") || schema["properties"] is not null)
        {
            if (example is not JsonObject obj)
            {
                problems.Add($"{at}: esperado objeto");
                return;
            }

            var properties = schema["properties"]?.AsObject();
            foreach (var (key, value) in obj)
            {
                if (properties is not null && properties[key] is { } property)
                {
                    CheckExample(value, property, schemas, at + "." + key, strict, problems);
                }
                else if (schema["additionalProperties"] is JsonObject extra)
                {
                    CheckExample(value, extra, schemas, at + "." + key, strict, problems);
                }
                else if (properties is not null)
                {
                    problems.Add($"{at}.{key}: campo fora do contrato");
                }
            }

            if (strict)
            {
                problems.AddRange((schema["required"]?.AsArray() ?? []).Select(r => r!.GetValue<string>()).Where(r => !obj.ContainsKey(r)).Select(r => $"{at}.{r}: obrigatório ausente"));
            }

            return;
        }

        if (types.Contains("array"))
        {
            if (example is not JsonArray list)
            {
                problems.Add($"{at}: esperado lista");
                return;
            }

            for (var i = 0; i < list.Count; i++)
            {
                CheckExample(list[i], schema["items"], schemas, $"{at}[{i}]", strict, problems);
            }

            return;
        }

        var kind = example.GetValueKind();
        var ok = kind switch
        {
            JsonValueKind.String => types.Contains("string"),
            JsonValueKind.Number => types.Contains("number") || (types.Contains("integer") && example.ToJsonString().All(c => char.IsAsciiDigit(c) || c == '-')),
            JsonValueKind.True or JsonValueKind.False => types.Contains("boolean"),
            _ => false,
        };
        if (!ok && types.Count > 0)
        {
            problems.Add($"{at}: {kind} não é {string.Join('|', types)}");
        }
    }

    /// <summary>Todo valor de texto dos exemplos (para a busca de documento real).</summary>
    public static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(p => Strings(p.Value)),
        JsonArray list => list.SelectMany(Strings),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => [value.GetValue<string>()],
        _ => [],
    };

    /// <summary>Data da seção mais recente do changelog (<c>## AAAA-MM-DD</c>) e o texto dela.</summary>
    public static (DateOnly Date, string Text)? LatestChangelogSection(string changelog)
    {
        var all = ChangelogHeading().Matches(changelog);
        if (all.Count == 0)
        {
            return null;
        }

        DateOnly DateOf(int i) => DateOnly.ParseExact(all[i].Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var best = Enumerable.Range(0, all.Count).MaxBy(DateOf);
        var start = all[best].Index + all[best].Length;
        var end = best + 1 < all.Count ? all[best + 1].Index : changelog.Length;
        return (DateOf(best), changelog[start..end]);
    }

    private static void ApplyExample(JsonObject operation, string id, JsonObject example)
    {
        if (example["note"] is { } note)
        {
            operation["x-example-note"] = note.DeepClone();
        }

        if (example["request"] is { } request)
        {
            var media = operation["requestBody"]?["content"]?["application/json"]?.AsObject()
                ?? throw new InvalidOperationException($"{id}: exemplo de corpo para rota sem corpo JSON.");
            media["example"] = request.DeepClone();
        }

        if (example["response"] is { } response)
        {
            var status = example["status"]?.GetValue<string>()
                ?? operation["responses"]!.AsObject().Select(r => r.Key).FirstOrDefault(k => k.StartsWith('2') && operation["responses"]![k]!["content"]?["application/json"] is not null)
                ?? throw new InvalidOperationException($"{id}: sem resposta 2xx em JSON para o exemplo.");
            var media = operation["responses"]![status]?["content"]?["application/json"]?.AsObject()
                ?? throw new InvalidOperationException($"{id}: resposta {status} sem JSON.");
            media["example"] = response.DeepClone();
        }
    }

    private static JsonObject Reorder(JsonObject operation, string key, JsonNode value, string after)
    {
        var result = new JsonObject();
        var placed = false;
        foreach (var (k, v) in operation.ToList())
        {
            operation.Remove(k);
            result[k] = v;
            if (k == after)
            {
                result[key] = value;
                placed = true;
            }
        }

        if (!placed)
        {
            result[key] = value;
        }

        return result;
    }

    private static void Collect(JsonNode? node, JsonObject all, HashSet<string> needed)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    if (key == "$ref" && value?.GetValue<string>() is { } reference && reference.StartsWith("#/components/schemas/", StringComparison.Ordinal))
                    {
                        var name = reference.Split('/')[^1];
                        if (needed.Add(name))
                        {
                            Collect(all[name], all, needed);
                        }
                    }
                    else
                    {
                        Collect(value, all, needed);
                    }
                }

                break;
            case JsonArray list:
                foreach (var item in list)
                {
                    Collect(item, all, needed);
                }

                break;
        }
    }

    private static List<string> Types(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray list => [.. list.Select(t => t!.GetValue<string>())],
        JsonValue value => [value.GetValue<string>()],
        _ => [],
    };

    private static JsonObject Header(string name, string description, bool required) => new()
    {
        ["name"] = name,
        ["in"] = "header",
        ["required"] = required,
        ["description"] = description,
        ["schema"] = new JsonObject { ["type"] = "string" },
    };

    /// <summary>Envelope do aviso (INT-02, contrato 1): a ordem dos campos é a do corpo assinado.</summary>
    private static JsonObject Envelope() => new()
    {
        ["type"] = "object",
        ["description"] = "Corpo do aviso, em UTF-8, assinado byte a byte. Campo novo pode aparecer (contrato 1 só cresce): ignore o desconhecido.",
        ["required"] = new JsonArray("id", "type", "contract", "occurred_at", "tenant", "connection_id", "data", "resource"),
        ["properties"] = new JsonObject
        {
            ["id"] = new JsonObject { ["type"] = "string", ["format"] = "uuid", ["description"] = "Id do aviso; o mesmo em toda nova tentativa." },
            ["type"] = new JsonObject { ["type"] = "string", ["description"] = "Tipo do aviso (as chaves de webhooks deste documento)." },
            ["contract"] = new JsonObject { ["type"] = "integer", ["description"] = "Versão do catálogo de avisos (1)." },
            ["occurred_at"] = new JsonObject { ["type"] = "string", ["format"] = "date-time" },
            ["tenant"] = new JsonObject { ["type"] = "string", ["description"] = "Identificador estável da empresa (slug), não o endereço." },
            ["connection_id"] = new JsonObject { ["type"] = "string", ["format"] = "uuid" },
            ["data"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "Só ids, external_id, número, situação, valor e datas. Nunca nome, documento, contato ou endereço.",
                ["additionalProperties"] = true,
            },
            ["resource"] = new JsonObject { ["type"] = "string", ["description"] = "Rota para consultar o estado atual (o aviso pode chegar repetido e fora de ordem)." },
            ["environment"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("test"), ["description"] = "Só em empresa de teste; ausente = produção." },
            ["sample"] = new JsonObject { ["type"] = "boolean", ["description"] = "Só no aviso de exemplo do ambiente de teste (POST /sandbox/events)." },
        },
    };

    [GeneratedRegex(@"\{([A-Za-z0-9_]+)(?::[^}]*)?\??\}")]
    private static partial Regex RouteParameter();

    [GeneratedRegex(@"^## (\d{4}-\d{2}-\d{2})\b", RegexOptions.Multiline)]
    private static partial Regex ChangelogHeading();
}
