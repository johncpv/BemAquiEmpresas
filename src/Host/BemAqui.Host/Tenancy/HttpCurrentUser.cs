using System.Security.Claims;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Security;

namespace BemAqui.Host.Tenancy;

/// <summary>
/// Usuário do request: <c>sub</c> do token (FND-04) e IP real (forwarded headers confiáveis, FND-02b). Para aplicativo conectado (INT-01 CA 18),
/// o usuário é quem autorizou e a conexão vai em <see cref="ConnectionId"/>. Sem request (job ou CLI), dentro de um roteiro de demonstração
/// (DEMO-03), é o usuário do roteiro que está agindo, e só se o tenant do escopo é de demonstração e é o do roteiro (B5).
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor, BemAqui.BuildingBlocks.Tenancy.TenantContextHolder tenant) : ICurrentUser
{
    public Guid? UserId =>
        accessor.HttpContext is null
            ? BemAqui.BuildingBlocks.Demo.ScriptScope.For(tenant.Resolved)?.ActorUserId
            : AppClaims.GrantorOf(accessor.HttpContext.User) is { } grantor
                ? grantor
                : Guid.TryParse(accessor.HttpContext?.User.FindFirstValue("sub") ?? accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public Guid? ConnectionId => AppClaims.ConnectionOf(accessor.HttpContext?.User);
}
