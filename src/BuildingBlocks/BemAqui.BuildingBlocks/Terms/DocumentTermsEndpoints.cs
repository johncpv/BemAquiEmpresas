using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>
/// Rotas da aba "Termos" de um documento (COM-10b), no grupo do módulo dono (que já tem o <c>RequireModule</c>): ver e prévia com a permissão de ver
/// o documento; trocar o modelo e salvar o texto com a de editar. Nenhuma ação nova no <c>ModuleCatalog</c>.
/// </summary>
public static class DocumentTermsEndpoints
{
    /// <summary>Teto do corpo das rotas de termos (revisão de segurança M1): o texto tem até 20.000 caracteres; 64 KB cobre com folga.</summary>
    public const long MaxBodyBytes = 64 * 1024;

    /// <summary>Corpo limitado a <see cref="MaxBodyBytes"/> (413 acima disso, antes de ler o JSON). Também nas rotas manuais do aditivo.</summary>
    public static RouteHandlerBuilder WithTermsBodyLimit(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes));

    public static RouteGroupBuilder MapDocumentTerms<THandler, TDoc>(this RouteGroupBuilder group, string name, string viewPermission, string editPermission)
        where THandler : DocumentTermsHandler<TDoc, Guid>
        where TDoc : class, ITermsDocument, IConcurrencyVersioned
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/{id:guid}/terms", async (Guid id, HttpContext http, CancellationToken ct) => (await Handler(http).GetAsync(id, ct)).ToHttpResult())
            .RequirePermission(viewPermission).WithName($"Get{name}Terms").Produces<DocumentTermsView>().WithTermsBodyLimit();
        group.MapPut("/{id:guid}/terms", async (Guid id, DocumentTermsInput input, HttpContext http, CancellationToken ct) => (await Handler(http).UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission(editPermission).WithName($"Update{name}Terms").Produces<DocumentTermsView>().WithTermsBodyLimit();
        group.MapPost("/{id:guid}/terms/preview", async (Guid id, DocumentTermsPreviewInput input, HttpContext http, CancellationToken ct) =>
                (await Handler(http).PreviewAsync(id, input, ct)).ToHttpResult())
            .RequirePermission(viewPermission).WithName($"Preview{name}Terms").Produces<TermsPreview>().WithTermsBodyLimit();
        return group;

        // O handler vem do escopo do pedido (um parâmetro genérico no delegate derruba o analisador de rotas do ASP.NET).
        static THandler Handler(HttpContext http) => http.RequestServices.GetRequiredService<THandler>();
    }
}
