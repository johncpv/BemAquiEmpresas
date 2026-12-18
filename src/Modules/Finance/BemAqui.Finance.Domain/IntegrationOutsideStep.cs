using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Anotação de um passo de fora do sistema no checklist do Banco Inter (ITG-03 CA 2, <c>finance.integration_outside_steps</c>): "Pedi ao Inter em…",
/// "Aprovada em…", "Baixei em…". Só anotação (nada muda no banco nem no sistema), com a data de negócio informada por quem edita as Configurações e
/// auditoria. Uma por integração, passo e conta 077 (ADR 0032: a integração é por conta). Antes de existir conta do Inter, fica "sem conta"
/// (<see cref="BankAccountId"/> nulo) e é adotada pela primeira conta do Inter cadastrada (decisão 1 do PO). Desfazer apaga a linha; o antes fica na auditoria.
/// </summary>
public sealed class IntegrationOutsideStep : Entity, IAuditable
{
    public string IntegrationKey { get; init; } = string.Empty;

    public string StepKey { get; init; } = string.Empty;

    public Guid? BankAccountId { get; set; }

    /// <summary>Data informada (não futura, até um ano atrás).</summary>
    public DateOnly DoneOn { get; set; }

    public Guid CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? UpdatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }
}
