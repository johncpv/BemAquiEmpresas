using Microsoft.AspNetCore.Http;

namespace BemAqui.BuildingBlocks.Sandbox;

/// <summary>Rotas que o middleware de tenant trata de forma especial no ambiente de teste (INT-12a CA 3, 12 e 15).</summary>
public static class SandboxRoutes
{
    /// <summary>Grupo das rotas do sandbox na API de integração: 404 em empresa real e com o sandbox desligado (CA 3 e 15).</summary>
    public const string Prefix = "/api/v1/integration/sandbox";

    /// <summary>
    /// Escritas que levam certificado ou credencial real (CA 12): recusadas em empresa de teste pelo middleware, antes de ler o corpo. Todo o cadastro do
    /// Banco Inter (criar, salvar, trocar) e o envio do certificado A1 do fiscal.
    /// </summary>
    public static readonly IReadOnlyList<string> CertificateUploadPrefixes = ["/api/v1/settings/integrations/inter", "/api/v1/fiscal/settings/certificate"];

    public static bool IsSandboxRoute(PathString path) => path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsCertificateUpload(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method)
            && CertificateUploadPrefixes.Any(p => request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
    }
}
