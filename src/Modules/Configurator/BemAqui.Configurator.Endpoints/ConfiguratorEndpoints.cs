using System.Text.Json;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Portable;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Configurator.Domain.RuleKinds;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Endpoints;

/// <summary>Rotas do Configurador de produto, todas com as três camadas de acesso (módulo liberado, módulo no grupo e ação marcada).</summary>
internal static class ConfiguratorEndpoints
{
    private static readonly string[] HistoryChildren = [nameof(ConfiguratorRevision)];
    private const string Base = "/api/v1/configurator/configurators/";

    public static IEndpointRouteBuilder MapConfiguratorEndpoints(this IEndpointRouteBuilder api)
    {
        var configurator = api.MapGroup("/configurator").WithTags("Configurador").RequireModule("configurator");

        // CFG-01c CA 30: conteúdo estático do produto (igual para todo tenant), sem dado do tenant e sem custo; o front monta os formulários daqui.
        configurator.MapGet("/rule-kinds", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "private, max-age=600";
                return Results.Ok(RuleGeneratorRegistry.Default.Describe());
            })
            .RequirePermission("configurator.view").WithName("ListRuleKinds").Produces<RuleKindsDescription>();

        // CFG-02d CA 3: a lista de funções da linguagem (conteúdo igual para todo tenant, sem dado do tenant), a mesma fonte do editor e da ajuda.
        configurator.MapGet("/formula-reference", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "private, max-age=600";
                return Results.Ok(new FormulaReference(FormulaCatalog.All));
            })
            .RequirePermission("configurator.view").WithName("GetFormulaReference").Produces<FormulaReference>();

        // CFG-02e CA 12 e 13: exemplos embarcados (conteúdo igual para todo tenant, sem dado do tenant). Só quem cria configurador usa; a prévia lê o arquivo do
        // próprio produto (a chave só escolhe da lista) e passa pelo mesmo caminho da importação, com a mesma cota de taxa.
        configurator.MapGet("/samples", () => Results.Ok(ConfiguratorRevisionService.ListSamples()))
            .RequirePermission("configurator.create").WithName("ListConfiguratorSamples").Produces<IReadOnlyList<SampleInfo>>();
        configurator.MapPost("/samples/{key}/preview", async (string key, HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<ImportInput>(request, json.Value.SerializerOptions, ct, MaxSampleBodyBytes);
                return read.Error is { } refused ? refused : (await service.PreviewImportAsync(read.Body! with { File = null, SampleKey = key }, null, ct)).ToHttpResult();
            })
            .Accepts<ImportInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxSampleBodyBytes))
            .RequirePermission("configurator.create").RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorImportPolicy.Name)
            .WithName("PreviewConfiguratorSample").Produces<ImportPreview>().ProducesProblem(StatusCodes.Status429TooManyRequests);

        MapConfigurators(configurator.MapGroup("/configurators"));
        configurator.MapGroup("/configurations").MapConfigurations();
        // Busca de item para a célula da tabela (CA 22) e para o ajuste de linha do memorial (CFG-03a): pede edição ou aprovação (e não só leitura).
        configurator.MapGet("/items", async (string? q, ConfiguratorService service, CancellationToken ct) => Results.Ok(await service.ItemChoicesAsync(q, ct)))
            .RequireAnyPermission("configurator.edit", "configurator.approve").RequireRateLimiting(ConfiguratorLookupPolicy.Name)
            .WithName("SearchConfiguratorItems").Produces<IReadOnlyList<ConfiguratorItemChoice>>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        // Colagem da planilha: resolve até 100 códigos exatos por chamada (uma consulta só), com o mesmo limite de taxa da busca.
        configurator.MapPost("/items/resolve", async (ResolveItemsInput input, ConfiguratorService service, CancellationToken ct) => (await service.ResolveItemsAsync(input, ct)).ToHttpResult())
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorLookupPolicy.Name)
            .WithName("ResolveConfiguratorItems").Produces<IReadOnlyList<ConfiguratorItemChoice>>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    /// <summary>
    /// Ver com <c>configurator.view</c>, criar com <c>create</c>, alterar, revisar e salvar com <c>edit</c>, liberar e marcar constante como validada com
    /// <c>approve</c> (a liberação pede 2FA recente, ADR 0008), descartar, inativar e excluir com <c>delete</c>. O configurador e a revisão são
    /// conferidos pelo id da URL: de outro tenant, inexistente ou de outro configurador, 404 (IDOR).
    /// </summary>
    private static void MapConfigurators(RouteGroupBuilder routes)
    {
        routes.MapGet(string.Empty, async (string? q, int? page, int? pageSize, ConfiguratorService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(q, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequirePermission("configurator.view").WithName("ListConfigurators").Produces<PagedList<ConfiguratorSummary>>();
        routes.MapPost(string.Empty, async (ConfiguratorCreateInput input, ConfiguratorService service, CancellationToken ct) =>
                (await service.CreateAsync(input, ct)).ToHttpResult(saved => Results.Created(Base + saved.Id, saved)))
            .RequirePermission("configurator.create").RequireIdempotencyKey().WithName("CreateConfigurator").Produces<ConfiguratorDetail>(StatusCodes.Status201Created);
        // CFG-02e: importar um arquivo. A prévia não grava nada; "configurator.create" cria um configurador novo e "configurator.edit", a nova revisão de um existente.
        // O corpo é lido aqui, com teto, antes de desserializar (413 acima); o arquivo em si tem até 2 MB (422 acima). Prévia e importação dividem a cota de taxa.
        routes.MapPost("/import/preview", async (HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<ImportInput>(request, json.Value.SerializerOptions, ct, MaxImportBodyBytes);
                return read.Error is { } refused ? refused : (await service.PreviewImportAsync(read.Body!, null, ct)).ToHttpResult();
            })
            .Accepts<ImportInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxImportBodyBytes))
            .RequirePermission("configurator.create").RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorImportPolicy.Name)
            .WithName("PreviewImportConfigurator").Produces<ImportPreview>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        routes.MapPost("/import", async (ImportInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.ImportAsync(input, null, ct)).ToHttpResult(saved => Results.Created(Base + saved.ConfiguratorId, saved)))
            .Accepts<ImportInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxImportBodyBytes))
            .RequirePermission("configurator.create").RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorImportPolicy.Name).AddEndpointFilter(RefuseOversizedFile).RequireIdempotencyKey()
            .WithName("ImportConfigurator").Produces<ImportResult>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status429TooManyRequests);
        routes.MapPost("/{id:guid}/import/preview", async (Guid id, HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<ImportInput>(request, json.Value.SerializerOptions, ct, MaxImportBodyBytes);
                return read.Error is { } refused ? refused : (await service.PreviewImportAsync(read.Body!, id, ct)).ToHttpResult();
            })
            .Accepts<ImportInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxImportBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorImportPolicy.Name)
            .WithName("PreviewImportConfiguratorRevision").Produces<ImportPreview>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        routes.MapPost("/{id:guid}/import", async (Guid id, ImportInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.ImportAsync(input, id, ct)).ToHttpResult(saved => Results.Created($"{Base}{saved.ConfiguratorId}/revisions/{saved.RevisionId}", saved)))
            .Accepts<ImportInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxImportBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorImportPolicy.Name).AddEndpointFilter(RefuseOversizedFile).RequireIdempotencyKey()
            .WithName("ImportConfiguratorRevision").Produces<ImportResult>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status429TooManyRequests);
        routes.MapGet("/{id:guid}", async (Guid id, ConfiguratorService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("configurator.view").WithName("GetConfigurator").Produces<ConfiguratorDetail>();
        routes.MapPut("/{id:guid}", async (Guid id, ConfiguratorUpdateInput input, ConfiguratorService service, CancellationToken ct) => (await service.UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("configurator.edit").WithName("UpdateConfigurator").Produces<ConfiguratorDetail>();
        routes.MapPost("/{id:guid}/inactivate", async (Guid id, VersionInput input, ConfiguratorService service, CancellationToken ct) => (await service.InactivateAsync(id, input.Version, ct)).ToHttpResult())
            .RequirePermission("configurator.delete").WithName("InactivateConfigurator").Produces<ConfiguratorDetail>();
        routes.MapPost("/{id:guid}/activate", async (Guid id, VersionInput input, ConfiguratorService service, CancellationToken ct) => (await service.ActivateAsync(id, input.Version, ct)).ToHttpResult())
            .RequirePermission("configurator.delete").WithName("ActivateConfigurator").Produces<ConfiguratorDetail>();
        routes.MapDelete("/{id:guid}", async (Guid id, uint version, ConfiguratorService service, CancellationToken ct) => (await service.DeleteAsync(id, version, ct)).ToHttpResult())
            .RequirePermission("configurator.delete").WithName("DeleteConfigurator");
        // CFG-02c CA 14 e 15: relatório da conferência na troca de versão do motor (ler: view) e "Rodar de novo" (edit, com a cota do Simular).
        routes.MapGet("/{id:guid}/engine-checks", async (Guid id, ConfiguratorEngineCheckService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("configurator.view").WithName("ListConfiguratorEngineChecks").Produces<IReadOnlyList<EngineCheckView>>();
        routes.MapPost("/{id:guid}/engine-checks/rerun", async (Guid id, HttpContext http, ConfiguratorEngineCheckService service, CancellationToken ct) =>
            {
                var result = await service.RerunAsync(id, ct);
                if (result.IsFailure && result.Error!.Code == "calculation_busy")
                {
                    http.Response.Headers.RetryAfter = "1";
                }

                return result.ToHttpResult();
            })
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorSimulatePolicy.Name)
            .WithName("RerunConfiguratorEngineCheck").Produces<EngineCheckView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        routes.MapGet("/{id:guid}/history", async (Guid id, int? page, int? pageSize, ConfiguratorService service, AuditHistory history, CancellationToken ct) =>
            {
                if ((await service.GetAsync(id, ct)).IsFailure)
                {
                    return ConfiguratorRulesProblem();
                }

                return (await history.GetWithChildrenAsync(nameof(ProductConfigurator), id.ToString(), HistoryChildren, "configuratorId",
                    new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)).ToHttpResult();
            })
            .RequirePermission("configurator.view").WithName("GetConfiguratorHistory").Produces<PagedList<RelatedAuditEntryDto>>();

        // CFG-02d CA 10 a 12: comparar duas revisões do mesmo configurador. Só leitura, só conteúdo de regra (nunca custo); outra revisão ou de outro configurador é 404.
        routes.MapGet("/{id:guid}/revisions/compare", async (Guid id, Guid from, Guid to, ConfiguratorRevisionService service, CancellationToken ct) => (await service.CompareAsync(id, from, to, ct)).ToHttpResult())
            .RequirePermission("configurator.view").WithName("CompareConfiguratorRevisions").Produces<RevisionCompareView>();

        var revisions = routes.MapGroup("/{id:guid}/revisions/{revisionId:guid}");
        // CFG-02d CA 2: analisa a fórmula em edição (erro com posição e tipo do resultado), sem calcular. Corpo de até 16 KB (413 acima) e cota por usuário (429).
        revisions.MapPost("/analyze", async (Guid id, Guid revisionId, HttpRequest request, ConfiguratorAnalysisService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<AnalyzeInput>(request, json.Value.SerializerOptions, ct, MaxSimulateBodyBytes);
                return read.Error is { } refused ? refused : (await service.AnalyzeAsync(id, revisionId, read.Body!, ct)).ToHttpResult();
            })
            .Accepts<AnalyzeInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxSimulateBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorAnalyzePolicy.Name)
            .WithName("AnalyzeConfiguratorFormula").Produces<AnalysisView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        // CFG-02d CA 9: prévia do "Renomear" (fórmulas livres que usam a chave antiga, com o antes e o depois). Não grava nada; a reescrita vai no salvar.
        revisions.MapPost("/rename-preview", async (Guid id, Guid revisionId, HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<RenamePreviewInput>(request, json.Value.SerializerOptions, ct, MaxSimulateBodyBytes);
                return read.Error is { } refused ? refused : (await service.PreviewRenameAsync(id, revisionId, read.Body!, ct)).ToHttpResult();
            })
            .Accepts<RenamePreviewInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxSimulateBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorAnalyzePolicy.Name)
            .WithName("PreviewConfiguratorRename").Produces<RenamePreview>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        revisions.MapGet(string.Empty, async (Guid id, Guid revisionId, ConfiguratorRevisionService service, CancellationToken ct) => (await service.GetAsync(id, revisionId, ct)).ToHttpResult())
            .RequirePermission("configurator.view").WithName("GetConfiguratorRevision").Produces<RevisionView>();
        // CA 35 e 36: corpo de até 2 MB (413 acima) e limite de taxa por política nomeada (429 com Retry-After).
        // O corpo é lido aqui, com teto, antes de desserializar (o atributo sozinho só vale no Kestrel).
        revisions.MapPut(string.Empty, async (Guid id, Guid revisionId, HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<SaveRevisionInput>(request, json.Value.SerializerOptions, ct);
                return read.Error is { } refused ? refused : (await service.SaveAsync(id, revisionId, read.Body!, ct)).ToHttpResult();
            })
            .Accepts<SaveRevisionInput>("application/json")
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorSavePolicy.Name)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(RegistryLimits.MaxBodyBytes))
            .WithName("SaveConfiguratorRevision").Produces<RevisionView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        // CFG-02a CA 6: excluir cálculo em uso pede confirmação (422 in_use com a lista); sai pelo mesmo salvar, com o mesmo teto de taxa.
        // Corpo de até 4 KB (413 acima) e a mesma partição de taxa do salvar (ConfiguratorSavePolicy), para não dobrar a cota.
        revisions.MapPost("/variables/{variableId:guid}/delete", async (Guid id, Guid revisionId, Guid variableId, HttpRequest request, ConfiguratorRevisionService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<DeleteVariableInput>(request, json.Value.SerializerOptions, ct, MaxDeleteBodyBytes);
                return read.Error is { } refused ? refused : (await service.DeleteVariableAsync(id, revisionId, variableId, read.Body!, ct)).ToHttpResult();
            })
            .Accepts<DeleteVariableInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxDeleteBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorSavePolicy.Name)
            .WithName("DeleteConfiguratorVariable").Produces<RevisionView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        revisions.MapGet("/release-preview", async (Guid id, Guid revisionId, ConfiguratorRevisionService service, CancellationToken ct) => (await service.PreviewReleaseAsync(id, revisionId, ct)).ToHttpResult())
            .RequirePermission("configurator.view").WithName("GetConfiguratorReleasePreview").Produces<ReleasePreview>();
        // CFG-02b: simular roda o motor sobre a revisão gravada e não grava nada. Corpo de até 16 KB (só as respostas ou o id de um cenário; 413 acima),
        // cota de 30 por minuto por usuário (429 com Retry-After) e, além dela, os semáforos por tenant e global do cálculo (429 calculation_busy).
        revisions.MapPost("/simulate", async (Guid id, Guid revisionId, HttpRequest request, HttpContext http, ConfiguratorSimulationService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<SimulateInput>(request, json.Value.SerializerOptions, ct, MaxSimulateBodyBytes);
                if (read.Error is { } refused)
                {
                    return refused;
                }

                var result = await service.SimulateAsync(id, revisionId, read.Body!, ct);
                if (result.IsFailure && result.Error!.Code == "calculation_busy")
                {
                    http.Response.Headers.RetryAfter = "1";
                }

                return result.ToHttpResult();
            })
            .Accepts<SimulateInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxSimulateBodyBytes))
            .RequirePermission("configurator.view").RequireRateLimiting(ConfiguratorSimulatePolicy.Name)
            .WithName("SimulateConfiguratorRevision").Produces<SimulationView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        // CFG-02c: casos de teste. "Rodar" (todos ou um cenário) usa a mesma cota do Simular e os semáforos do cálculo; promover, voltar a cenário e gravar o
        // resultado atual mudam só o rascunho (404 test_case_not_found para cenário de outra revisão ou inexistente). Ninguém aqui vê custo, preço ou saldo.
        revisions.MapPost("/test-cases/run", async (Guid id, Guid revisionId, HttpRequest request, HttpContext http, ConfiguratorTestCaseService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ReadLimitedJsonAsync<RunCasesInput>(request, json.Value.SerializerOptions, ct, MaxSimulateBodyBytes);
                if (read.Error is { } refused)
                {
                    return refused;
                }

                var result = await service.RunAsync(id, revisionId, read.Body!, ct);
                if (result.IsFailure && result.Error!.Code == "calculation_busy")
                {
                    http.Response.Headers.RetryAfter = "1";
                }

                return result.ToHttpResult();
            })
            .Accepts<RunCasesInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxSimulateBodyBytes))
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorSimulatePolicy.Name)
            .WithName("RunConfiguratorTestCases").Produces<TestCaseRunView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        revisions.MapPost("/scenarios/{scenarioId:guid}/promote", async (Guid id, Guid revisionId, Guid scenarioId, PromoteCaseInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.PromoteTestCaseAsync(id, revisionId, scenarioId, input, ct)).ToHttpResult())
            .RequirePermission("configurator.edit").RequireRateLimiting(ConfiguratorSimulatePolicy.Name)
            .WithName("PromoteConfiguratorTestCase").Produces<RevisionView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        // CFG-E2 (revisão de segurança M-1): trocar o esperado ou tirar um caso da trava anula a conferência da liberação, então pede quem aprova (segregação de função).
        revisions.MapPost("/test-cases/{scenarioId:guid}/accept-current", async (Guid id, Guid revisionId, Guid scenarioId, AcceptCaseInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.AcceptCurrentResultAsync(id, revisionId, scenarioId, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").RequireRateLimiting(ConfiguratorSimulatePolicy.Name)
            .WithName("AcceptConfiguratorTestCaseResult").Produces<RevisionView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        revisions.MapPost("/test-cases/{scenarioId:guid}/demote", async (Guid id, Guid revisionId, Guid scenarioId, VersionInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.DemoteTestCaseAsync(id, revisionId, scenarioId, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").WithName("DemoteConfiguratorTestCase").Produces<RevisionView>();
        // CFG-02e CA 1 e 2: exportar entrega o segredo industrial do tenant, então pede "approve" e 2FA recente (403 two_factor_required), fica na auditoria com o
        // hash do arquivo e sai como anexo, sem cache e sem farejar o tipo.
        revisions.MapGet("/export", async (Guid id, Guid revisionId, HttpContext http, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.ExportAsync(id, revisionId, ct)).ToHttpResult(file =>
                {
                    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    http.Response.Headers.CacheControl = "no-store";
                    return Results.File(file.Content, "application/json; charset=utf-8", file.FileName);
                }))
            .RequirePermission("configurator.approve").RequireRecentTwoFactor().RequireRateLimiting(ConfiguratorExportPolicy.Name)
            .WithName("ExportConfiguratorRevision").Produces<byte[]>(StatusCodes.Status200OK, "application/json").ProducesProblem(StatusCodes.Status429TooManyRequests);
        // E-1: liberar pede 2FA recente (antes da chave de idempotência, para a recusa não gastá-la).
        revisions.MapPost("/release", async (Guid id, Guid revisionId, VersionInput input, HttpContext http, ConfiguratorRevisionService service, CancellationToken ct) =>
            {
                var result = await service.ReleaseAsync(id, revisionId, input, ct);
                if (result.IsFailure && result.Error!.Code == "calculation_busy")
                {
                    http.Response.Headers.RetryAfter = "5";
                }

                return result.ToHttpResult();
            })
            .RequirePermission("configurator.approve").RequireRecentTwoFactor().WithName("ReleaseConfiguratorRevision").Produces<RevisionView>();
        revisions.MapPost("/revise", async (Guid id, Guid revisionId, VersionInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.ReviseAsync(id, revisionId, input, ct)).ToHttpResult(saved => Results.Created($"{Base}{id}/revisions/{saved.Id}", saved)))
            .RequirePermission("configurator.edit").RequireIdempotencyKey().WithName("ReviseConfiguratorRevision").Produces<RevisionView>(StatusCodes.Status201Created);
        revisions.MapPost("/discard", async (Guid id, Guid revisionId, VersionInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.DiscardAsync(id, revisionId, input, ct)).ToHttpResult())
            .RequirePermission("configurator.delete").WithName("DiscardConfiguratorRevision");
        revisions.MapPost("/constants/validate", async (Guid id, Guid revisionId, ValidateConstantsInput input, ConfiguratorRevisionService service, CancellationToken ct) =>
                (await service.ValidateConstantsAsync(id, revisionId, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").WithName("ValidateConfiguratorConstants").Produces<RevisionView>();
    }

    /// <summary>
    /// Antes da chave de idempotência (revisão M-1): o arquivo acima de 2 MB é recusado (422) sem a cópia do corpo para o hash e sem gravar a chave. O teto do
    /// corpo inteiro (413) vem antes de tudo, do <see cref="ConfiguratorBodyLimitStartupFilter"/>.
    /// </summary>
    private static async ValueTask<object?> RefuseOversizedFile(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.Arguments.OfType<ImportInput>().FirstOrDefault() is { File.Length: > ConfiguratorFileLimits.MaxBytes }
            ? ConfiguratorRevisionService.FileTooLarge().ToProblem()
            : await next(context);

    private const int MaxDeleteBodyBytes = 4 * 1024;

    private const int MaxSimulateBodyBytes = 16 * 1024;

    /// <summary>Corpo da prévia do exemplo: só código, nome e itens escolhidos.</summary>
    private const int MaxSampleBodyBytes = 64 * 1024;

    /// <summary>Corpo da importação: o arquivo (até 2 MB, conferido depois) dentro de um JSON, com folga para o escape de aspas e quebras de linha.</summary>
    private const int MaxImportBodyBytes = 6 * 1024 * 1024;

    private static IResult TooLarge(int maxBytes) => maxBytes == RegistryLimits.MaxBodyBytes
        ? Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "O conteúdo enviado passa de 2 MB.",
            detail: "O conteúdo enviado passa de 2 MB. Divida as tabelas em mais de um salvamento.", extensions: new Dictionary<string, object?> { ["code"] = "payload_too_large" })
        : maxBytes == MaxImportBodyBytes
        ? Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "O arquivo é grande demais.",
            detail: "O arquivo é grande demais. Um arquivo do configurador tem até 2 MB.", extensions: new Dictionary<string, object?> { ["code"] = "payload_too_large" })
        : Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "O conteúdo enviado é grande demais.",
            detail: "O conteúdo enviado é grande demais para esta ação. Recarregue a tela e tente de novo.", extensions: new Dictionary<string, object?> { ["code"] = "payload_too_large" });

    private static IResult BadBody() => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Não foi possível ler o conteúdo enviado.",
        detail: "Não foi possível ler o conteúdo enviado. Recarregue a tela e tente de novo.", extensions: new Dictionary<string, object?> { ["code"] = "invalid_body" });

    internal static async Task<(T? Body, IResult? Error)> ReadLimitedJsonAsync<T>(HttpRequest request, JsonSerializerOptions options, CancellationToken ct, int maxBytes = RegistryLimits.MaxBodyBytes)
        where T : class
    {
        if (request.ContentLength > maxBytes)
        {
            return (null, TooLarge(maxBytes));
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return (null, TooLarge(maxBytes));
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException ex)
        {
            return (null, ex.StatusCode == StatusCodes.Status413PayloadTooLarge ? TooLarge(maxBytes) : BadBody());
        }

        try
        {
            var span = buffer.TryGetBuffer(out var segment) ? segment.AsSpan() : buffer.ToArray().AsSpan();
            var body = JsonSerializer.Deserialize<T>(span, options);
            return body is null ? (null, BadBody()) : (body, null);
        }
        catch (JsonException)
        {
            return (null, BadBody());
        }
    }

    private static IResult ConfiguratorRulesProblem() => ConfiguratorRules.NotFound().ToProblem();
}
