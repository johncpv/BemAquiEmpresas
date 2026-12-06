using System.Text.Json.Serialization;

namespace BemAqui.Finance.Application.PartnerHealth;

/// <summary>Gravidade de um item da saúde: <c>Critical</c> (impede fechar o mês), <c>Warning</c> (pede ação) ou <c>Info</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartnerHealthSeverity>))]
public enum PartnerHealthSeverity
{
    Critical,
    Warning,
    Info,
}

/// <summary>Situação de uma conferência do plano §5.3 na saúde (CA 5): confere, tem diferença, ainda sem dado para conferir ou o aplicativo não mandou.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartnerHealthCheckState>))]
public enum PartnerHealthCheckState
{
    Ok,
    Difference,
    Unavailable,
    NotSent,
}

/// <summary>
/// Item da saúde (CA 1 a 3): o que está pendente, numa linha, e o link já na tela dona da ação (mapa, conciliação, fechamento, eventos enviados). <c>Link</c> nulo
/// quando quem vê não pode abrir a tela dona (sem <c>finance.view</c>).
/// </summary>
public sealed record PartnerHealthItem(string Code, PartnerHealthSeverity Severity, string Text, string? Link, string Action);

/// <summary>
/// Uma conta em que o aplicativo manda lote: o último lote (data e situação), dias úteis sem lote e os dias que faltam depois do prazo (CA 2). <c>LastNet</c> só com
/// <c>finance.view</c>.
/// </summary>
public sealed record PartnerHealthAccount(
    Guid BankAccountId, string Name, DateOnly? LastBatchDate, string? LastBatchStatus, decimal? LastNet, int BusinessDaysWithoutBatch, IReadOnlyList<DateOnly> MissingDates,
    int Unreconciled);

/// <summary>Competência aberta e o último fechamento (CA 1). <c>LastResult</c> só com <c>finance.view</c>.</summary>
public sealed record PartnerHealthClosing(
    string? OpenCompetence, bool OpenCompetenceLate, Guid? LastClosingId, string? LastCompetence, string? LastStatus, DateTimeOffset? LastReceivedAt, decimal? LastResult,
    int RefusedLast30Days, DateTimeOffset? LastRefusalAt);

/// <summary>Avisos do ERP ao aplicativo (CA 1): se recebe, quantos parados e desde quando falha.</summary>
public sealed record PartnerHealthWebhooks(bool Subscribed, int Failed, DateTimeOffset? FailingSince, DateTimeOffset? LastSuccessAt);

/// <summary>Conferência do plano §5.3 (CA 5): "Confere" ou a diferença em valor (<c>Difference</c> só com <c>finance.view</c>).</summary>
public sealed record PartnerHealthCheck(string Code, string Label, PartnerHealthCheckState State, string Message, decimal? Difference);

/// <summary>Recusa da API (CA 4): data, rota (o modelo, sem valores), situação HTTP, <c>code</c> e mensagem. Sem corpo e sem dado pessoal.</summary>
public sealed record PartnerHealthRefusal(DateTimeOffset At, string Method, string Route, int Status, string Code, string Message);

/// <summary>
/// Aba "Saúde" do aplicativo parceiro (<c>GET /connected-apps/partners/{clientId}/health</c>, INT-15). A conexão (situação e validade) vem da página do aplicativo
/// (INT-06b); aqui fica o que é do Financeiro e das recusas. <c>HasActivity</c> falso = "Ainda não recebemos nada deste aplicativo." (CA 6).
/// </summary>
public sealed record PartnerHealthView(
    bool HasActivity,
    bool CanSeeValues,
    bool CanEditSettings,
    int MissingBatchBusinessDays,
    IReadOnlyList<PartnerHealthItem> Items,
    IReadOnlyList<PartnerHealthAccount> Accounts,
    int ReceivablesRefusedLast7Days,
    PartnerHealthClosing Closing,
    PartnerHealthWebhooks Webhooks,
    int PendingKeys,
    IReadOnlyList<PartnerHealthCheck> Checks,
    IReadOnlyList<PartnerHealthRefusal> Refusals);

/// <summary>Prazo do lote (CA 2), de 1 a 10 dias úteis.</summary>
public sealed record PartnerHealthSettingsInput(int MissingBatchBusinessDays);
