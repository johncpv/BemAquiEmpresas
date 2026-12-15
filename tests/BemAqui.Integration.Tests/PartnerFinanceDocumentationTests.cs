using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests;

/// <summary>
/// INT-16: a documentação pública da API financeira (OpenAPI <c>partner-finance-v1</c>, guia do integrador e changelog), conferida só pelos arquivos versionados, sem
/// banco nem Docker. A derivação a partir do <c>integration-v1</c> vivo e o "só cresce" ficam no <c>OpenApiDocumentTests</c>.
/// </summary>
public partial class PartnerFinanceDocumentationTests
{
    /// <summary>Avisos do contrato (ADR 0058 §14), mais o aviso de teste.</summary>
    private static readonly string[] Webhooks =
    [
        "receivable.issued", "receivable.settled", "receivable.overdue", "receivable.cancelled", "receivable.operation_rejected", "receivable.operation_not_executed",
        "invoice.authorized", "period_closing.accepted", "period_closing.rejected",
        "app.disconnected", "ping",
    ];

    /// <summary>CNPJ fictício dos exemplos (dígitos válidos, de livro-texto); os CPFs só os da lista de documentos de teste do sandbox.</summary>
    private static readonly string[] ExampleCnpjs = ["11222333000181"];

    private static readonly string Root = OpenApiDocumentTests.RepositoryRoot();

