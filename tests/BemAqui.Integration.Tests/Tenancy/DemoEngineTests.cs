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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;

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
        .ConfigureTestServices(s =>
        {
            // O roteiro mínimo substitui os roteiros reais do ramo (o motor acha o roteiro pelo ramo): o teste é do motor, não do roteiro.
            s.RemoveAll<IDemoScript>();
            s.AddSingleton<IDemoScript, MinimalScript>();
        }));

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

    /// <summary>
    /// Bug de 15/12: modelo com o banco pela metade (migrations paradas) entrava na fila e falhava tarde, com "column ... does not exist". Agora o motor recusa cedo,
    /// com a migration atual, a esperada e o comando para continuar; o modelo volta ao normal depois.
    /// </summary>
    [Fact]
    public async Task Modelo_com_migrations_pela_metade_falha_cedo_com_mensagem_clara()
    {
        var (model, _) = await ModelAsync();
        await using var scope = Motor.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        var real = (await catalog.Tenants.AsNoTracking().FirstAsync(t => t.Id == model.Id)).SchemaVersion;
        try
        {
            await catalog.Tenants.Where(t => t.Id == model.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SchemaVersion, "20261127102346_ConnectedAppsInt01"));
            var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);

            var result = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(Branch, hash, rebuild: false, "teste");

            result.IsFailure.Should().BeTrue();
            result.Error!.Code.Should().Be("demo_schema_outdated");
            result.Error.Message.Should().Contain("20261127102346_ConnectedAppsInt01").And.Contain("--resume");
        }
        finally
        {
            await catalog.Tenants.Where(t => t.Id == model.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SchemaVersion, real));
        }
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
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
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

    /// <summary>[Segurança] M1 da revisão do #484: com o ramo ocupado (a trava do avanço segura), restaurar, recarregar e avançar são recusados com demo_busy.</summary>
    [Fact]
    public async Task Restaurar_durante_o_avanco_e_recusado()
    {
        await ModelAsync();
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        await using var scope = Motor.Services.CreateAsyncScope();
        await using (var held = await scope.ServiceProvider.GetRequiredService<IDemoBranchLock>().TryAcquireAsync(Branch, CancellationToken.None))
        {
            held.Should().NotBeNull();
            (await scope.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste")).Error!.Code.Should().Be(DemoActions.BusyCode);
            (await scope.ServiceProvider.GetRequiredService<DemoEngine>().AdvanceModelAsync(modelId!.Value, "teste")).Error!.Code.Should().Be(DemoActions.BusyCode);
            (await scope.ServiceProvider.GetRequiredService<IDemoBranchLock>().TryAcquireAsync(Branch, CancellationToken.None)).Should().BeNull();
        }

        // A ação da Plataforma responde 409 enquanto houver execução em andamento no ramo.
        var catalog = scope.ServiceProvider.GetRequiredService<IDemoCatalog>();
        var running = new DemoRun { TenantId = showcase.Id, Kind = DemoRunKind.ShowcaseRestore, RequestedBy = "teste", StartedAt = DateTimeOffset.UtcNow };
        catalog.Add(running);
        await catalog.SaveAsync(CancellationToken.None);
        try
        {
            (await scope.ServiceProvider.GetRequiredService<IDemoActions>().RestoreShowcaseAsync(showcase.Key, showcase.Key, "teste", CancellationToken.None))
                .Error!.Code.Should().Be(DemoActions.BusyCode);
        }
        finally
        {
            running.Fail(DateTimeOffset.UtcNow, "teste");
            await catalog.SaveAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 16/12/2026: execução "em andamento" sem processo vivo (job abortado, API reiniciada) não segura o ramo. Sem sinal de vida há mais de 30 min, a ação
    /// da Plataforma não recusa; com a trava do banco livre, a próxima operação do ramo fecha toda órfã como interrompida e roda. Com a trava segura por
    /// outra operação, continua recusada e o registro dela não é tocado.
    /// </summary>
    [Fact]
    public async Task Execucao_orfa_nao_trava_o_ramo_e_e_fechada_pela_proxima()
    {
        await ModelAsync();
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        await using var scope = Motor.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IDemoCatalog>();
        var orphan = new DemoRun { TenantId = modelId!.Value, Kind = DemoRunKind.ModelBuild, RequestedBy = "teste", StartedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        catalog.Add(orphan);
        await catalog.SaveAsync(CancellationToken.None);

        orphan.IsOrphan(DateTimeOffset.UtcNow).Should().BeTrue();
        (await catalog.BranchBusyAsync(Branch, DateTimeOffset.UtcNow - DemoActions.BusyWindow, CancellationToken.None)).Should().BeFalse();

        // Ramo com a trava segura por uma operação viva: recusa, e a órfã continua como está (só quem tem a trava fecha).
        await using (var held = await scope.ServiceProvider.GetRequiredService<IDemoBranchLock>().TryAcquireAsync(Branch, CancellationToken.None))
        {
            held.Should().NotBeNull();
            (await scope.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste")).Error!.Code.Should().Be(DemoActions.BusyCode);
            (await StatusAsync(orphan.Id)).Should().Be(DemoRunStatus.Running);
        }

        var restored = await scope.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");

        restored.IsSuccess.Should().BeTrue(restored.Error?.Message);
        await using var check = Motor.Services.CreateAsyncScope();
        var closed = (await check.ServiceProvider.GetRequiredService<IDemoCatalog>().RecentRunsAsync(500, CancellationToken.None)).Single(r => r.Id == orphan.Id);
        closed.Status.Should().Be(DemoRunStatus.Failed);
        closed.Error.Should().Be(DemoRun.InterruptedMessage);
        closed.FinishedAt.Should().NotBeNull();
    }

    /// <summary>Execução viva dá sinal a cada etapa: só sem sinal há mais de 30 min ela é órfã (registro anterior à coluna conta pelo início).</summary>
    [Fact]
    public void Execucao_com_sinal_recente_nao_e_orfa()
    {
        var now = DateTimeOffset.UtcNow;
        var run = new DemoRun { TenantId = Guid.NewGuid(), Kind = DemoRunKind.ModelBuild, RequestedBy = "teste", StartedAt = now.AddHours(-2) };
        run.IsOrphan(now).Should().BeTrue();

        run.Step("dia 2026-10-03", now.AddMinutes(-2), now.AddMinutes(-1), "ok");
        run.IsOrphan(now).Should().BeFalse();
        run.IsOrphan(now.AddMinutes(31)).Should().BeTrue();

        run.Fail(now, "teste");
        run.IsOrphan(now.AddHours(1)).Should().BeFalse();
    }

    private async Task<DemoRunStatus> StatusAsync(Guid runId)
    {
        await using var scope = Motor.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IDemoCatalog>().RecentRunsAsync(500, CancellationToken.None)).Single(r => r.Id == runId).Status;
    }

    /// <summary>
    /// M2 e B2 da revisão do #484: o laboratório recarrega pela cópia ao lado e o banco anterior fica como _antes; depois de restaurar a vitrine e o laboratório,
    /// o modelo é refeito do zero com a senha do dono (B7) e a vitrine volta a restaurar dele.
    /// </summary>
    [Fact]
    public async Task Laboratorio_recarrega_e_o_modelo_e_refeito_depois_das_copias()
    {
        await ModelAsync();
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        var lab = await DemoTenantAsync(DemoRole.Lab);
        await using (var scope = Motor.Services.CreateAsyncScope())
        {
            var restore = scope.ServiceProvider.GetRequiredService<DemoRestore>();
            (await restore.RestoreShowcaseAsync(showcase.Id, "teste")).IsSuccess.Should().BeTrue();
            var reloaded = await restore.ReloadLabAsync(lab.Id, lab.Key, "teste");
            reloaded.IsSuccess.Should().BeTrue(reloaded.Error?.Message);
        }

        (await tenancy.FindAsync(lab.Key)).Status.Should().Be(TenantLifecycle.Active);
        await using (var admin = new Npgsql.NpgsqlConnection(tenancy.DemoAdminConnection))
        {
            await admin.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = $1", admin) { Parameters = { new() { Value = lab.DbName + "_antes" } } };
            ((long)(await command.ExecuteScalarAsync())!).Should().Be(1);
        }

        await Gate.WaitAsync();
        try
        {
            await using var scope = Motor.Services.CreateAsyncScope();
            var rebuilt = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(Branch, null, rebuild: true, "teste");
            rebuilt.IsSuccess.Should().BeTrue(rebuilt.Error?.Message);
            modelId = rebuilt.Value.TenantId;
        }
        finally
        {
            Gate.Release();
        }

        await using var again = Motor.Services.CreateAsyncScope();
        var restored = await again.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");
        restored.IsSuccess.Should().BeTrue(restored.Error?.Message);
    }

    private async Task<Tenant> DemoTenantAsync(DemoRole role)
    {
        var key = DemoTenants.KeyFor(role, Branch);
        await Gate.WaitAsync();
        try
        {
            await using var read = Motor.Services.CreateAsyncScope();
            if (await read.ServiceProvider.GetRequiredService<IDemoCatalog>().FindDemoAsync(key, CancellationToken.None) is null)
            {
                var created = await read.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(
                    new ProvisionRequest(string.Empty, "Oficina Amostra (DEMO)", null, string.Empty, string.Empty, null, DemoRole: role, DemoBranch: Branch));
                created.Success.Should().BeTrue(created.Error);
            }
        }
        finally
        {
            Gate.Release();
        }

        return await tenancy.FindAsync(key);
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
