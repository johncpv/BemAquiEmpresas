using BemAqui.BuildingBlocks.Demo;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// Data de referência dos testes de demonstração: com <c>BQ_DEMO_TODAY=aaaa-mm-dd</c>, o "hoje" do motor (fora do quadro do roteiro) passa a ser esse dia, para
/// reproduzir a história de uma data qualquer (calibragem de 19/12/2026). Dentro do quadro vale a hora do roteiro, como no Host. Sem a variável, nada muda.
/// </summary>
internal static class DemoTestClock
{
    public const string Variable = "BQ_DEMO_TODAY";

    public static void Pin(IServiceCollection services)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } text)
        {
            return;
        }

        var target = DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var now = TimeProvider.System.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, BemAqui.BuildingBlocks.Time.BusinessTime.Zone).DateTime);
        services.AddSingleton<TimeProvider>(new ShiftedClock(TimeSpan.FromDays(target.DayNumber - today.DayNumber)));
    }

    private sealed class ShiftedClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ScriptScope.Current?.Now ?? System.GetUtcNow() + offset;

        public override TimeZoneInfo LocalTimeZone => System.LocalTimeZone;
    }
}
