using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 34: dois semáforos (por tenant e global) à frente do cálculo; quem não entra no prazo recebe 429 <c>calculation_busy</c>.</summary>
public class ConfiguratorCalculationGateTests
{
    private static ConfiguratorCalculationGate Gate(int perTenant = 2, int global = 8, int waitMs = 60) =>
        new(Options.Create(new ConfiguratorCalculationOptions { MaxPerTenant = perTenant, MaxGlobal = global, WaitTimeout = TimeSpan.FromMilliseconds(waitMs) }));

    private static readonly Guid TenantA = Guid.Parse("00000000-0000-7000-8000-00000000000a");

    private sealed class FixedTenant(Guid id) : BemAqui.BuildingBlocks.Tenancy.ITenantContext
    {
        public BemAqui.BuildingBlocks.Tenancy.TenantInfo? Tenant { get; } = new(id, "t", default);
    }
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-7000-8000-00000000000b");
    private static readonly Guid TenantC = Guid.Parse("00000000-0000-7000-8000-00000000000c");

    [Fact]
    public void Padroes_sao_2_por_tenant_8_global_1_segundo_de_espera_e_500_ms_de_calculo()
    {
        var options = new ConfiguratorCalculationOptions();
        options.MaxPerTenant.Should().Be(2);
        options.MaxGlobal.Should().Be(8);
        options.WaitTimeout.Should().Be(TimeSpan.FromSeconds(1));
        options.CalculationTimeout.Should().Be(TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Terceiro_calculo_do_mesmo_tenant_recebe_429_calculation_busy_com_retry_after()
    {
        using var gate = Gate();
        using var first = (await gate.EnterAsync(TenantA)).Value;
        using var second = (await gate.EnterAsync(TenantA)).Value;
        var third = await gate.EnterAsync(TenantA);
        third.IsFailure.Should().BeTrue();
        third.Error!.Type.Should().Be(ErrorType.TooManyRequests);
        third.Error.Code.Should().Be("calculation_busy");
        third.Error.Data!["retryAfterSeconds"].Should().Be(1);
    }

    [Fact]
    public async Task Vaga_liberada_deixa_o_proximo_entrar()
    {
        using var gate = Gate();
        var first = (await gate.EnterAsync(TenantA)).Value;
        using var second = (await gate.EnterAsync(TenantA)).Value;
        (await gate.EnterAsync(TenantA)).IsFailure.Should().BeTrue();
        first.Dispose();
        (await gate.EnterAsync(TenantA)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Quem_espera_entra_se_a_vaga_abre_dentro_do_prazo()
    {
        using var gate = Gate(perTenant: 1, waitMs: 2_000);
        var first = (await gate.EnterAsync(TenantA)).Value;
        var waiting = gate.EnterAsync(TenantA);
        await Task.Delay(50);
        waiting.IsCompleted.Should().BeFalse();
        first.Dispose();
        (await waiting).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Tenants_diferentes_nao_disputam_a_vaga_um_do_outro()
    {
        using var gate = Gate(perTenant: 1);
        using var a = (await gate.EnterAsync(TenantA)).Value;
        using var b = (await gate.EnterAsync(TenantB)).Value;
        (await gate.EnterAsync(TenantA)).IsFailure.Should().BeTrue();
        (await gate.EnterAsync(TenantB)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Limite_global_vale_entre_tenants_e_a_recusa_nao_vaza_vaga_do_tenant()
    {
        using var gate = Gate(perTenant: 2, global: 3);
        var a1 = (await gate.EnterAsync(TenantA)).Value;
        using var a2 = (await gate.EnterAsync(TenantA)).Value;
        using var b1 = (await gate.EnterAsync(TenantB)).Value;

        // O processo está cheio: o tenant C é recusado, e a vaga que ele pegou do tenant dele tem de voltar.
        for (var i = 0; i < 5; i++)
        {
            var refused = await gate.EnterAsync(TenantC);
            refused.IsFailure.Should().BeTrue();
            refused.Error!.Code.Should().Be("calculation_busy");
        }

        a1.Dispose();
        using var c1 = (await gate.EnterAsync(TenantC)).Value;
        a2.Dispose();
        using var c2 = (await gate.EnterAsync(TenantC)).Value;
        (await gate.EnterAsync(TenantC)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Descartar_a_vaga_duas_vezes_libera_uma_so()
    {
        using var gate = Gate(perTenant: 1);
        var first = (await gate.EnterAsync(TenantA)).Value;
        first.Dispose();
        first.Dispose();
        using var second = (await gate.EnterAsync(TenantA)).Value;
        (await gate.EnterAsync(TenantA)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Cancelamento_de_quem_chamou_propaga_e_nao_vaza_vaga()
    {
        using var gate = Gate(perTenant: 1, waitMs: 5_000);
        var holder = (await gate.EnterAsync(TenantA)).Value;
        using var cts = new CancellationTokenSource();
        var waiting = gate.EnterAsync(TenantA, cts.Token);
        await cts.CancelAsync();
        await ((Func<Task>)(async () => await waiting)).Should().ThrowAsync<OperationCanceledException>();
        holder.Dispose();
        (await gate.EnterAsync(TenantA)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Rajada_de_cem_chamadas_nunca_passa_do_limite_de_simultaneos()
    {
        using var gate = Gate(perTenant: 2, global: 8, waitMs: 5_000);
        var inside = 0;
        var peak = 0;
        var tasks = Enumerable.Range(0, 100).Select(i => Task.Run(async () =>
        {
            using var lease = (await gate.EnterAsync(TenantA)).Value;
            var now = Interlocked.Increment(ref inside);
            int seen;
            do
            {
                seen = Volatile.Read(ref peak);
            }
            while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);
            await Task.Delay(2);
            Interlocked.Decrement(ref inside);
        }));
        await Task.WhenAll(tasks);
        peak.Should().BeInRange(1, 2);
    }

    [Fact]
    public async Task Calculadora_calcula_dentro_da_porta_e_devolve_429_quando_ocupada()
    {
        var options = Options.Create(new ConfiguratorCalculationOptions { MaxPerTenant = 1, MaxGlobal = 8, WaitTimeout = TimeSpan.FromMilliseconds(40) });
        using var gate = new ConfiguratorCalculationGate(options);
        var calculator = new ConfiguratorCalculator(gate, options, new FixedTenant(TenantA));
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a + b")));

        var ok = await calculator.CalculateAsync(compiled, Lab.Inputs(), null, includeExplanation: true);
        ok.IsSuccess.Should().BeTrue();
        ok.Value.Result.Values.Single().Value.Number.Should().Be(7m);
        ok.Value.Explanation.Should().NotBeNull();

        using var held = (await gate.EnterAsync(TenantA)).Value;
        var busy = await calculator.CalculateAsync(compiled, Lab.Inputs(), null, includeExplanation: false);
        busy.IsFailure.Should().BeTrue();
        busy.Error!.Code.Should().Be("calculation_busy");
    }

    private sealed class SlowConverter : IUnitConverter
    {
        public decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId)
        {
            Thread.Sleep(150);
            return quantity;
        }
    }

    [Fact]
    public async Task Calculadora_cria_o_prazo_e_o_calculo_que_passa_dele_volta_abortado_sem_lancar()
    {
        var options = Options.Create(new ConfiguratorCalculationOptions { CalculationTimeout = TimeSpan.FromMilliseconds(10) });
        using var gate = new ConfiguratorCalculationGate(options);
        var calculator = new ConfiguratorCalculator(gate, options, new FixedTenant(TenantA));
        var definition = Lab.Base() with
        {
            Rules = [new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", UnitId: FakeItems.OtherUnit)],
            Checks = [new CheckDef(Guid.NewGuid(), string.Join("+", Enumerable.Repeat("a", 297)) + " > 0", CheckSeverity.Warn, "m")],
        };
        var result = await calculator.CalculateAsync(Lab.Compile(definition), Lab.Inputs(), new SlowConverter(), includeExplanation: false);
        result.IsSuccess.Should().BeTrue();
        result.Value.Result.Status.Should().Be(CalculationStatus.Aborted);
        result.Value.Result.Aborted!.Code.Should().Be(EngineErrorCodes.CalculationLimitExceeded);
    }
}
