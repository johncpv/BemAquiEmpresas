namespace BemAqui.Configurator.Contracts;

/// <summary>Etapa do roteiro escolhido pela Produção, como ela a passa ao Configurador (CFG-06 CA 6): letra, horas padrão e as duas marcas que protegem a etapa.</summary>
public sealed record RoutingStepInput(string Code, decimal StandardHours, bool IsQualityStep, bool RequiresApproval);

/// <summary>Por letra: se a etapa entra e com quantas horas (já com as proteções aplicadas; sem regra, as horas do roteiro). Nunca fórmula nem explicação (CA 12).</summary>
public sealed record RoutingStepDecision(string Code, bool Included, decimal Hours);

/// <summary>
/// O roteiro pelo memorial validado do item do projeto (CFG-06): o memorial aplicado (raiz, número e revisão), o configurador (para o aviso de letra que
/// não existe no roteiro, CA 10), a decisão por letra de cada etapa passada, as letras das regras que o roteiro não tem e os avisos em texto fixo (etapa que
/// ficou com o roteiro porque a regra deu fora das regras, negativa ou acima do teto, CA 7).
/// </summary>
public sealed record ConfiguredRouting(
    Guid RootId,
    string Number,
    int Revision,
    Guid ConfiguratorId,
    string ConfiguratorName,
    IReadOnlyList<RoutingStepDecision> Steps,
    IReadOnlyList<string> MissingCodes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Contrato de leitura do roteiro pelo memorial (CFG-06, revisão A-12): a Produção escolhe o roteiro, lê as etapas na Engenharia e as passa aqui com o item do
/// projeto; o Configurador acha o memorial validado vigente pelo item gravado no memorial (nunca por id que o chamador escolha), calcula as regras de roteiro
/// da revisão do configurador daquele memorial com as respostas dele e devolve, por letra, entra ou não e as horas. Sem memorial validado, sem regras de
/// roteiro, sem etapas, com o módulo <c>configurator</c> não liberado ou com qualquer falha do cálculo: nulo, e a Produção segue o caminho de hoje (CA 11).
/// Nunca falha a criação da OS. Quem chama confere as próprias permissões.
/// </summary>
public interface IConfigurationRouting
{
    Task<ConfiguredRouting?> RoutingAsync(Guid projectItemId, IReadOnlyList<RoutingStepInput> steps, CancellationToken cancellationToken = default);
}
