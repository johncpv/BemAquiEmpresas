using System.Diagnostics;
using BemAqui.DemoScripts;
using BemAqui.DemoScripts.Lanchonete;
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

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// DEMO-05: o roteiro da lanchonete nos primeiros 7 dias da história, num banco do Testcontainers (CA 1 e 2): o cadastro inteiro do primeiro dia (42 produtos e 5 combos como
/// kits dos 35 insumos), as vendas do caixa pela subida de eventos do aparelho, com o fechamento às cegas, e as compras de terça e sexta. A história completa (90 dias e os
/// números do mês fechado) fica no <see cref="DemoLanchoneteLoadTests"/>.
/// </summary>
public sealed class DemoLanchoneteTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string PilotNameHash = "0a36d6b76d318bddb0920a550ab8db014481aec5295b9047fccac682ddf963f6";

    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-lanchonete-7", b => Configure(b, 7));

    internal static void Configure(IWebHostBuilder builder, int? days) => builder
        .UseSetting("Platform:Demo:Enabled", "true")
        .UseSetting("Platform:Demo:ShowcaseHostSuffix", "demo.localhost")
        .UseSetting("Platform:Demo:LabHostSuffix", "lab.localhost")
        .ConfigureTestServices(s =>
        {
            DemoTestClock.Pin(s);
            foreach (var hosted in s.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(BemAqui.BuildingBlocks.Messaging.OutboxDispatcher)).ToList())
            {
                s.Remove(hosted);
            }

            if (days is { } history)
            {
                s.RemoveAll<IDemoScript>();
                s.AddSingleton<IDemoScript>(new ShortLanchonete(history));
            }
        });

    internal static async Task<(Guid TenantId, LanchoneteMetrics Metrics, TimeSpan Elapsed)> BuildAsync(WebApplicationFactory<Program> motor, bool rebuild)
    {
        await using var scope = motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), DemoSupermercadoTests.Password);
        var watch = Stopwatch.StartNew();
        var built = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(LanchoneteScript.BranchKey, hash, rebuild, "teste");
        watch.Stop();
        var notes = string.Join(Environment.NewLine, built.IsSuccess ? LanchoneteScript.NotesOf(built.Value.TenantId) : LanchoneteScript.Notes.Values.SelectMany(n => n));
        built.IsSuccess.Should().BeTrue($"{built.Error?.Message}{Environment.NewLine}{notes}");
        var metrics = LanchoneteScript.Metrics[built.Value.TenantId];
        Console.WriteLine($"[DEMO-05] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}");
        if (Environment.GetEnvironmentVariable("BQ_DEMO_REPORT") is { Length: > 0 } report)
        {
            await File.AppendAllTextAsync(report, $"[{LanchoneteScript.BranchKey}] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}{Environment.NewLine}");
        }

        return (built.Value.TenantId, metrics, watch.Elapsed);
    }

    /// <summary>Cadastro do primeiro dia e os dias seguintes vendidos no caixa (segunda fechada), sem nenhum passo recusado; o mesmo resultado nas duas gerações.</summary>
    [Fact]
    public async Task Sete_dias_cadastram_vendem_e_repetem_os_mesmos_numeros()
    {
        var (tenantId, first, _) = await BuildAsync(Motor, rebuild: false);

        first.Items.Should().Be(LanchoneteData.Supplies.Count + LanchoneteData.Products.Count(p => p.Kind != LcKind.Drink), "35 insumos e um item por produto de kit");
        first.Parties.Should().BeInRange(LanchoneteData.Suppliers.Count + LanchoneteData.MonthlyBills.Count + LanchoneteData.Customers.Count - 1,
            LanchoneteData.Suppliers.Count + LanchoneteData.MonthlyBills.Count + LanchoneteData.Customers.Count + 1);
        LanchoneteScript.NotesOf(tenantId).Should().BeEmpty();
        await DemoSupervisors.ShouldBeOnlyTheManagerAsync(Motor, tenantId, new LanchoneteScript(), LanchoneteData.Manager);

        await using var scope = Motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), DemoSupermercadoTests.Password);
        var rebuilt = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(LanchoneteScript.BranchKey, hash, rebuild: true, "teste");
        if (rebuilt.IsFailure && rebuilt.Error!.Message.Contains("CreateRole", StringComparison.Ordinal))
        {
            Assert.Skip("O motor não refaz o modelo neste banco (" + rebuilt.Error.Message + ").");
        }

        rebuilt.IsSuccess.Should().BeTrue(rebuilt.Error?.Message);
        LanchoneteScript.Metrics[rebuilt.Value.TenantId].Describe().Should().Be(first.Describe());
    }

    /// <summary>[Segurança] Nomes 100% fictícios e o cardápio do plano: 42 produtos em 6 categorias e 5 combos, 35 insumos, ticket e custo da mercadoria calibrados.</summary>
    [Fact]
    public void Cardapio_tem_o_porte_e_os_numeros_do_plano()
    {
        var script = new LanchoneteScript();
        var names = LanchoneteData.Suppliers.Concat(LanchoneteData.Customers).Concat(LanchoneteData.Employees.Select(e => e.Name)).Concat(LanchoneteData.Products.Select(p => p.Name))
            .Concat(LanchoneteData.Supplies.Select(s => s.Name)).Concat(LanchoneteData.MonthlyBills.Select(b => b.Party)).Append(script.CompanyName).ToList();
        names.SelectMany(n => n.Split([' ', '-', '.', '(', ')', '&', '/', '+'], StringSplitOptions.RemoveEmptyEntries))
            .Should().NotContain(w => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(w.ToLowerInvariant()))) == PilotNameHash);
        script.Users.Should().OnlyContain(u => u.Email.EndsWith("@" + DemoTenants.UserDomain, StringComparison.Ordinal));

        LanchoneteData.Products.Count(p => p.Kind != LcKind.Combo).Should().Be(42);
        LanchoneteData.Products.Count(p => p.Kind == LcKind.Combo).Should().Be(5);
        LanchoneteData.Products.Select(p => p.Category).Distinct().Should().HaveCount(6);
        LanchoneteData.Supplies.Should().HaveCount(35);
        LanchoneteData.Products.Select(p => p.Name).Should().OnlyHaveUniqueItems();
        LanchoneteData.Products.SelectMany(p => p.Parts).Should().OnlyContain(x => LanchoneteData.SupplyByCode.ContainsKey(x.Supply));

        Console.WriteLine($"[DEMO-05] ticket {LanchoneteData.ExpectedTicket:0.00}, custo antes {LanchoneteData.ExpectedCostShare(0):P1}, depois {LanchoneteData.ExpectedCostShare(LanchoneteData.PriceRiseDay):P1}");
        LanchoneteData.ExpectedTicket.Should().BeApproximately(27.0, 1.35, "ticket de R$ 27");
        LanchoneteData.ExpectedCostShare(0).Should().BeInRange(0.3135, 0.3465, "custo da mercadoria de 33% antes do reajuste");
        LanchoneteData.ExpectedCostShare(LanchoneteData.PriceRiseDay).Should().BeInRange(0.361, 0.399, "e de 38% depois");
    }

    /// <summary>O roteiro da lanchonete com menos dias de história (o teste curto); o resto é o roteiro de verdade.</summary>
    internal sealed class ShortLanchonete(int days) : IDemoScript
    {
        private readonly LanchoneteScript inner = new();

        public string Branch => inner.Branch;

        public int Version => inner.Version;

        public string CompanyName => inner.CompanyName;

        public int HistoryDays => days;

        public IReadOnlyList<DemoUserSpec> Users => inner.Users;

        public Task SeedAsync(DemoDay day, CancellationToken cancellationToken) => inner.SeedAsync(day, cancellationToken);

        public Task RunDayAsync(DemoDay day, CancellationToken cancellationToken) => inner.RunDayAsync(day, cancellationToken);

        public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken) => inner.OpenTodayAsync(day, cancellationToken);
    }
}

