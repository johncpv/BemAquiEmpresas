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
public sealed class ConfiguratorCalculator(ConfiguratorCalculationGate gate, IOptions<ConfiguratorCalculationOptions> options, ITenantContext tenant)
{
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
        deadline.CancelAfter(options.Value.CalculationTimeout);
        return ConfiguratorEngine.Calculate(definition, inputs, converter, new CalculationOptions { IncludeExplanation = includeExplanation }, deadline.Token);
    }
}
