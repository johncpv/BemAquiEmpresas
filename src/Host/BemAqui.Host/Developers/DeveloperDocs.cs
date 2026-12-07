using System.Net;
using System.Security.Cryptography;
using System.Text;
using Markdig;

namespace BemAqui.Host.Developers;

/// <summary>
/// Documentação pública do contrato financeiro dos aplicativos parceiros (INT-16, adendo de 07/12/2026 à ADR 0009): <c>GET /developers</c> (o guia do integrador em
/// HTML) e <c>GET /developers/{arquivo}</c> (o OpenAPI <c>partner-finance-v1</c>, o changelog e o guia em Markdown). Só no host da plataforma, sem login, só leitura e
/// sem dado de tenant: os arquivos são os do repositório, embutidos no build (<c>docs/integracoes/api-financeira</c>); nada é lido do banco nem da requisição.
/// </summary>
public static class DeveloperDocs
{
    public const string Path = "/developers";

    /// <summary>Página de erro e de recurso inexistente: a mesma para qualquer nome fora da lista.</summary>
    private const string NotFoundText = "Endereço não encontrado.";

    private const string Css = """
        :root{color-scheme:light dark;--fg:#1b2430;--muted:#5b6675;--bg:#f6f7f9;--card:#fff;--line:#d9dee5;--accent:#2f55d4}
        @media (prefers-color-scheme:dark){:root{--fg:#e6e9ee;--muted:#a3acb9;--bg:#12161c;--card:#1a2028;--line:#2c343f;--accent:#7f9bff}}
        *{box-sizing:border-box}body{margin:0;font-family:Archivo,system-ui,-apple-system,"Segoe UI",sans-serif;color:var(--fg);background:var(--bg);line-height:1.55}
        header{background:#1b2430;color:#f6f7f9;padding:1rem 1.5rem}header a{color:#f6f7f9}header nav{display:flex;flex-wrap:wrap;gap:1rem;margin-top:.5rem;font-size:.95rem}
        main{max-width:960px;margin:0 auto;padding:1.5rem;background:var(--card);border-left:1px solid var(--line);border-right:1px solid var(--line)}
        a{color:var(--accent)}h1,h2,h3{line-height:1.25}h2{margin-top:2rem;border-bottom:1px solid var(--line);padding-bottom:.25rem}
        table{border-collapse:collapse;width:100%;margin:1rem 0;font-size:.92rem;font-variant-numeric:tabular-nums}th,td{border:1px solid var(--line);padding:.4rem .6rem;text-align:left;vertical-align:top}
        code{font-family:ui-monospace,Consolas,monospace;font-size:.9em}pre{background:var(--bg);border:1px solid var(--line);padding:.75rem;overflow:auto}
        footer{max-width:960px;margin:0 auto;padding:1rem 1.5rem;color:var(--muted);font-size:.85rem}
        """;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoIdentifiers().DisableHtml().Build();

    /// <summary>Arquivos servidos em <c>/developers/{arquivo}</c>: nome fixo → conteúdo e tipo. Fora da lista, 404.</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, (byte[] Body, string ContentType, string ETag)>> Files = new(Load);

    public static void MapDeveloperDocs(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapMethods(Path, ["GET", "HEAD"], (HttpContext http) => Serve(http, "index.html")).AllowAnonymous().ExcludeFromDescription();
        app.MapMethods(Path + "/{arquivo}", ["GET", "HEAD"], (HttpContext http, string arquivo) => Serve(http, arquivo)).AllowAnonymous().ExcludeFromDescription();
    }

    /// <summary>Rota pública da documentação (o <c>TenantResolutionMiddleware</c> só a deixa passar no host da plataforma).</summary>
    public static bool IsDeveloperPath(PathString path) => path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase);

    private static IResult Serve(HttpContext http, string name)
    {
        if (!Files.Value.TryGetValue(name, out var file))
        {
            return Results.Text(NotFoundText, "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound);
        }

        var etag = file.ETag;
        http.Response.Headers.CacheControl = "public, max-age=300";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Contains(etag))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.Bytes(file.Body, file.ContentType);
    }

    private static Dictionary<string, (byte[] Body, string ContentType, string ETag)> Load()
    {
        var guide = Resource("guia-do-integrador.md");
        var changelog = Resource("CHANGELOG.md");
        var openApi = Resource("partner-finance-v1.json");
        return new Dictionary<string, (byte[], string, string)>(StringComparer.Ordinal)
        {
            ["index.html"] = Entry(Page("Guia do integrador", guide), "text/html; charset=utf-8"),
            ["changelog"] = Entry(Page("Changelog do contrato", changelog), "text/html; charset=utf-8"),
            ["partner-finance-v1.json"] = Entry(Encoding.UTF8.GetBytes(openApi), "application/json; charset=utf-8"),
            ["guia-do-integrador.md"] = Entry(Encoding.UTF8.GetBytes(guide), "text/markdown; charset=utf-8"),
            ["CHANGELOG.md"] = Entry(Encoding.UTF8.GetBytes(changelog), "text/markdown; charset=utf-8"),
            ["estilo.css"] = Entry(Encoding.UTF8.GetBytes(Css), "text/css; charset=utf-8"),
        };
    }

    private static (byte[] Body, string ContentType, string ETag) Entry(byte[] body, string contentType) =>
        (body, contentType, "\"" + Convert.ToHexStringLower(SHA256.HashData(body))[..16] + "\"");

    /// <summary>Markdown do repositório em HTML, sem HTML cru (<c>DisableHtml</c>) e sem script: a CSP padrão da API vale (estilo só de <c>/developers/estilo.css</c>).</summary>
    private static byte[] Page(string title, string markdown)
    {
        var body = Markdown.ToHtml(markdown, Pipeline);
        var html = $"""
            <!DOCTYPE html>
            <html lang="pt-BR">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="index, follow">
            <title>{WebUtility.HtmlEncode(title)} · API financeira BemAqui Empresas</title>
            <link rel="stylesheet" href="{Path}/estilo.css">
            </head>
            <body>
            <header>
            <strong>BemAqui Empresas · API financeira para aplicativos parceiros (partner-finance-v1)</strong>
            <nav>
            <a href="{Path}">Guia do integrador</a>
            <a href="{Path}/partner-finance-v1.json" download>Baixar o OpenAPI (partner-finance-v1.json)</a>
            <a href="{Path}/changelog">Changelog</a>
            <a href="{Path}/guia-do-integrador.md">Guia em Markdown</a>
            </nav>
            </header>
            <main>
            {body}
            </main>
            <footer>Documentação pública, só leitura. Nenhum dado de empresa aparece aqui; os exemplos usam valores fictícios.</footer>
            </body>
            </html>
            """;
        return Encoding.UTF8.GetBytes(html);
    }

    private static string Resource(string name)
    {
        var assembly = typeof(DeveloperDocs).Assembly;
        using var stream = assembly.GetManifestResourceStream("Developers." + name)
            ?? throw new InvalidOperationException("Documentação do integrador ausente no build: " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Garante que a carga funcione na subida (arquivo faltando derruba o Host, como a ajuda).</summary>
    public static void EnsureLoaded() => _ = Files.Value.Count;
}