/// <summary>
/// DEMO-05, a história inteira: os 90 dias da lanchonete e os números do mês fechado (docs/demo/02 §1), com a tolerância de 5%, e a vitrine restaurada com o caixa de hoje
/// aberto. Pesado: só na rodada completa.
/// </summary>
public sealed class DemoLanchoneteLoadTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-lanchonete-90", b => DemoLanchoneteTests.Configure(b, null));

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Noventa_dias_chegam_aos_numeros_do_mes_fechado()
    {
        var (tenantId, m, elapsed) = await DemoLanchoneteTests.BuildAsync(Motor, rebuild: false);

        m.Revenue.Should().BeInRange(62_000m * 0.95m, 62_000m * 1.05m);
        m.Ticket.Should().BeInRange(27m * 0.95m, 27m * 1.05m);
        m.CardFees.Should().BeInRange(1_490m * 0.95m, 1_490m * 1.05m);
        m.Result.Should().BeInRange(6_200m * 0.95m, 6_200m * 1.05m);
        m.CostPctBefore.Should().BeLessThan(m.CostPct, "o reajuste dos frios em D-40 sobe o custo da mercadoria");
        elapsed.Should().BeLessThan(TimeSpan.FromMinutes(45), "cabe na janela da madrugada");
        LanchoneteScript.NotesOf(tenantId).Should().BeEmpty();

        await using var read = Motor.Services.CreateAsyncScope();
        var created = await read.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(
            new ProvisionRequest(string.Empty, LanchoneteData.StoreName, null, string.Empty, string.Empty, null, DemoRole: DemoRole.Showcase, DemoBranch: LanchoneteScript.BranchKey));
        created.Success.Should().BeTrue(created.Error);
        var showcase = await tenancy.FindAsync(DemoTenants.KeyFor(DemoRole.Showcase, LanchoneteScript.BranchKey));
        var restored = await read.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");
        restored.IsSuccess.Should().BeTrue($"{restored.Error?.Message} {string.Join(" | ", LanchoneteScript.NotesOf(showcase.Id))}");
    }
}
