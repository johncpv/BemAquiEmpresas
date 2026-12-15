using BemAqui.BuildingBlocks.Integration;
using BemAqui.Platform.Application.PartnerApps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Platform.Infrastructure.PartnerApps;

/// <summary>
/// Logo do aplicativo parceiro lido sob demanda (INT-06b CA 5): consulta projetada só das duas colunas do logo, com cache em memória de 5 minutos (inclusive o
/// "não tem"), e nunca na carga de 30 s da foto. Só PNG ou JPEG com a assinatura do arquivo conferida; qualquer outro tipo (SVG inclusive) volta como "sem logo",
/// e a tela usa as iniciais (D6).
/// </summary>
public sealed class CatalogPartnerAppLogos(IServiceScopeFactory scopes, IMemoryCache cache) : IPartnerAppLogos
{
    public static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);

    /// <summary>Teto do logo servido; maior que isso é tratado como "sem logo" (o envio da INT-11 limita igual).</summary>
    public const int MaxBytes = PartnerAppLogoRules.MaxBytes;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];

    public async Task<PartnerAppLogo?> GetAsync(string clientId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        var key = PartnerAppLogoRules.CacheKey(clientId);
        if (cache.TryGetValue(key, out PartnerAppLogo? cached))
        {
            return cached;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPartnerAppsDb>();
        var row = await db.PartnerApps.AsNoTracking().Where(a => a.ClientId == clientId && a.Logo != null)
            .Select(a => new { a.Logo, a.LogoContentType }).FirstOrDefaultAsync(cancellationToken);
        var logo = row?.Logo is { Length: > 0 and <= MaxBytes } bytes && Accepted(row.LogoContentType, bytes) is { } type ? new PartnerAppLogo(bytes, type) : null;
        cache.Set(key, logo, CacheTime);
        return logo;
    }

    /// <summary>Tipo servido: <c>image/png</c> ou <c>image/jpeg</c> declarado e com a assinatura do formato; senão null.</summary>
    public static string? Accepted(string? contentType, ReadOnlySpan<byte> bytes)
    {
        var type = contentType?.Trim().ToLowerInvariant();
        return type switch
        {
            "image/png" when bytes.StartsWith(PngSignature) => "image/png",
            "image/jpeg" when bytes.StartsWith(JpegSignature) => "image/jpeg",
            _ => null,
        };
    }
}
