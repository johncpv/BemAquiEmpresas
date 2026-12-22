using System.Diagnostics;
using BemAqui.DemoScripts;
using BemAqui.DemoScripts.Retail;
using BemAqui.DemoScripts.Supermercado;
using BemAqui.Identity.Application;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// DEMO-07: o roteiro do supermercado nos primeiros dias da história, num banco do Testcontainers: os cadastros inteiros do primeiro dia (1.200 produtos, terceiros,
/// pessoas, caixas e financeiro) e as vendas dos três caixas pela subida de eventos do aparelho, com o fechamento às cegas. A história completa (90 dias e os
/// números-alvo) fica no <see cref="DemoSupermercadoLoadTests"/>.
/// </summary>
public sealed class DemoSupermercadoTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    internal const string Password = "senha-de-teste-das-demos";

    private const string PilotNameHash = "0a36d6b76d318bddb0920a550ab8db014481aec5295b9047fccac682ddf963f6";

    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-supermercado-4", b => Configure(b, 4));

    internal static void Configure(IWebHostBuilder builder, int? days, TimeProvider? clock = null) => builder
        .UseSetting("Platform:Demo:Enabled", "true")
        .UseSetting("Platform:Demo:ShowcaseHostSuffix", "demo.localhost")
        .UseSetting("Platform:Demo:LabHostSuffix", "lab.localhost")
        .ConfigureTestServices(s =>
        {
            // O motor entrega o outbox de cada dia dentro do quadro do roteiro (com o relógio do dia); o despachante em segundo plano disputaria as mesmas linhas.
            foreach (var hosted in s.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(BemAqui.BuildingBlocks.Messaging.OutboxDispatcher)).ToList())
            {
                s.Remove(hosted);
            }

            if (clock is not null)
            {
                s.AddSingleton(clock);
            }

            if (days is { } history)
            {
                s.RemoveAll<IDemoScript>();
                s.AddSingleton<IDemoScript>(new ShortSupermercado(history));
            }
        });

    internal static async Task<(Guid TenantId, SupermercadoMetrics Metrics, TimeSpan Elapsed)> BuildAsync(WebApplicationFactory<Program> motor, bool rebuild)
    {
        await using var scope = motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);
        var watch = Stopwatch.StartNew();
        var built = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(SupermercadoScript.BranchKey, hash, rebuild, "teste");
        watch.Stop();
        var notes = string.Join(Environment.NewLine, built.IsSuccess ? SupermercadoScript.NotesOf(built.Value.TenantId) : SupermercadoScript.Notes.Values.SelectMany(n => n));
        built.IsSuccess.Should().BeTrue($"{built.Error?.Message}{Environment.NewLine}{notes}");
        var metrics = SupermercadoScript.Metrics[built.Value.TenantId];
        TestContext.Current.TestOutputHelper?.WriteLine($"Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}");
        Console.WriteLine($"[DEMO-07] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}");
        if (Environment.GetEnvironmentVariable("BQ_DEMO_REPORT") is { Length: > 0 } report)
        {
            await File.AppendAllTextAsync(report, $"[{SupermercadoScript.BranchKey}] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}{Environment.NewLine}");
        }

        return (built.Value.TenantId, metrics, watch.Elapsed);
    }

    /// <summary>Cadastros do primeiro dia e as vendas dos dias seguintes (3 caixas), sem nenhum passo recusado.</summary>
    [Fact]
    public async Task Primeiros_dias_montam_o_cadastro_e_vendem_pelos_tres_caixas()
    {
        var (tenantId, metrics, _) = await BuildAsync(Motor, rebuild: false);

        metrics.Items.Should().Be(1200);
        var parties = SupermercadoData.Suppliers.Count + SupermercadoData.MonthlyBills.Select(b => b.Party).Distinct().Count() + SupermercadoData.Customers.Count;
        metrics.Parties.Should().BeInRange(parties, parties + 1, "o consumidor final do balcão pode entrar como terceiro");
        metrics.Employees.Should().Be(SupermercadoData.Employees.Count);
        metrics.Coupons30.Should().BeGreaterThan(300, "três dias de venda, cerca de 300 cupons por dia");
        metrics.Revenue30.Should().BeGreaterThan(20_000m);
        await DemoSupervisors.ShouldBeOnlyTheManagerAsync(Motor, tenantId, new SupermercadoScript(), RetailDemo.Manager);
        SupermercadoScript.NotesOf(tenantId).Should().BeEmpty();
    }

    /// <summary>
    /// Produção, 17/12 (modelo a partir de 18/09): no dia 22/10 da história (dia 34), o pedido PC-2026-0057 da Bebidas Amostra veio com a nota mais cara. Com a
    /// tolerância de 0%, a primeira correção de preço devolve o pedido para aprovação; a segunda era recusada (Compras só corrige pedido aprovado) e o
    /// recebimento falhava com <c>purchase_order_in_reapproval</c>. Aqui o mesmo caminho do segundo mês roda fora do calendário, sem os 30 dias: cada correção
    /// é reaprovada pelo dono e o estoque recebe tudo.
    /// </summary>
    [Fact]
    public async Task Nota_mais_cara_do_segundo_mes_e_reaprovada_pelo_dono_e_recebida()
    {
        SupermercadoRun.Divergent(34, 4).Should().BeTrue("o pedido do dia 22/10 em produção");
        SupermercadoRun.Divergent(29, 4).Should().BeFalse();
        SupermercadoRun.Divergent(34, 10).Should().BeFalse();
        var (tenantId, _, _) = await BuildAsync(Motor, rebuild: false);
        await using var scope = Motor.Services.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<DemoEngine>();
        var key = DemoTenants.KeyFor(DemoRole.Model, SupermercadoScript.BranchKey);
        var tenant = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().SingleAsync(t => t.Key == key);
        var script = new SupermercadoScript();
        var today = engine.Today();

        var order = await engine.InFrameAsync(tenant, DemoEngine.StartOf(today), async services =>
        {
            var users = await services.GetRequiredService<DemoUsers>().MapAsync(script.Users.Select(u => u.Email.ToLowerInvariant()));
            var run = new SupermercadoRun(DemoEngine.NewDay(services, tenant, script, today, false, users), CancellationToken.None);
            var placed = await run.DivergentOrderAsync(4);
            return (await services.GetRequiredService<PurchaseOrderService>().DetailAsync(placed.Id)).Value;
        }, CancellationToken.None);

        order.Status.Should().Be(PurchaseOrderStatus.Received);
        order.Attempt.Should().Be(6, "aprovação do pedido e uma reaprovação por correção de preço (5 linhas, tolerância de 0%)");
        order.ApprovedTotal.Should().Be(order.Total, "o total reaprovado é o da nota");
        SupermercadoScript.NotesOf(tenantId).Should().BeEmpty();
    }

    /// <summary>Refeito do zero, o roteiro chega aos mesmos números (ids e horários de banco mudam; o resto não).</summary>
    [Fact]
    public async Task Roteiro_e_deterministico()
    {
        var (_, first, _) = await BuildAsync(Motor, rebuild: false);
        await using var scope = Motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);
        var rebuilt = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(SupermercadoScript.BranchKey, hash, rebuild: true, "teste");
        if (rebuilt.IsFailure && rebuilt.Error!.Message.Contains("CreateRole", StringComparison.Ordinal))
        {
            Assert.Skip("O motor não refaz o modelo neste banco (" + rebuilt.Error.Message + ").");
        }

        rebuilt.IsSuccess.Should().BeTrue(rebuilt.Error?.Message);
        SupermercadoScript.Metrics[rebuilt.Value.TenantId].Describe().Should().Be(first.Describe());
    }

    /// <summary>[Segurança] Nomes 100% fictícios: nenhum nome do roteiro é o do tenant piloto, e-mail fora do domínio das demos nem documento inválido.</summary>
    [Fact]
    public void Dados_do_roteiro_sao_ficticios()
    {
        var script = new SupermercadoScript();
        var names = SupermercadoData.Suppliers.Select(s => s.Name).Concat(SupermercadoData.Customers).Concat(SupermercadoData.Employees.Select(e => e.Name))
            .Concat(SupermercadoData.Products.Select(p => p.Name)).Concat(SupermercadoData.MonthlyBills.Select(b => b.Party)).Append(script.CompanyName).ToList();
        names.SelectMany(n => n.Split([' ', '-', '.', '(', ')', '&', '/'], StringSplitOptions.RemoveEmptyEntries))
            .Should().NotContain(w => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(w.ToLowerInvariant()))) == PilotNameHash);
        script.Users.Should().OnlyContain(u => u.Email.EndsWith("@" + DemoTenants.UserDomain, StringComparison.Ordinal));
        script.Users.Select(u => u.Email).Should().BeEquivalentTo(new[] { "dono", "financeiro", "vendas", "compras", "estoque", "caixa" }.Select(n => $"{n}@{DemoTenants.UserDomain}"));
        for (var i = 1; i <= 40; i++)
        {
            IsValidCnpj(RetailDemo.TestCnpj(i)).Should().BeTrue();
        }

        RetailDemo.TestCpf(500).Should().HaveLength(11);
    }

    /// <summary>O cadastro tem o porte do plano (docs/demo/02 §3) e fecha o ticket e a margem do mês: 1.200 produtos, 60 pesados com PLU, GTIN e nome únicos.</summary>
    [Fact]
    public void Cadastro_tem_o_porte_e_os_numeros_do_plano()
    {
        var products = SupermercadoData.Products;
        products.Should().HaveCount(1200);
        SupermercadoData.Categories.Should().HaveCount(14);
        products.Count(p => p.Weighable).Should().Be(60);
        products.Where(p => p.Weighable).Should().OnlyContain(p => p.Plu != null && p.Unit == "KG");
        products.Select(p => p.Gtin).Should().OnlyHaveUniqueItems();
        products.Select(p => p.Name).Should().OnlyHaveUniqueItems();
        products.Select(p => p.Code).Should().OnlyHaveUniqueItems();
        SupermercadoData.Suppliers.Should().HaveCount(28);
        SupermercadoData.Customers.Should().HaveCount(120);
        SupermercadoData.Employees.Should().HaveCount(18);

        // Receita e custo de um dia médio pelo giro de cada produto (os itens com lote não passam pelo caixa).
        var sold = products.Where(p => !p.TracksLot).ToList();
        var revenue = sold.Sum(p => p.DailyDemand * (double)p.Price);
        var cost = sold.Sum(p => p.DailyDemand * (double)p.Cost);
        (revenue / SupermercadoData.SalesPerDay).Should().BeApproximately((double)SupermercadoData.TargetTicket, 3.0, "ticket de R$ 46");
        ((revenue - cost) / revenue * 100).Should().BeApproximately(23.0, 1.5, "margem bruta de 23%");
    }

    private static bool IsValidCnpj(string cnpj)
    {
        int[] first = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        int[] second = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        var d = cnpj.Select(c => c - '0').ToArray();
        int Digit(int[] w) => (d.Take(w.Length).Select((x, i) => x * w[i]).Sum() % 11) is var r && r < 2 ? 0 : 11 - r;
        return cnpj.Length == 14 && Digit(first) == d[12] && Digit(second) == d[13];
    }

    /// <summary>O roteiro do supermercado com menos dias de história (o teste curto); o resto é o roteiro de verdade.</summary>
    internal sealed class ShortSupermercado(int days) : IDemoScript
    {
        private readonly SupermercadoScript inner = new();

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
/// DEMO-07, a história inteira: os 90 dias do supermercado e os números do mês fechado (docs/demo/02 §3), com a tolerância de 5%, e a vitrine restaurada com o
/// dia de hoje aberto nos três caixas. Pesado (300 cupons por dia pela ingestão do caixa): só na rodada completa.
/// </summary>
public sealed class DemoSupermercadoLoadTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-supermercado-90", b => DemoSupermercadoTests.Configure(b, null));

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Noventa_dias_chegam_aos_numeros_do_mes_fechado()
    {
        var (tenantId, m, elapsed) = await DemoSupermercadoTests.BuildAsync(Motor, rebuild: false);

        m.Revenue30.Should().BeInRange(410_000m * 0.95m, 410_000m * 1.05m);
        m.Ticket30.Should().BeInRange(46m * 0.95m, 46m * 1.05m);
        m.MarginPct30.Should().BeInRange(21.85m, 24.15m);
        m.Losses30.Should().BeInRange(3_100m * 0.95m, 3_100m * 1.05m);
        m.Result30.Should().BeInRange(14_300m * 0.95m, 14_300m * 1.05m);
        m.FiadoOpen.Should().BeInRange(6_900m * 0.95m, 6_900m * 1.05m);
        m.FiadoOver30.Should().BeInRange(1_250m * 0.95m, 1_250m * 1.05m);
        elapsed.Should().BeLessThan(TimeSpan.FromMinutes(45), "cabe na janela da madrugada");

        // A vitrine nasce do modelo e abre o dia de hoje (caixas 02 e 03 abertos com as primeiras vendas; o 01 fechado para o visitante).
        await using var read = Motor.Services.CreateAsyncScope();
        var created = await read.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(
            new ProvisionRequest(string.Empty, "Mercado Bairro Modelo (DEMO)", null, string.Empty, string.Empty, null, DemoRole: DemoRole.Showcase, DemoBranch: SupermercadoScript.BranchKey));
        created.Success.Should().BeTrue(created.Error);
        var showcase = await tenancy.FindAsync(DemoTenants.KeyFor(DemoRole.Showcase, SupermercadoScript.BranchKey));
        var restored = await read.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");
        restored.IsSuccess.Should().BeTrue($"{restored.Error?.Message} {string.Join(" | ", SupermercadoScript.NotesOf(showcase.Id))}");
        _ = tenantId;
    }
}

