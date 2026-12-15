using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Sandbox;

/// <summary>
/// Tetos diários em memória das empresas de teste (INT-12a CA 10, P8): consultas de CNPJ/CEP pela <c>public-data</c> e escritas na API de integração (revisão de
/// segurança, I3). Por processo e por dia UTC; reiniciar o processo zera o dia (aceito: é teto de abuso, não de cobrança; ADR 0058 §18). Empresa real nunca
/// passa por aqui.
/// </summary>
public sealed class SandboxQuota(IOptions<SandboxOptions> options, TimeProvider clock, IOptions<Demo.DemoOptions>? demo = null)
{
    private readonly ConcurrentDictionary<string, int> used = new(StringComparer.Ordinal);

    /// <summary>Consome uma consulta pública do dia; falso quando o teto do dia acabou.</summary>
    public bool TryTakePublicLookup(Guid tenantId, bool demoTenant = false) =>
        TryTake("lookup", tenantId, demoTenant ? (demo?.Value ?? new Demo.DemoOptions()).PublicLookupsPerDay : options.Value.PublicLookupsPerDay);

    /// <summary>Consome uma escrita do dia na API de integração; falso quando o teto do dia acabou.</summary>
    public bool TryTakeIntegrationWrite(Guid tenantId) => TryTake("write", tenantId, options.Value.IntegrationWritesPerDay);

    private bool TryTake(string kind, Guid tenantId, int limit)
    {
        var day = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var key = kind + ":" + tenantId.ToString("N") + ":" + day;
        var count = used.AddOrUpdate(key, 1, (_, current) => current + 1);
        if (used.Count > 10_000)
        {
            foreach (var old in used.Keys.Where(k => !k.EndsWith(day, StringComparison.Ordinal)).ToList())
            {
                used.TryRemove(old, out _);
            }
        }

        return count <= Math.Max(0, limit);
    }
}
