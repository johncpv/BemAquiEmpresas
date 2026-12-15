using BemAqui.Configurator.Application;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-02e (revisão I-2 e M-2): uma conferência por vez por tenant e cota por minuto do tenant, ambas com 429.</summary>
public class ConfiguratorImportGateTests
{
    private static readonly Guid TenantA = Guid.Parse("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-7000-8000-00000000000b");

    private static ConfiguratorImportGate Gate(int perMinute = 60, TimeProvider? clock = null) =>
        new(Options.Create(new ConfiguratorImportOptions { PermitPerMinutePerTenant = perMinute, WaitTimeout = TimeSpan.FromMilliseconds(60) }), clock ?? TimeProvider.System);

    [Fact]
    public async Task Segunda_conferencia_do_mesmo_tenant_espera_a_vaga_e_recebe_429_import_busy_mas_outro_tenant_entra()
    {
        using var gate = Gate();
        using var first = (await gate.EnterAsync(TenantA)).Value;
        var second = await gate.EnterAsync(TenantA);
        second.IsFailure.Should().BeTrue();
        second.Error!.Type.Should().Be(ErrorType.TooManyRequests);
        second.Error.Code.Should().Be("import_busy");

        using var other = (await gate.EnterAsync(TenantB)).Value;
        other.Should().NotBeNull();
    }

    [Fact]
    public async Task Vaga_liberada_deixa_a_proxima_entrar()
    {
        using var gate = Gate();
        (await gate.EnterAsync(TenantA)).Value.Dispose();
        var next = await gate.EnterAsync(TenantA);
        next.IsSuccess.Should().BeTrue();
        next.Value.Dispose();
    }

    [Fact]
    public async Task Cota_por_minuto_do_tenant_recusa_a_excedente_e_volta_na_janela_seguinte()
    {
        var clock = new Clock();
        using var gate = Gate(2, clock);
        for (var i = 0; i < 2; i++)
        {
            (await gate.EnterAsync(TenantA)).Value.Dispose();
        }

        var third = await gate.EnterAsync(TenantA);
        third.IsFailure.Should().BeTrue();
        third.Error!.Code.Should().Be("configurator_import_rate_limited");
        (await gate.EnterAsync(TenantB)).IsSuccess.Should().BeTrue("a cota é por tenant");

        clock.Advance(TimeSpan.FromSeconds(61));
        (await gate.EnterAsync(TenantA)).IsSuccess.Should().BeTrue();
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
