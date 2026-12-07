using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// INT-17 (B5 da revisão de segurança): o coletor da evidência do checklist só abre empresa de teste liberada para o próprio aplicativo. Empresa real liberada ao
/// aplicativo nunca é aberta (nem com registro do aplicativo no banco dela), e a empresa de teste de outro aplicativo não entra.
/// </summary>
public partial class SandboxTests
{
    /// <summary>Anota cada tenant que o coletor abre.</summary>
    private sealed class RecordingScopes(ITenantScopeFactory inner) : ITenantScopeFactory
    {
        public List<Guid> Opened { get; } = [];

        public Task<AsyncServiceScope> CreateScopeAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
        {
            Opened.Add(tenant.Id);
            return inner.CreateScopeAsync(tenant, cancellationToken);
        }
    }

    private static PartnerApp EvidenceApp(string clientId) => new()
    {
        ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
        AllowedScopes = ["parties.view", "parties.create"], EventTypes = [], Status = PartnerAppStatus.Certifying, CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task Coletor_da_homologacao_nao_abre_empresa_real_nem_empresa_de_teste_de_outro_aplicativo()
    {
        var sandbox = await SandboxAsync();
        var mine = EvidenceApp("evid-" + Guid.NewGuid().ToString("N")[..8]);
        var others = EvidenceApp("evid-" + Guid.NewGuid().ToString("N")[..8]);
        await using (var scope = Sandboxed.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            catalog.PartnerApps.AddRange(mine, others);
            catalog.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = mine.Id, ReleasedAt = DateTimeOffset.UtcNow });
            catalog.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = sandbox.Id, PartnerAppId = others.Id, ReleasedAt = DateTimeOffset.UtcNow });
            await catalog.SaveChangesAsync();
        }

        // A empresa real tem um registro do aplicativo: se fosse aberta, o fato apareceria.
        var resolver = Sandboxed.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var real = (await resolver.FindByIdAsync(tenancy.TenantA.Id))!.Tenant;
        await using (var tenantScope = await Sandboxed.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(real))
        {
            var scopeText = "PUT /api/v1/integration/parties/{externalId} app:" + mine.ClientId;
            await tenantScope.ServiceProvider.GetRequiredService<BemAquiDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO shared.idempotency_records (key, scope, body_hash, status_code, created_at) VALUES ({Guid.NewGuid()}, {scopeText}, 'h', 200, {DateTimeOffset.UtcNow})");
        }

        await using (var scope = Sandboxed.Services.CreateAsyncScope())
        {
            var recording = new RecordingScopes(scope.ServiceProvider.GetRequiredService<ITenantScopeFactory>());
            var collector = ActivatorUtilities.CreateInstance<SandboxPartnerEvidenceCollector>(scope.ServiceProvider, recording);
            var since = DateTimeOffset.UtcNow.AddDays(-PartnerAppChecklist.WindowDays);

            var set = await collector.CollectAsync(mine.Id, mine.ClientId, since);
            set.Sandboxes.Should().BeEmpty("a única liberação do aplicativo é numa empresa real, e a empresa de teste é de outro aplicativo");
            set.Facts.Should().BeEmpty();
            recording.Opened.Should().BeEmpty("nenhum banco é aberto: nem a empresa real, nem a empresa de teste de outro aplicativo");

            // O outro aplicativo lê só a própria empresa de teste.
            var theirs = await collector.CollectAsync(others.Id, others.ClientId, since);
            theirs.Sandboxes.Should().ContainSingle().Which.Key.Should().Be(sandbox.Key);
            recording.Opened.Should().OnlyContain(id => id == sandbox.Id);
        }
    }
}
