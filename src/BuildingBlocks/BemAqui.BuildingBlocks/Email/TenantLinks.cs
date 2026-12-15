using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Tenancy;

namespace BemAqui.BuildingBlocks.Email;

/// <summary>
/// Link absoluto para o app do tenant, sempre com o host primário do catálogo (FND-08 CA 6): nunca com o
/// cabeçalho Host da requisição, que um atacante pode forjar para roubar tokens de convite e redefinição.
/// </summary>
public sealed class TenantLinks(TenantContextHolder tenant)
{
    public string Absolute(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var host = tenant.Resolved?.PrimaryHost;
        if (string.IsNullOrEmpty(host) && ScriptScope.For(tenant.Resolved) is not null)
        {
            // Tenant modelo de demonstração (DEMO-03) não tem domínio no catálogo: o roteiro roda os casos de uso que avisam por e-mail, e o link é só ilustrativo.
            host = "modelo.demo.invalid";
        }

        if (string.IsNullOrEmpty(host))
        {
            throw new InvalidOperationException("Link de e-mail sem tenant no escopo.");
        }

        return "https://" + host + (path.StartsWith('/') ? path : "/" + path);
    }
}
