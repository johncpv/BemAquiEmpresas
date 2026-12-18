using BemAqui.SharedKernel;

namespace BemAqui.Fiscal.Domain;

/// <summary>
/// Anotação de um passo de fora do sistema no checklist do fiscal (ITG-04, <c>fiscal.fiscal_outside_steps</c>): "Comprei o A1 em…", "Recebi as respostas da
/// contadora em…", "Recebi os dados da prefeitura em…", "Conferi o CNAE em…". Só anotação (nada muda no Emissor nem no sistema), com a data de negócio
/// informada por quem edita as Configurações e auditoria. Uma por integração e passo (o fiscal é um por empresa: sem conta, ao contrário do Inter). Sem prazo
/// de espera (decisão 1 do PO). Desfazer apaga a linha; o antes fica na auditoria.
/// </summary>
public sealed class FiscalOutsideStep : Entity, IAuditable
{
    public string IntegrationKey { get; init; } = string.Empty;

    public string StepKey { get; init; } = string.Empty;

    /// <summary>Data informada (não futura, até um ano atrás).</summary>
    public DateOnly DoneOn { get; set; }

    public Guid CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? UpdatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }
}
