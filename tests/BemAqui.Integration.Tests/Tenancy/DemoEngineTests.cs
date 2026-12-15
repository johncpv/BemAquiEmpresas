using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.DemoScripts;
using BemAqui.Identity.Application;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// DEMO-03 (ADR 0063 §3): o motor com um roteiro mínimo de 5 dias no ramo "oficina" (o motor não depende dos roteiros de ramo). Spike do relógio (CA 1): o
/// <see cref="TimeProvider"/> e o <see cref="ICurrentUser"/> resolvidos dentro do dia devolvem a hora simulada e o ator do roteiro. Modelo gerado e avançado
/// (CA 7 e 8), vitrine restaurada por <c>CREATE DATABASE … TEMPLATE</c> (CA 10 e 12) e recusa fora de demonstração, inclusive na empresa real (CA 5).
/// </summary>
public sealed class DemoEngineTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Branch = "oficina";
    private const string Password = "senha-de-teste-das-demos";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Guid? modelId;

    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-motor", b => b
        .UseSetting("Platform:Demo:Enabled", "true")
        .UseSetting("Platform:Demo:ShowcaseHostSuffix", "demo.localhost")
        .UseSetting("Platform:Demo:LabHostSuffix", "lab.localhost")
        .ConfigureTestServices(s => s.AddSingleton<IDemoScript, MinimalScript>()));

    private async Task<(Tenant Model, DemoModel State)> ModelAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (modelId is null)
            {
                await using var scope = Motor.Services.CreateAsyncScope();
                var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);
                var built = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(Branch, hash, rebuild: false, "teste");
                built.IsSuccess.Should().BeTrue(built.Error?.Message);
                modelId = built.Value.TenantId;
            }
        }
        finally
        {
            Gate.Release();
        }

        await using var read = Motor.Services.CreateAsyncScope();
        var catalog = read.ServiceProvider.GetRequiredService<IDemoCatalog>();
        return ((await catalog.FindDemoAsync(modelId.Value, CancellationToken.None))!, (await catalog.ModelAsync(modelId.Value, CancellationToken.None))!);
    }

    /// <summary>CA 1 e 7: cinco dias até ontem, cada um com a própria data no relógio e o ator do roteiro na auditoria; o dono nasce ativo com a senha.</summary>
    [Fact]
    public async Task Modelo_roda_os_dias_ate_ontem_com_o_relogio_e_o_ator_do_roteiro()
    {
        var (model, state) = await ModelAsync();
        var today = Motor.Services.CreateScope().ServiceProvider.GetRequiredService<DemoEngine>().Today();

        model.Key.Should().Be("modelo-oficina");
        model.DemoRole.Should().Be(DemoRole.Model);
        state.FirstDay.Should().Be(today.AddDays(-MinimalScript.Days));
        state.LastDay.Should().Be(today.AddDays(-1));
        state.ScriptVersion.Should().Be(MinimalScript.ScriptVersion);

        var days = MinimalScript.Seen.Where(s => s.TenantId == model.Id).ToList();
        days.Select(d => d.Day).Should().BeEquivalentTo(Enumerable.Range(1, MinimalScript.Days).Select(i => today.AddDays(-i)));
        days.Should().OnlyContain(d => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(d.Clock, BemAqui.BuildingBlocks.Time.BusinessTime.Zone).DateTime) == d.Day);
        days.Should().OnlyContain(d => d.Actor != null && d.Actor == d.Owner);
        MinimalScript.Seeded.Should().Contain(model.Id);
    }

    /// <summary>CA 8: avançar sem dia novo não roda nada de novo.</summary>
    [Fact]
    public async Task Avancar_um_modelo_em_dia_nao_repete_dia()
    {
        var (model, _) = await ModelAsync();
        var before = MinimalScript.Seen.Count(s => s.TenantId == model.Id);

        await using var scope = Motor.Services.CreateAsyncScope();
        var advanced = await scope.ServiceProvider.GetRequiredService<DemoEngine>().AdvanceModelAsync(model.Id, "teste");

        advanced.IsSuccess.Should().BeTrue(advanced.Error?.Message);
        MinimalScript.Seen.Count(s => s.TenantId == model.Id).Should().Be(before);
    }

    /// <summary>CA 10 e 12: a vitrine nasce do modelo (o dono e a senha vêm junto), abre o dia de hoje e volta ativa, com as etapas no registro.</summary>
    [Fact]
    public async Task Vitrine_e_restaurada_do_modelo_e_volta_ativa()
    {
        await ModelAsync();
        await using (var provision = Motor.Services.CreateAsyncScope())
        {
            var created = await provision.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(
                new ProvisionRequest(string.Empty, "Oficina Amostra (DEMO)", null, string.Empty, string.Empty, null, DemoRole: DemoRole.Showcase, DemoBranch: Branch));
            created.Success.Should().BeTrue(created.Error);
        }

        var showcase = await tenancy.FindAsync("demo-oficina");
        await using (var scope = Motor.Services.CreateAsyncScope())
        {
            var restored = await scope.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");
            restored.IsSuccess.Should().BeTrue(restored.Error?.Message);
        }

        (await tenancy.FindAsync("demo-oficina")).Status.Should().Be(TenantLifecycle.Active);
        MinimalScript.Opened.Should().Contain(showcase.Id);
        await using var check = Motor.Services.CreateAsyncScope();
        var runs = await check.ServiceProvider.GetRequiredService<IDemoCatalog>().RecentRunsAsync(20, CancellationToken.None);
        runs.Should().Contain(r => r.TenantId == showcase.Id && r.Kind == DemoRunKind.ShowcaseRestore && r.Status == DemoRunStatus.Succeeded
            && r.Steps.Contains("cópia do modelo") && r.Steps.Contains("reativação"));
    }

    /// <summary>[Segurança] CA 5: nenhum comando do motor toca empresa real nem de teste; o catálogo do motor nem devolve a empresa real.</summary>
    [Fact]
    public async Task Motor_recusa_empresa_real_e_chave_que_nao_e_de_demonstracao()
    {
        await using var scope = Motor.Services.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<DemoEngine>();
        var restore = scope.ServiceProvider.GetRequiredService<DemoRestore>();
        var catalog = scope.ServiceProvider.GetRequiredService<IDemoCatalog>();

        (await catalog.FindDemoAsync(tenancy.TenantA.Key, CancellationToken.None)).Should().BeNull();
        (await catalog.FindDemoAsync("konebras", CancellationToken.None)).Should().BeNull();
        (await catalog.FindDemoAsync(tenancy.TenantA.Id, CancellationToken.None)).Should().BeNull();
        (await engine.AdvanceModelAsync(tenancy.TenantA.Id, "teste")).Error!.Code.Should().Be("demo_only");
        (await restore.RestoreShowcaseAsync(tenancy.TenantA.Id, "teste")).Error!.Code.Should().Be("demo_only");
        (await restore.ReloadLabAsync(tenancy.TenantA.Id, tenancy.TenantA.Key, "teste")).Error!.Code.Should().Be("demo_only");
        MinimalScript.Seen.Should().NotContain(s => s.TenantId == tenancy.TenantA.Id);
    }

    /// <summary>Roteiro mínimo de teste: o dono age todo dia; guarda a data, o relógio e o ator que os serviços enxergam dentro do dia.</summary>
    private sealed class MinimalScript : IDemoScript
    {
        public const int Days = 5;
        public const int ScriptVersion = 1;

        public static readonly ConcurrentBag<(Guid TenantId, DateOnly Day, DateTimeOffset Clock, Guid? Actor, Guid Owner)> Seen = [];
        public static readonly ConcurrentBag<Guid> Seeded = [];
        public static readonly ConcurrentBag<Guid> Opened = [];

        public string Branch => DemoEngineTests.Branch;

        public int Version => ScriptVersion;

        public string CompanyName => "Oficina Amostra (DEMO)";

        public int HistoryDays => Days;

        public IReadOnlyList<DemoUserSpec> Users { get; } = [new(DemoTenants.OwnerEmail, "Dono da demonstração", [BemAqui.Identity.Domain.Group.OwnerSeedKey])];

        public Task SeedAsync(DemoDay day, CancellationToken cancellationToken)
        {
            Seeded.Add(day.TenantId);
            return Task.CompletedTask;
        }

        public Task RunDayAsync(DemoDay day, CancellationToken cancellationToken)
        {
            var owner = day.As(DemoTenants.OwnerEmail)!.Value;
            day.At(10, 30);
            Seen.Add((day.TenantId, day.Date, day.Get<TimeProvider>().GetUtcNow(), day.Get<ICurrentUser>().UserId, owner));
            return Task.CompletedTask;
        }

        public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken)
        {
            Opened.Add(day.TenantId);
            return Task.CompletedTask;
        }
    }
}
