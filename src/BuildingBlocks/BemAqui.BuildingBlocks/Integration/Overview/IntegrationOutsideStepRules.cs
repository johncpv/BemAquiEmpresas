using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Integration.Overview;

/// <summary>
/// Regras comuns da anotação dos passos de fora dos checklists da Central (ITG-03 no Inter, ITG-04 no fiscal): só passo de fora declarado no catálogo,
/// data obrigatória, não futura e de até um ano atrás (366 dias, hoje em America/Sao_Paulo). Cada módulo grava a anotação na própria tabela.
/// </summary>
public static class IntegrationOutsideStepRules
{
    /// <summary>Anotação mais antiga aceita (bom senso: o passo de fora não fica um ano esperando).</summary>
    public const int MaxPastDays = 366;

    public const string StepNotOutsideMessage = "Este passo não é anotado: ele marca sozinho quando o dado chega ao sistema.";
    public const string FutureMessage = "A data não pode ser futura.";
    public const string TooOldMessage = "A data não pode ser de mais de um ano atrás.";
    public const string DateRequiredMessage = "Informe a data.";
    public const string ConcurrentMessage = "Este passo acabou de ser anotado ou desfeito em outra tela. Atualize a página e tente de novo.";

    /// <summary>Só os passos de fora da integração no catálogo (o de dentro marca sozinho; código desconhecido também é recusado).</summary>
    public static Error? StepRefusal(string integrationKey, string stepKey) =>
        IntegrationCatalog.IsOutside(integrationKey, stepKey)
            ? null
            : Error.Validation("integration_step_not_outside", StepNotOutsideMessage, new Dictionary<string, string[]> { ["stepKey"] = [StepNotOutsideMessage] });

    /// <summary>Data obrigatória, não futura e de até um ano atrás.</summary>
    public static Error? DateRefusal(DateOnly? doneOn, DateOnly today)
    {
        var message = doneOn switch
        {
            null => DateRequiredMessage,
            { } d when d > today => FutureMessage,
            { } d when d < today.AddDays(-MaxPastDays) => TooOldMessage,
            _ => null,
        };
        return message is null ? null : Error.Validation("integration_step_date_invalid", message, new Dictionary<string, string[]> { ["doneOn"] = [message] });
    }

    /// <summary>Duas telas anotando ou desfazendo o mesmo passo ao mesmo tempo: a segunda recebe 409, sem gravar nada.</summary>
    public static Error Concurrent() => Error.Conflict("integration_step_concurrent", ConcurrentMessage);
}
