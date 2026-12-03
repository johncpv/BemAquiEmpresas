using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Executa o motor com a porta de concorrência e o prazo (CA 33 e 34): cria o <see cref="CancellationTokenSource"/> com o teto de tempo (o
/// domínio não lê relógio) e só calcula depois de entrar no <see cref="ConfiguratorCalculationGate"/>. O tenant da porta vem do
/// <see cref="ITenantContext"/> da requisição (CFG-01b), nunca de um parâmetro que a rota poderia montar.
/// </summary>
/// <summary>A definição montada e o conversor de unidades, preparados dentro da porta de cálculo.</summary>
public sealed record PreparedCalculation(CompiledDefinition Definition, IReadOnlyDictionary<string, InputValue> Inputs, IUnitConverter? Converter);

public sealed class ConfiguratorCalculator(ConfiguratorCalculationGate gate, IOptions<ConfiguratorCalculationOptions> options, ITenantContext tenant)
{
    /// <summary>Prazo zero cancela na hora (sem depender do temporizador do pool, que atrasa sob carga); os demais usam <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.</summary>
    private static void ArmDeadline(CancellationTokenSource deadline, TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return; // sem prazo
        }

        if (timeout <= TimeSpan.Zero)
        {
            deadline.Cancel();
            return;
        }

        deadline.CancelAfter(timeout);
    }

    public async Task<Result<CalculationOutput>> CalculateAsync(
        CompiledDefinition definition,
        IReadOnlyDictionary<string, InputValue> inputs,
        IUnitConverter? converter,
        bool includeExplanation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inputs);
        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("O cálculo do configurador exige um tenant resolvido.");
        var entered = await gate.EnterAsync(tenantId, cancellationToken);
        if (entered.IsFailure)
        {
            return entered.Error!;
        }

        using var lease = entered.Value;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ArmDeadline(deadline, options.Value.CalculationTimeout);
        return ConfiguratorEngine.Calculate(definition, inputs, converter, new CalculationOptions { IncludeExplanation = includeExplanation }, deadline.Token);
    }

    /// <summary>
    /// Como <see cref="CalculateAsync(CompiledDefinition, IReadOnlyDictionary{string, InputValue}, IUnitConverter?, bool, CancellationToken)"/>, mas a montagem
    /// da definição (leitura de tabelas e do Estoque, compilação) roda DENTRO da porta, para o rascunho e a substituída não furarem o limite de
    /// concorrência. O prazo do motor vale só para o cálculo; a montagem sem acerto no cache fica protegida pela porta.
    /// </summary>
    public async Task<Result<CalculationOutput>> CalculateAsync(
        Func<CancellationToken, Task<Result<PreparedCalculation>>> prepare,
        bool includeExplanation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("O cálculo do configurador exige um tenant resolvido.");
        var entered = await gate.EnterAsync(tenantId, cancellationToken);
        if (entered.IsFailure)
        {
            return entered.Error!;
        }

        using var lease = entered.Value;
        var prepared = await prepare(cancellationToken);
        if (prepared.IsFailure)
        {
            return prepared.Error!;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ArmDeadline(deadline, options.Value.CalculationTimeout);
        return ConfiguratorEngine.Calculate(prepared.Value.Definition, prepared.Value.Inputs, prepared.Value.Converter, new CalculationOptions { IncludeExplanation = includeExplanation }, deadline.Token);
    }
}
