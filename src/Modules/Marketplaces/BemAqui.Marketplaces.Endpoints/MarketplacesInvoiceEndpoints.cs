using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Emitir todas (N)" e a emissão uma a uma: a prévia dos pedidos escolhidos (MKT-00p CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelInvoicePreviewRequest(IReadOnlyList<Guid> OrderIds);

/// <summary>Uma nota do conjunto: o pedido do canal, a nota e a versão que a prévia mostrou.</summary>
public sealed record ChannelInvoiceIssueItemRequest(Guid OrderId, Guid InvoiceId, uint Version);

/// <summary>A execução depois da confirmação única (MKT-00p CA 6 e 7).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelInvoiceIssueRequest(IReadOnlyList<ChannelInvoiceIssueItemRequest> Items);

/// <summary>Parâmetros da nota da conta (MKT-00p CA 4): "Emitir a nota a partir de" (<c>Paid</c> ou <c>Picked</c>) e o CNPJ do intermediador.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelInvoiceParametersRequest(string InvoiceFrom, string? IntermediaryCnpj, uint Version);

/// <summary>
/// Rotas da nota do pedido do canal (MKT-00p). Ver as etapas e a lista com <c>marketplaces.view</c>; a prévia e a emissão com <c>marketplaces.view</c> <b>e</b>
/// <c>fiscal.create</c> (quem emite é o Fiscal); reenviar a nota ao canal e os parâmetros da nota com <c>marketplaces.edit</c>. Pedido e conta pelo id, no banco do
/// tenant: inexistente, de outra empresa ou que não é de canal responde 404, igual.
/// </summary>
internal static class MarketplacesInvoiceEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesInvoiceEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/marketplaces/orders").WithTags("Canais de venda").RequireModule("marketplaces")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        group.MapGet("/stages", async (Guid? accountId, ChannelInvoiceService invoices, CancellationToken ct) => Results.Ok(await invoices.CountsAsync(accountId, ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderStages").Produces<ChannelOrderStageCounts>();
        group.MapGet("/by-stage", async (string stage, Guid? accountId, int? page, int? pageSize, ChannelInvoiceService invoices, ChannelOrderService orders,
                CancellationToken ct) =>
            {
                // A etapa vem pelo nome ("ToInvoice"), como as outras situações das listas; número ou nome desconhecido: 422.
                if (int.TryParse(stage, out _) || !Enum.TryParse<ChannelOrderStage>(stage, false, out var parsed) || !Enum.IsDefined(parsed))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["stage"] = ["Etapa desconhecida."] }, statusCode: StatusCodes.Status422UnprocessableEntity);
                }

                var request = new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize();
                var (rows, total) = await invoices.StagePageAsync(accountId, parsed, request, ct);
                var items = await orders.ItemsAsync([.. rows.Select(r => (r.Order, (ChannelOrderStage?)r.Stage))], ct);
                return Results.Ok(new ChannelOrdersPageDto(items, request.Page, request.PageSize, total));
            })
            .RequirePermission("marketplaces.view").WithName("ListChannelOrdersByStage").Produces<ChannelOrdersPageDto>();
        group.MapPost("/invoices/preview", async (ChannelInvoicePreviewRequest request, ChannelInvoiceService invoices, CancellationToken ct) =>
                (await invoices.PreviewAsync(request.OrderIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").RequirePermission("fiscal.create").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("PreviewChannelOrderInvoices").Produces<ChannelInvoicePreview>();
        group.MapPost("/invoices/issue", async (ChannelInvoiceIssueRequest request, ChannelInvoiceService invoices, CancellationToken ct) =>
                (await invoices.IssueAsync([.. (request.Items ?? []).Select(i => new ChannelInvoiceIssueLine(i.OrderId, i.InvoiceId, i.Version))], ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").RequirePermission("fiscal.create").RequireRateLimiting(MarketplacesRetryPolicy.Name)
            .WithName("IssueChannelOrderInvoices").Produces<ChannelInvoiceIssueResult>();
        group.MapPost("/{id:guid}/invoice/resend", async (Guid id, ChannelInvoiceService invoices, ChannelOrderService orders, CancellationToken ct) =>
            {
                var resent = await invoices.ResendAsync(id, ct);
                return resent.IsFailure ? resent.ToHttpResult() : (await orders.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("ResendChannelOrderInvoice").Produces<ChannelOrderDetail>();
        // MKT-00p3: "Enviar o XML da nota" emitida por fora. marketplaces.edit na rota; fiscal.create (com o módulo fiscal liberado) no serviço. Teto do corpo no
        // servidor (2 MB + o envelope); o arquivo é lido em memória até o teto e só então vai à triagem e à conferência.
        group.MapPost("/{id:guid}/invoice/external", async (Guid id, [FromForm] ExternalInvoiceForm form, ChannelExternalInvoiceService external, ChannelOrderService orders,
                CancellationToken ct) =>
            {
                if (form.File is not { Length: > 0 } file)
                {
                    return Error.Validation("external_invoice_file", "Escolha o arquivo XML da nota.", new Dictionary<string, string[]> { ["file"] = ["Escolha o arquivo XML da nota."] }).ToProblem();
                }

                if (await ReadFileAsync(file, IOutsideInvoiceReader.MaxBytes, ct) is not { } content)
                {
                    return Error.Validation("external_invoice_size", "O arquivo precisa ter até 2 MB.", new Dictionary<string, string[]> { ["file"] = ["O arquivo precisa ter até 2 MB."] }).ToProblem();
                }

                var sent = await external.SubmitAsync(id, new ChannelExternalInvoiceInput(file.FileName, content, form.Confirm, form.Reason), ct);
                return sent.IsFailure ? sent.ToHttpResult() : (await orders.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesSheetPolicy.Name).DisableAntiforgery().Accepts<ExternalInvoiceForm>("multipart/form-data")
            .WithMetadata(new RequestSizeLimitAttribute(UploadLimit), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = UploadLimit, ValueCountLimit = 8, MultipartHeadersLengthLimit = 8192 })
            .WithName("SendChannelOrderExternalInvoice").Produces<ChannelOrderDetail>();

        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/{id:guid}/invoice-parameters", async (Guid id, ChannelInvoiceService invoices, CancellationToken ct) =>
                (await invoices.GetParametersAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelInvoiceParameters").Produces<ChannelInvoiceParameters>();
        accounts.MapPut("/{id:guid}/invoice-parameters", async (Guid id, ChannelInvoiceParametersRequest request, ChannelInvoiceService invoices, CancellationToken ct) =>
                (await invoices.SetParametersAsync(id, new ChannelInvoiceParametersInput(request.InvoiceFrom, request.IntermediaryCnpj, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelInvoiceParameters").Produces<ChannelInvoiceParameters>();
        return api;
    }

    /// <summary>Teto do corpo do envio do XML: o teto do arquivo mais o envelope do multipart.</summary>
    private const long UploadLimit = IOutsideInvoiceReader.MaxBytes + 64 * 1024;

    /// <summary>Lê o arquivo em memória até o teto; passou, nulo (o nome só vira o nome do anexo, já limpo pela triagem).</summary>
    private static async Task<byte[]?> ReadFileAsync(IFormFile file, long max, CancellationToken ct)
    {
        if (file.Length > max)
        {
            return null;
        }

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}

/// <summary>
/// "Enviar o XML da nota" (<c>multipart/form-data</c>, MKT-00p3): o arquivo, a confirmação de que a nota vai mesmo com diferença do pedido e o motivo (exigido na
/// confirmação e na troca do XML antes de o canal aceitar).
/// </summary>
public sealed class ExternalInvoiceForm
{
    [FromForm(Name = "file")]
    public IFormFile? File { get; set; }

    [FromForm(Name = "confirm")]
    public bool Confirm { get; set; }

    [FromForm(Name = "reason")]
    public string? Reason { get; set; }

    public override string ToString() => "ExternalInvoiceForm(***)";
}
