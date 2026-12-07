using System.Globalization;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Textos da assinatura num lugar só (REC-01a CA 2, 10 e 11): o resumo da tela, a regra de início ("Começa quando o projeto for aceito") e as cláusulas em
/// linguagem clara para o PDF do orçamento e do contrato.
/// </summary>
public static class SubscriptionTexts
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Money(decimal value) => value.ToString("C2", PtBr);

    private static string Pct(decimal value) => value.ToString("0.##", PtBr) + "%";

    /// <summary>"Mensalidade R$ 450,00, vence dia 10, início na aprovação".</summary>
    public static string Summary(SubscriptionTerms terms, ExecutionKind kind = ExecutionKind.Service, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return $"Mensalidade {Money(terms.MonthlyAmount)}, vence dia {terms.DueDay}, início {Start(terms, kind, stageName)}";
    }

    /// <summary>Regra de início para a aba do contrato: "Começa na aprovação", "Começa em 01/12/2026", "Começa quando o projeto for aceito".</summary>
    public static string StartRule(SubscriptionTerms terms, ExecutionKind kind = ExecutionKind.Service, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms.StartMode switch
        {
            SubscriptionStartMode.Approval => "Começa na aprovação",
            SubscriptionStartMode.Date => $"Começa em {terms.StartDate:dd/MM/yyyy}",
            _ => "Começa " + EventPhrase(terms.TriggerEvent, kind, terms.TriggerStageCode, stageName),
        };
    }

    /// <summary>
    /// REC-01g CA 7: "3 × R$ 49,90 = R$ 149,70 por mês" quando a quantidade não é 1; com quantidade 1 (ou sem ela), "R$ 149,70 por mês", como antes.
    /// </summary>
    public static string MonthlyText(decimal monthly, decimal? quantity, decimal? unitPrice) =>
        quantity is { } q && unitPrice is { } price && q != 1m
            ? $"{q.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} × {Money(price)} = {Money(monthly)} por mês"
            : Money(monthly) + " por mês";

    /// <summary>Cláusulas do bloco "Assinatura" do PDF (CA 11), uma por linha, na ordem do contrato.</summary>
    public static IReadOnlyList<(string Label, string Text)> Clauses(SubscriptionTerms terms, ExecutionKind kind = ExecutionKind.Service, string? stageName = null,
        decimal? quantity = null, decimal? unitPrice = null)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return
        [
            ("Mensalidade", MonthlyText(terms.MonthlyAmount, quantity, unitPrice)),
            ("Vencimento", $"todo dia {terms.DueDay}"),
            ("Início", StartRule(terms, kind, stageName).Replace("Começa ", string.Empty, StringComparison.Ordinal)),
            ("Fidelidade", terms.FidelityMonths == 0 ? "sem fidelidade" : terms.FidelityMonths == 1 ? "1 mês" : $"{terms.FidelityMonths} meses"),
            ("Carência", terms.FreeMonths == 0 ? "sem carência" : terms.FreeMonths == 1 ? "1 mês sem cobrança" : $"{terms.FreeMonths} meses sem cobrança"),
            ("1º mês", terms.FirstMonthMode == FirstMonthMode.Full ? "cobrado cheio" : "proporcional aos dias de uso"),
            ("Reajuste", terms.AdjustmentIndex switch
            {
                AdjustmentIndex.Ipca => "anual pelo IPCA",
                AdjustmentIndex.IgpM => "anual pelo IGP-M",
                AdjustmentIndex.Fixed => $"anual de {Pct(terms.AdjustmentFixedPct ?? 0)}",
                _ => "sem reajuste",
            }),
            ("Multa de rescisão", terms.EarlyCancelFeePct is { } fee and > 0
                ? $"{Pct(fee)} das mensalidades que faltam para completar a fidelidade"
                : "sem multa"),
            ("Aviso prévio", terms.NoticeDays == 0 ? "sem aviso prévio" : $"{terms.NoticeDays} dias"),
        ];
    }

    /// <summary>Rótulo da situação para chip e PDF.</summary>
    public static string StatusLabel(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.Scheduled => "Agendada",
        SubscriptionStatus.Active => "Ativa",
        SubscriptionStatus.Suspended => "Suspensa",
        SubscriptionStatus.Cancelled => "Cancelada",
        _ => "Encerrada",
    };

    private static string Start(SubscriptionTerms terms, ExecutionKind kind, string? stageName) => terms.StartMode switch
    {
        SubscriptionStartMode.Approval => "na aprovação",
        SubscriptionStartMode.Date => $"em {terms.StartDate:dd/MM/yyyy}",
        _ => EventPhrase(terms.TriggerEvent, kind, terms.TriggerStageCode, stageName),
    };

    private static string EventPhrase(TriggerEvent? trigger, ExecutionKind kind, string? stageCode, string? stageName) => trigger switch
    {
        TriggerEvent.Delivered => "quando o projeto for entregue",
        TriggerEvent.TechnicalAcceptance => kind == ExecutionKind.Service ? "quando o projeto for aceito" : "no aceite técnico do projeto",
        TriggerEvent.StageCompleted => "ao concluir a " + MilestoneEventLabels.Stage(stageCode, stageName),
        _ => "no evento do projeto",
    };
}
