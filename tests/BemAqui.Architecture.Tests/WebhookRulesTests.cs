using BemAqui.BuildingBlocks.Webhooks;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// FND-16 CA 1 e 4 (ADR 0031 §1): o handler de cada provedor fica no módulo dono (nunca no Host nem nos BuildingBlocks); só a
/// rota <c>/webhooks/*</c> resolve tenant pelo <c>tenantKey</c>; a rota não entra no OpenAPI do front.
/// </summary>
public class WebhookRulesTests
{
    public static IReadOnlyList<string> HandlersOutsideModules(IEnumerable<Type> types) =>
        types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IWebhookHandler).IsAssignableFrom(t))
            .Where(t => Solution.Classify(t.Assembly.GetName().Name ?? string.Empty) is not { Module: not null, Layer: "Application" or "Infrastructure" })
            .Select(t => $"{t.FullName} ({t.Assembly.GetName().Name}): handler de webhook fora do Application/Infrastructure do módulo dono")
            .ToList();

    private sealed class LooseHandler : IWebhookHandler
    {
        public Task<WebhookHandling> HandleAsync(WebhookEventContext context, CancellationToken cancellationToken) => Task.FromResult(WebhookHandling.Processed());
    }

    [Fact]
    public void Handler_de_webhook_so_no_modulo_dono() =>
        HandlersOutsideModules(Solution.Assemblies.SelectMany(a => a.GetTypes())).Should().BeEmpty();

    [Fact]
    public void Regra_acusa_handler_fora_de_modulo() =>
        HandlersOutsideModules([typeof(LooseHandler)]).Should().ContainSingle();

    /// <summary>Pastas que não são código C# da solução: a varredura não desce nelas (o node_modules do front estourava a memória).</summary>
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "dist", ".git" };

    private static IEnumerable<string> CsFiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
        {
            yield return file;
        }

        foreach (var child in Directory.EnumerateDirectories(directory).Where(d => !SkippedDirectories.Contains(Path.GetFileName(d))))
        {
            foreach (var file in CsFiles(child))
            {
                yield return file;
            }
        }
    }

    private static IEnumerable<(string File, string Content)> Sources() =>
        CsFiles(Path.Combine(Solution.RootDirectory, "src"))
            .Select(f => (Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact]
    public void So_a_rota_de_webhook_resolve_tenant_pelo_tenantKey()
    {
        var users = Sources().Where(s => s.Content.Contains("IWebhookTenantKeys>().ResolveAsync", StringComparison.Ordinal) || s.Content.Contains("tenantKeys.ResolveAsync", StringComparison.Ordinal))
            .Select(s => s.File).ToList();

        users.Should().Equal("src/BuildingBlocks/BemAqui.BuildingBlocks/Webhooks/WebhookEndpoints.cs");
    }

    [Fact]
    public void Rota_de_webhook_e_mapeada_uma_vez_no_Host_e_fora_do_OpenAPI()
    {
        Sources().Count(s => s.Content.Contains(".MapWebhookReceiver()", StringComparison.Ordinal)).Should().Be(1);
        File.ReadAllText(Path.Combine(Solution.RootDirectory, "src", "Web", "openapi.json")).Should().NotContain("\"/webhooks/");
    }

    /// <summary>
    /// MKT-00c2 (ADR 0060 §5): a rota de avisos dos canais só escreve na caixa de entrada do catálogo. Ela não abre banco de empresa, não resolve tenant por
    /// chave da URL, não decifra segredo e não consulta liberação de módulo: quem acha a empresa dona é o job de entrega, pelo índice de vendedores.
    /// </summary>
    [Fact]
    public void Rota_de_avisos_de_canal_so_escreve_no_catalogo()
    {
        var route = Sources().Single(s => s.File == "src/Host/BemAqui.Host/Marketplaces/ChannelNoticeRoute.cs").Content;
        foreach (var forbidden in new[] { "ITenantScopeFactory", "TenantDbContext", "ISecretProtector", "IWebhookTenantKeys", "IsReleased", "WebhookReceiver" })
        {
            route.Should().NotContain(forbidden, "a rota de avisos só grava os quatro campos no catálogo");
        }

        Sources().Count(s => s.Content.Contains("MapChannelNoticeRoute(", StringComparison.Ordinal) && !s.File.EndsWith("ChannelNoticeRoute.cs", StringComparison.Ordinal))
            .Should().Be(1, "a rota é mapeada uma vez, no Host");
    }
}