    private static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(PartnerFinanceDocument.PathOf(Root, file)))!.AsObject();

    private static string Text(string file) => File.ReadAllText(PartnerFinanceDocument.PathOf(Root, file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>
    /// CA 2: o documento versionado é exatamente o derivado do <c>integration-v1</c> versionado com as rotas dele e o arquivo de exemplos. Mudou o exemplo ou o
    /// contrato e não regenerou: falha. <c>BQ_UPDATE_OPENAPI=1</c> regrava (o workflow <c>openapi.yml</c> faz o mesmo pelo <c>OpenApiDocumentTests</c>).
    /// </summary>
    [Fact]
    public void Documento_versionado_e_o_derivado_do_contrato_e_dos_exemplos()
    {
        var path = PartnerFinanceDocument.PathOf(Root, PartnerFinanceDocument.DocumentFile);
        var integration = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "docs", "integracoes", "openapi-integration-v1.json")))!.AsObject();
        var versioned = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : null;
        var update = Environment.GetEnvironmentVariable("BQ_UPDATE_OPENAPI") == "1";
        versioned.Should().NotBeNull("o OpenAPI partner-finance-v1 precisa estar versionado");

        var derived = PartnerFinanceDocument.Serialize(PartnerFinanceDocument.Derive(integration, PartnerFinanceDocument.Operations(versioned!), Read(PartnerFinanceDocument.ExamplesFile)));
        if (update)
        {
            File.WriteAllText(path, derived);
        }

        File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Should().Be(derived, "rode BQ_UPDATE_OPENAPI=1 (ou o workflow openapi.yml) depois de mudar os exemplos");
    }

    /// <summary>CA 2: só rotas do contrato financeiro, cada uma com exemplo de corpo e de resposta JSON, e um exemplo por aviso que segue o catálogo.</summary>
    [Fact]
    public void Toda_rota_e_todo_aviso_tem_exemplo_que_segue_o_contrato()
    {
        var document = Read(PartnerFinanceDocument.DocumentFile);
        var schemas = document["components"]!["schemas"]!.AsObject();
        var problems = new List<string>();
        foreach (var (route, item) in document["paths"]!.AsObject())
        {
            route.Should().StartWith("/api/v1/integration/", "o documento é só da API de integração");
            foreach (var (method, operation) in item!.AsObject())
            {
                var at = method.ToUpperInvariant() + " " + route;
                if (operation!["requestBody"]?["content"]?["application/json"] is JsonObject body)
                {
                    if (body["example"] is null)
                    {
                        problems.Add(at + ": corpo sem exemplo");
                    }
                    else
                    {
                        PartnerFinanceDocument.CheckExample(body["example"], body["schema"], schemas, at + " corpo", strict: true, problems);
                    }
                }

                var responses = operation["responses"]!.AsObject().Where(r => r.Key.StartsWith('2')).Select(r => r.Value?["content"]?["application/json"]).OfType<JsonObject>().ToList();
                if (responses.Count > 0 && responses.All(r => r["example"] is null))
                {
                    problems.Add(at + ": resposta sem exemplo");
                }

                foreach (var response in responses.Where(r => r["example"] is not null))
                {
                    PartnerFinanceDocument.CheckExample(response["example"], response["schema"], schemas, at + " resposta", strict: false, problems);
                }

                if (responses.Count == 0 && operation["x-example-note"] is null)
                {
                    problems.Add(at + ": rota sem JSON precisa de x-example-note");
                }

                if (method != "get")
                {
                    operation["parameters"]!.AsArray().Should().Contain(p => p!["$ref"]!.GetValue<string>() == "#/components/parameters/IdempotencyKey", at + " é escrita");
                }
            }
        }

        var hooks = document["webhooks"]!.AsObject();
        hooks.Select(h => h.Key).Should().BeEquivalentTo(Webhooks, "um exemplo por aviso do contrato (ADR 0058 §14)");
        foreach (var (type, hook) in hooks)
        {
            var example = hook!["post"]!["requestBody"]!["content"]!["application/json"]!["example"]!.AsObject();
            PartnerFinanceDocument.CheckExample(example, schemas[PartnerFinanceDocument.EnvelopeSchema], schemas, "aviso " + type, strict: true, problems);
            var catalog = OutboundWebhookCatalog.Find(type);
            catalog.Should().NotBeNull($"{type} é do catálogo de avisos");
            PartnerAppRules.IsPartnerEventScope(catalog!).Should().BeTrue($"{type} pode ir a um aplicativo parceiro");
            example["type"]!.GetValue<string>().Should().Be(type);
            example["contract"]!.GetValue<int>().Should().Be(OutboundWebhookCatalog.Contract);
            example["data"]!.AsObject().Select(d => d.Key).Should().BeSubsetOf(catalog.Fields, $"o data de {type} só tem campos do catálogo");
            var resource = "^" + Regex.Escape(catalog.Resource).Replace(Regex.Escape("{0}"), "[^/]+", StringComparison.Ordinal) + "$";
            example["resource"]!.GetValue<string>().Should().MatchRegex(resource, $"o resource de {type} é o do catálogo");
        }

        problems.Should().BeEmpty();
    }

    /// <summary>CA 2: erros do <c>x-error-codes</c> e escopos do contrato, e cada rota com escopo conhecido (ou rota da própria conexão, sem escopo).</summary>
    [Fact]
    public void Erros_e_escopos_sao_os_do_contrato()
    {
        var document = Read(PartnerFinanceDocument.DocumentFile);
        var errors = document["x-error-codes"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        errors.Should().OnlyHaveUniqueItems().And.BeSubsetOf(IntegrationErrorCodes.All);
        var scopes = document["components"]!["securitySchemes"]![PartnerFinanceDocument.SecurityScheme]!["flows"]!["authorizationCode"]!["scopes"]!.AsObject().Select(s => s.Key).ToList();
        scopes.Should().BeEquivalentTo(PartnerAppRules.PartnerFinanceV1Scopes, "os escopos do contrato partner-finance-v1 (ADR 0058 §6)");
        var used = document["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject()).Select(o => o.Value!["x-scope"]?.GetValue<string>()).OfType<string>()
            .SelectMany(s => s.Split('|', ' ')).Distinct().ToList();
        used.Should().NotBeEmpty().And.BeSubsetOf(scopes);
    }

    /// <summary>Nenhum documento real nos exemplos, no guia e no changelog: CPF só da lista de teste do sandbox e CNPJ só o fictício dos exemplos.</summary>
    [Fact]
    public void Exemplos_e_guia_sem_documento_real()
    {
        var texts = PartnerFinanceDocument.Strings(Read(PartnerFinanceDocument.ExamplesFile))
            .Append(Text(PartnerFinanceDocument.GuideFile)).Append(Text(PartnerFinanceDocument.ChangelogFile));
        var found = texts.SelectMany(t => DocumentLike().Matches(t).Select(m => BrazilianDocuments.Normalize(m.Value)))
            .Where(d => (d.Length == 11 && BrazilianDocuments.IsValidCpf(d)) || (d.Length == 14 && BrazilianDocuments.IsValidCnpj(d)))
            .Distinct().ToList();
        found.Should().BeSubsetOf(SandboxDocuments.TestCpfs.Concat(ExampleCnpjs), "documento válido nos exemplos só o de teste");
    }

    /// <summary>CA 5: a seção mais recente do CHANGELOG (<c>## AAAA-MM-DD</c>) traz a impressão atual da superfície do contrato.</summary>
    [Fact]
    public void Changelog_tem_linha_datada_com_a_impressao_atual_do_contrato()
    {
        var fingerprint = PartnerFinanceDocument.Fingerprint(Read(PartnerFinanceDocument.DocumentFile));
        var latest = PartnerFinanceDocument.LatestChangelogSection(Text(PartnerFinanceDocument.ChangelogFile));
        latest.Should().NotBeNull("o CHANGELOG tem seções datadas ## AAAA-MM-DD");
        latest!.Value.Text.Should().Contain("Impressão do contrato: `" + fingerprint + "`",
            "o contrato partner-finance-v1 mudou: acrescente no CHANGELOG uma seção ## AAAA-MM-DD com o que mudou e a linha \"Impressão do contrato: `" + fingerprint + "`\"");
    }

    /// <summary>CA 4 e ajuda: o guia cobre os temas pedidos e a ajuda da plataforma aponta para ele.</summary>
    [Fact]
    public void Guia_cobre_os_temas_e_a_ajuda_aponta_para_ele()
    {
        var guide = Text(PartnerFinanceDocument.GuideFile);
        string[] topics =
        [
            "## Conectar", "## Idempotência e externalId", "## Fila de envio e nova tentativa", "## Mapa de contas", "## Um caminho só para cada efeito",
            "## Validar a assinatura dos avisos", "## Ambiente de teste (sandbox)", "## Limites", "## Erros", "## Checklist de homologação",
        ];
        guide.Should().ContainAll(topics);
        guide.Should().Contain("/developers/partner-finance-v1.json");
        File.ReadAllText(Path.Combine(Root, "Ajuda", "plataforma-aplicativos-parceiros.md")).Should().Contain("/developers");
        var document = Read(PartnerFinanceDocument.DocumentFile);
        foreach (var code in document["x-error-codes"]!.AsArray().Select(c => c!.GetValue<string>()))
        {
            guide.Should().Contain("`" + code + "`", "todo erro do contrato é explicado no guia");
        }
    }

    [GeneratedRegex(@"\b\d{2,3}\.?\d{3}\.?\d{3}(?:/?\d{4})?-?\d{2}\b")]
    private static partial Regex DocumentLike();
}
