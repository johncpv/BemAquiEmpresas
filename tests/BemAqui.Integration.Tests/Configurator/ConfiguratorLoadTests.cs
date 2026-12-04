using System.Diagnostics;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-E1 CA 10 (revisão M-6): 200 memoriais de um configurador fictício no teto do motor (300 cálculos, 500 regras de material, tabela de 2.000
/// linhas), por dois tenants de teste ao mesmo tempo. Cada cálculo termina dentro do teto de 500 ms, o percentil 95 fica abaixo dele, e o
/// semáforo por tenant impede que um tenant ocupe todos os cálculos: o outro continua sendo atendido. Só na rodada completa do CI.
/// </summary>
[Trait(LoadTest.Trait, LoadTest.Value)]
public class ConfiguratorLoadTests
{
    private static readonly Guid TenantA = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-7000-8000-0000000000b1");

    private sealed class FixedTenant(Guid id) : ITenantContext
    {
        public TenantInfo? Tenant { get; } = new(id, "carga", default);
    }

    private static readonly TimeSpan Ceiling = TimeSpan.FromMilliseconds(500);

    /// <summary>Configurador fictício no teto: 300 cálculos (cada um busca na tabela de 2.000 linhas) e 500 regras de material.</summary>
    private static CompiledDefinition CeilingDefinition()
    {
        var table = new TableDef("grande", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
            [.. Enumerable.Range(1, 2000).Select(i => (IReadOnlyList<TableCell>)[TableCell.Of(i), TableCell.Of(i)])]);
        var definition = new ConfiguratorDefinition
        {
            Questions = Lab.Questions,
            Tables = [table],
            Calculations = [.. Enumerable.Range(0, 300).Select(i => new CalculationDef("c" + i, $"BUSCAR(grande; v; n * 10 + {i % 10})"))],
            Rules = [.. Enumerable.Range(0, 500).Select(i => new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", $"c{i % 300} / 100", Condition: "n >= 0"))],
        };
        return Lab.Compile(definition);
    }

    private static ConfiguratorCalculator Calculator(ConfiguratorCalculationGate gate, ConfiguratorCalculationOptions options, Guid tenant) =>
        new(gate, Options.Create(options), new FixedTenant(tenant));

    private static Dictionary<string, InputValue> Inputs(int n) => Lab.Inputs(i => i["n"] = InputValue.Of(1 + n % 90));

    [Fact]
    public async Task Duzentos_memoriais_no_teto_por_dois_tenants_ficam_dentro_de_500_ms_e_p95_abaixo_do_teto()
    {
        var compiled = CeilingDefinition();
        var options = new ConfiguratorCalculationOptions();
        using var gate = new ConfiguratorCalculationGate(Options.Create(options));
        var timings = new System.Collections.Concurrent.ConcurrentBag<(Guid Tenant, double Ms, CalculationStatus Status)>();

        // Cada tenant usa as duas vagas que tem (MaxPerTenant): 2 trabalhadores por tenant, 50 memoriais cada = 100 por tenant, 200 no total.
        async Task Worker(Guid tenant, int first)
        {
            var calculator = Calculator(gate, options, tenant);
            for (var i = 0; i < 50; i++)
            {
                var watch = Stopwatch.StartNew();
                var output = await calculator.CalculateAsync(compiled, Inputs(first + i), converter: null, includeExplanation: false);
                watch.Stop();
                output.IsSuccess.Should().BeTrue(output.Error?.Message);
                timings.Add((tenant, watch.Elapsed.TotalMilliseconds, output.Value.Result.Status));
            }
        }

        await Task.WhenAll(Worker(TenantA, 0), Worker(TenantA, 50), Worker(TenantB, 100), Worker(TenantB, 150));

        timings.Should().HaveCount(200);
        timings.Should().OnlyContain(t => t.Status == CalculationStatus.Completed, "o motor não pode abortar pelo teto de 500 ms nem pelo de passos");
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            var ordered = timings.Where(t => t.Tenant == tenant).Select(t => t.Ms).Order().ToList();
            ordered.Should().HaveCount(100);
            var p95 = ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
            p95.Should().BeLessThan(Ceiling.TotalMilliseconds, $"p95 do tenant {tenant}");
            ordered[^1].Should().BeLessThan(Ceiling.TotalMilliseconds * 2, "o máximo tolera a variação do CI, mas o motor já abortaria acima do teto");
        }
    }

    [Fact]
    public async Task Tenant_que_ocupa_as_suas_vagas_nao_impede_o_outro()
    {
        var compiled = CeilingDefinition();
        var options = new ConfiguratorCalculationOptions { WaitTimeout = TimeSpan.FromMilliseconds(150) };
        using var gate = new ConfiguratorCalculationGate(Options.Create(options));

        // O tenant A segura as duas vagas que tem.
        using var first = (await gate.EnterAsync(TenantA)).Value;
        using var second = (await gate.EnterAsync(TenantA)).Value;

        var blocked = await Calculator(gate, options, TenantA).CalculateAsync(compiled, Inputs(1), null, includeExplanation: false);
        blocked.IsFailure.Should().BeTrue();
        blocked.Error!.Code.Should().Be("calculation_busy");

        // Enquanto isso, o tenant B é atendido, e a enxurrada do A só recebe 429 ou espera a sua vez.
        var flood = Enumerable.Range(0, 30).Select(i => Calculator(gate, options, TenantA).CalculateAsync(compiled, Inputs(i), null, includeExplanation: false)).ToList();
        var served = new List<Result<CalculationOutput>>();
        for (var i = 0; i < 10; i++)
        {
            served.Add(await Calculator(gate, options, TenantB).CalculateAsync(compiled, Inputs(i), null, includeExplanation: false));
        }

        served.Should().OnlyContain(r => r.IsSuccess && r.Value.Result.Status == CalculationStatus.Completed);
        var floodResults = await Task.WhenAll(flood);
        floodResults.Should().OnlyContain(r => r.IsFailure && r.Error!.Code == "calculation_busy", "o tenant A não tem vaga livre enquanto segura as duas");
    }
}
