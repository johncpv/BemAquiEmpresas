using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Proposta de reajuste na tela (REC-01d): o cálculo à vista (índice, janela, percentual, valor antes e depois), a vigência se confirmar hoje e até quando
/// confirmar para não empurrar para o mês seguinte (CA 8), e o aviso ao cliente. <c>TypedThreshold</c>: acima dele, a tela pede "CONFIRMAR" (CA 4).
/// </summary>
public sealed record SubscriptionAdjustmentView(
    Guid Id, Guid SubscriptionId, Guid ContractId, string PlanName, DateOnly Anniversary, AdjustmentIndex Index, DateOnly? IndexFrom, DateOnly? IndexTo, decimal? ComputedPct,
    decimal? AppliedPct, decimal OldAmount, decimal? ProposedAmount, decimal? NewAmount, DateOnly? EffectiveCompetence, DateOnly? EffectiveIfConfirmedToday, DateOnly? ConfirmBy,
    AdjustmentStatus Status, string? Reason, decimal TypedThreshold, bool NoDeflation, DateTimeOffset? DecidedAt, string? DecidedByName, DateTimeOffset? NotifiedAt,
    string? NoticeError, string Summary, DateTimeOffset CreatedAt, uint Version);

/// <summary>
/// Confirmar (CA 4 e 6): o percentual (editável), o motivo quando difere do índice, "CONFIRMAR" acima do teto e a versão da proposta.
/// <c>ExpectedEffectiveCompetence</c>: a vigência que a tela mostrou ("a partir de"); se mudou até a confirmação, 409 e o usuário confirma de novo.
/// </summary>
public sealed record ConfirmAdjustmentInput(decimal? AppliedPct, string? Reason, string? Confirmation, uint Version, DateOnly? ExpectedEffectiveCompetence = null);

/// <summary>"Dispensar este ano" (CA 6): motivo obrigatório e a versão.</summary>
public sealed record DismissAdjustmentInput(string? Reason, uint Version);

/// <summary>Resultado de uma ação, com a mensagem do próximo passo ("Aviso enviado ao cliente").</summary>
public sealed record AdjustmentActionResult(SubscriptionAdjustmentView Adjustment, string Message);