/// <summary>
/// Produção, 18/12 a 20/12: o avanço diário do supermercado falhou em todas as madrugadas depois do build de 17/12. A loja nasce no provisionamento com a hora
/// real (auditoria "Created" às 08:07 de 17/12, modo NFC-e) e o roteiro liga o modo "só cupom não fiscal" com a hora simulada de 18/09; no histórico da
/// auditoria a criação vinha depois do aceite e, para as vendas depois do build, a loja parecia sem o aceite: tudo ia para a quarentena. Aqui o modelo é
/// gerado com o relógio dois dias atrás e avança até ontem.
/// </summary>
public sealed class DemoSupermercadoAdvanceTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly MovableClock clock = tenancy.State<MovableClock>();

    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-supermercado-avanco", b => DemoSupermercadoTests.Configure(b, 1, clock));

    [Fact]
    public async Task Avanco_dos_dias_depois_do_build_vende_sem_quarentena()
    {
        clock.Offset = TimeSpan.FromDays(-2);
        var (tenantId, _, _) = await DemoSupermercadoTests.BuildAsync(Motor, rebuild: false);
        var before = SupermercadoScript.Metrics[tenantId].Coupons30;

        clock.Offset = TimeSpan.Zero;
        await using var scope = Motor.Services.CreateAsyncScope();
        var advanced = await scope.ServiceProvider.GetRequiredService<DemoEngine>().AdvanceModelAsync(tenantId, "teste");

        advanced.IsSuccess.Should().BeTrue($"{advanced.Error?.Message}{Environment.NewLine}{string.Join(Environment.NewLine, SupermercadoScript.NotesOf(tenantId))}");
        advanced.Value.LastDay.Should().Be(scope.ServiceProvider.GetRequiredService<DemoEngine>().Today().AddDays(-1));
        // O volume depende do dia da semana do relógio real: rodando numa terça, os dois dias são domingo e segunda (os mais fracos, 0,75 e 0,80) e somam
        // cerca de 450 cupons (CI de 22/12: 447); numa sexta passam de 600. O piso confere que os três caixas venderam nos dois dias, em qualquer calendário.
        SupermercadoScript.Metrics[tenantId].Coupons30.Should().BeGreaterThan(before + 350, "dois dias de venda nos três caixas depois do build");
        SupermercadoScript.NotesOf(tenantId).Should().BeEmpty();

        // 21/12: a manhã da vitrine (o passo "dia de hoje" da restauração) deixa o caixa 01 fechado para o visitante abrir no aparelho dele.
        var engine = scope.ServiceProvider.GetRequiredService<DemoEngine>();
        var tenant = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId);
        var script = new SupermercadoScript();
        var open = await engine.InFrameAsync(tenant, clock.GetUtcNow(), async services =>
        {
            var users = await services.GetRequiredService<DemoUsers>().MapAsync(script.Users.Select(u => u.Email.ToLowerInvariant()));
            await script.OpenTodayAsync(DemoEngine.NewDay(services, tenant, script, engine.Today(), false, users), CancellationToken.None);
            var db = services.GetRequiredService<IPosDb>();
            return await db.CashSessions.AsNoTracking().Where(s => s.Status == CashSessionStatus.Open)
                .Join(db.Registers.AsNoTracking(), s => s.RegisterId, r => r.Id, (s, r) => r.Number).ToListAsync();
        }, CancellationToken.None);

        SupermercadoScript.NotesOf(tenantId).Should().BeEmpty();
        open.Should().BeEquivalentTo([2, 3], "o caixa 01 fica fechado; os outros dois abrem ao vivo");
    }

    /// <summary>Relógio do motor deslocado (fora do quadro); dentro do quadro vale a hora do roteiro, como no Host.</summary>
    public sealed class MovableClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => BemAqui.BuildingBlocks.Demo.ScriptScope.Current?.Now ?? System.GetUtcNow() + Offset;

        public override TimeZoneInfo LocalTimeZone => System.LocalTimeZone;
    }
}
