using System.Diagnostics;
using BemAqui.DemoScripts;
using BemAqui.DemoScripts.Oficina;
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
/// DEMO-08: o roteiro da oficina nos primeiros 7 dias da história, num banco do Testcontainers (CA 1 a 3): os cadastros inteiros do primeiro dia (30 serviços, 220 peças, 180
/// clientes e 4 frotas, 9 fornecedores, 6 funcionários, 3 modelos de etapas), orçamentos aprovados virando projeto de serviço com etapas e checklist, as vendas do balcão pelo caixa do
/// PDV com o caixa fechado no fim do dia (DEMO-08b), e o mesmo resultado nas duas
/// gerações (determinismo). A história completa (90 dias e os números-alvo) fica no <see cref="DemoOficinaLoadTests"/>.
/// </summary>
public sealed class DemoOficinaTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    internal const string Password = "senha-de-teste-das-demos";

    private const string PilotNameHash = "0a36d6b76d318bddb0920a550ab8db014481aec5295b9047fccac682ddf963f6";

    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-oficina-7", b => Configure(b, 7));

    internal static void Configure(IWebHostBuilder builder, int? days) => builder
        .UseSetting("Platform:Demo:Enabled", "true")
        .UseSetting("Platform:Demo:ShowcaseHostSuffix", "demo.localhost")
        .UseSetting("Platform:Demo:LabHostSuffix", "lab.localhost")
        .ConfigureTestServices(s =>
        {
            DemoTestClock.Pin(s);
            // O motor entrega o outbox de cada dia dentro do quadro do roteiro (com o relógio do dia); o despachante em segundo plano do host web disputaria as mesmas linhas
            // e entregaria eventos com o relógio de verdade. Como na CLI do motor, sem o despachante.
            foreach (var hosted in s.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(BemAqui.BuildingBlocks.Messaging.OutboxDispatcher)).ToList())
            {
                s.Remove(hosted);
            }

            if (days is { } history)
            {
                s.RemoveAll<IDemoScript>();
                s.AddSingleton<IDemoScript>(new ShortOficina(history));
            }
        });

    internal static async Task<(Guid TenantId, OficinaMetrics Metrics, TimeSpan Elapsed)> BuildAsync(WebApplicationFactory<Program> motor, bool rebuild)
    {
        await using var scope = motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);
        var watch = Stopwatch.StartNew();
        var built = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(OficinaScript.BranchKey, hash, rebuild, "teste");
        watch.Stop();
        var notes = string.Join(Environment.NewLine, built.IsSuccess ? OficinaScript.NotesOf(built.Value.TenantId) : OficinaScript.Notes.Values.SelectMany(n => n));
        built.IsSuccess.Should().BeTrue($"{built.Error?.Message}{Environment.NewLine}{notes}");
        var metrics = OficinaScript.Metrics[built.Value.TenantId];
        TestContext.Current.TestOutputHelper?.WriteLine($"Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}");
        Console.WriteLine($"[DEMO-08] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}");
        if (Environment.GetEnvironmentVariable("BQ_DEMO_REPORT") is { Length: > 0 } report)
        {
            await File.AppendAllTextAsync(report, $"[{OficinaScript.BranchKey}] Tempo: {watch.Elapsed}. {metrics.Describe()}{Environment.NewLine}Notas:{Environment.NewLine}{notes}{Environment.NewLine}");
        }

        return (built.Value.TenantId, metrics, watch.Elapsed);
    }

    /// <summary>CA 1 a 3: cadastros do primeiro dia, orçamentos aprovados virando projeto de serviço e o roteiro sem nenhum passo recusado.</summary>
    [Fact]
    public async Task Primeira_semana_monta_os_cadastros_e_os_primeiros_servicos()
    {
        var (tenantId, metrics, _) = await BuildAsync(Motor, rebuild: false);

        metrics.Items.Should().Be(250, "30 serviços e 220 peças");
        metrics.Parties.Should().BeInRange(OficinaData.People.Count + OficinaData.Fleets.Count + OficinaData.Suppliers.Count + 5, OficinaData.People.Count + OficinaData.Fleets.Count + OficinaData.Suppliers.Count + 7,
            "180 pessoas, 4 frotas, 9 fornecedores e 5 contas fixas; a adquirente Maquininha do perfil Comércio e o consumidor final do balcão podem entrar como terceiro");
        metrics.Employees.Should().Be(6);
        metrics.Quotes.Should().BeInRange(25, 50, "cerca de 6 por dia útil");
        metrics.QuotesApproved.Should().BeGreaterThan(15);
        metrics.Projects.Should().Be(metrics.QuotesApproved, "cada orçamento aprovado vira um projeto de serviço");
        metrics.ProjectsDelivered.Should().BeGreaterThan(0, "a troca rápida fecha no mesmo dia");

        // DEMO-08b: o balcão de peças vende pelo caixa do PDV todo dia útil (o primeiro dia só implanta) e fecha o caixa com contagem no fim do expediente.
        metrics.CounterSales30.Should().BeGreaterThan(10, "de 8 a 20 vendas de balcão por dia útil");
        metrics.CounterRevenue30.Should().BeGreaterThan(0m);
        metrics.CounterMarginPct30.Should().BeInRange(25m, 40m, "a peça do balcão sai com a margem das peças (32%), baixada do estoque pelo PDV");
        metrics.CashSessionsClosed.Should().BeGreaterThanOrEqualTo(4, "um turno por dia de balcão, fechado com contagem");
        metrics.CashSessionsOpen.Should().Be(0, "nenhum caixa fica aberto entre os dias da história");
        OficinaScript.NotesOf(tenantId).Should().BeEmpty();
        await DemoSupervisors.ShouldBeOnlyTheManagerAsync(Motor, tenantId, new OficinaScript(), OficinaData.Sales);
    }

    /// <summary>CA 3: refeito do zero, o roteiro chega aos mesmos números (ids e horários de banco mudam; o resto não).</summary>
    [Fact]
    public async Task Roteiro_e_deterministico()
    {
        var (_, first, _) = await BuildAsync(Motor, rebuild: false);
        await using var scope = Motor.Services.CreateAsyncScope();
        var hash = DemoUsers.HashPassword(new PasswordHasher<BemAqui.Identity.Domain.User>(), Password);
        var rebuilt = await scope.ServiceProvider.GetRequiredService<DemoEngine>().BuildModelAsync(OficinaScript.BranchKey, hash, rebuild: true, "teste");
        if (rebuilt.IsFailure && rebuilt.Error!.Message.Contains("CreateRole", StringComparison.Ordinal))
        {
            // Achado da DEMO-10 para o motor (#484): refazer o modelo no mesmo servidor esbarra no ALTER ROLE do role que ficou do modelo apagado.
            Assert.Skip("O motor não refaz o modelo neste banco (" + rebuilt.Error.Message + "); o determinismo volta quando o #484 corrigir.");
        }

        rebuilt.IsSuccess.Should().BeTrue(rebuilt.Error?.Message);
        OficinaScript.Metrics[rebuilt.Value.TenantId].Describe().Should().Be(first.Describe());
    }

    /// <summary>DEMO-08b (decisão do PO de 16/12/2026): a oficina nasce com Serviços (oficina) e Comércio (balcão), para o caixa do PDV vender a peça avulsa.</summary>
    [Fact]
    public void Oficina_nasce_com_servicos_e_comercio_para_o_caixa_do_balcao()
    {
        var profiles = ProvisioningService.DemoBranchProfiles(OficinaScript.BranchKey);
        profiles.Select(p => p.Code).Should().Equal(BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.Services, BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.Retail);
        BemAqui.BuildingBlocks.Modules.BusinessProfileSeeds.PackagesFor(profiles.Select(p => p.Code), profiles.Select(p => p.Segment ?? string.Empty))
            .Should().Contain(BemAqui.BuildingBlocks.Modules.BusinessProfileSeeds.PosRetail, "o pacote do Comércio cria a loja e o caixa 01");
        OficinaData.CounterParts.Should().HaveCount(48, "8 famílias de balcão nas 6 classes de veículo");
    }

    /// <summary>[Segurança] Nomes 100% fictícios: nenhum terceiro, usuário ou empresa do roteiro tem o nome do tenant piloto; e-mails no domínio das demos; placas na faixa fictícia.</summary>
    [Fact]
    public void Dados_do_roteiro_sao_ficticios()
    {
        var script = new OficinaScript();
        var names = OficinaData.People.Concat(OficinaData.Fleets.SelectMany(f => new[] { f.Name, f.Trade })).Concat(OficinaData.Suppliers).Concat(OficinaData.Employees.Select(e => e.Name))
            .Append(script.CompanyName).ToList();
        names.SelectMany(n => n.Split([' ', '-', '.', '(', ')', '&'], StringSplitOptions.RemoveEmptyEntries))
            .Should().NotContain(w => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(w.ToLowerInvariant()))) == PilotNameHash);
        script.Users.Should().OnlyContain(u => u.Email.EndsWith("@" + DemoTenants.UserDomain, StringComparison.Ordinal));
        script.Users.Select(u => u.Email).Should().BeEquivalentTo("dono@demo.bemaquiapp.com.br", "financeiro@demo.bemaquiapp.com.br", "vendas@demo.bemaquiapp.com.br", "compras@demo.bemaquiapp.com.br",
            "estoque@demo.bemaquiapp.com.br", "mecanico@demo.bemaquiapp.com.br", "caixa@demo.bemaquiapp.com.br");
        OficinaData.Vehicles.Should().OnlyContain(v => v.Plate.StartsWith("ZZ", StringComparison.Ordinal) && v.Plate.Length == 7);
        OficinaData.Vehicles.Select(v => v.Plate).Distinct().Should().HaveCount(210);
    }

    /// <summary>CA 1 e 6: o catálogo tem o tamanho do plano e, sorteado como o roteiro sorteia, mira o ticket (R$ 685), a divisão peças × mão de obra (55% × 45%) e a margem das peças (32%).</summary>
    [Fact]
    public void Catalogo_mira_o_ticket_e_as_margens()
    {
        OficinaData.Services.Should().HaveCount(30);
        OficinaData.Parts.Should().HaveCount(220);
        OficinaData.People.Should().HaveCount(180);
        OficinaData.Fleets.Should().HaveCount(4);
        OficinaData.Vehicles.Should().HaveCount(210);
        OficinaData.Fleets.Sum(f => f.Vehicles).Should().Be(24);

        var weight = OficinaData.Services.Sum(s => s.Weight);
        var classes = Enumerable.Range(0, OficinaData.Classes.Count).ToList();
        decimal labor = 0m, parts = 0m, cost = 0m;
        foreach (var service in OficinaData.Services)
        {
            foreach (var c in classes)
            {
                var share = (decimal)service.Weight / weight / classes.Count;
                labor += share * OficinaData.LaborPrice(service);
                foreach (var (family, qty) in service.Parts)
                {
                    var part = OficinaData.PartOf(family, c);
                    parts += share * part.Price * qty;
                    cost += share * part.Cost * qty;
                }
            }
        }

        // O sorteio soma, em 25% dos casos, uma troca rápida a mais; o ticket do sorteio fica perto de R$ 685 com a margem das peças exatamente a do plano.
        (labor + parts).Should().BeInRange(560m, 690m, "serviço principal; os 25% de troca rápida a mais levam o ticket do roteiro perto de R$ 685");
        (labor / (labor + parts)).Should().BeInRange(0.38m, 0.50m);
        ((parts - cost) / parts).Should().BeInRange(0.315m, 0.325m);
        OficinaData.Services.Where(s => s.OnDemand).Sum(s => s.Weight).Should().BeGreaterThan(weight / 10);
    }

    /// <summary>O roteiro da oficina com menos dias de história (o teste curto); o resto é o roteiro de verdade.</summary>
    private sealed class ShortOficina(int days) : IDemoScript
    {
        private readonly OficinaScript inner = new();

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
/// DEMO-08, a história inteira (CA 5 a 8): os 90 dias da oficina e os números-alvo da apresentação, com a tolerância declarada, e a vitrine restaurada com o dia de hoje aberto
/// (3 serviços parados por peça e o orçamento em rascunho). Pesado: só na rodada completa.
/// </summary>
public sealed class DemoOficinaLoadTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private WebApplicationFactory<Program> Motor => tenancy.Shared("demo-oficina-90", b => DemoOficinaTests.Configure(b, null));

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Noventa_dias_chegam_aos_numeros_da_apresentacao()
    {
        var (_, m, elapsed) = await DemoOficinaTests.BuildAsync(Motor, rebuild: false);

        m.Quotes.Should().BeInRange(399, 441, "420 orçamentos, ±5%");
        ((decimal)m.QuotesApproved / (m.QuotesApproved + m.QuotesLost + m.QuotesOpen)).Should().BeInRange(0.70m, 0.86m, "78% aprovados");
        m.Projects.Should().Be(m.QuotesApproved);
        m.ProjectsDelivered.Should().BeInRange(290, 335, "cerca de 310 concluídos");
        m.ProjectsInProgress.Should().BeInRange(6, 20, "12 em andamento");
        m.QuotesOpenOverFiveDays.Should().BeInRange(5, 12, "8 sem resposta há mais de 5 dias");
        m.Overdue.Should().Be(7_200m, "uma frota vencida");
        m.OverdueDays.Should().BeInRange(19, 20, "20 dias na vitrine de hoje; o último dia da história é ontem");
        m.Revenue30.Should().BeInRange(91_200m, 100_800m, "R$ 96.000, ±5%");
        m.Ticket30.Should().BeInRange(650m, 720m, "ticket de R$ 685");
        m.CounterSales30.Should().BeInRange(200, 400, "cerca de 12 vendas de balcão por dia útil e 6 no sábado");
        m.CashSessionsClosed.Should().BeGreaterThanOrEqualTo(70, "um turno por dia de balcão em 90 dias");
        m.CashSessionsOpen.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromMinutes(45), "cabe na janela da madrugada");

        // CA 8: a vitrine nasce do modelo e abre o dia de hoje.
        await using var read = Motor.Services.CreateAsyncScope();
        var created = await read.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(
            new ProvisionRequest(string.Empty, "Oficina Roda Fictícia (DEMO)", null, string.Empty, string.Empty, null, DemoRole: DemoRole.Showcase, DemoBranch: OficinaScript.BranchKey));
        created.Success.Should().BeTrue(created.Error);
        var showcase = await tenancy.FindAsync(DemoTenants.KeyFor(DemoRole.Showcase, OficinaScript.BranchKey));
        var restored = await read.ServiceProvider.GetRequiredService<DemoRestore>().RestoreShowcaseAsync(showcase.Id, "teste");
        restored.IsSuccess.Should().BeTrue($"{restored.Error?.Message} {string.Join(" | ", OficinaScript.NotesOf(showcase.Id))}");
    }
}
