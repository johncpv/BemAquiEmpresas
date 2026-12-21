using System.Text.Json;
using BemAqui.Pos.Domain;

namespace BemAqui.Pos.Application;

/// <summary>
/// CX-02: a subida do fechamento do caixa (eventos <c>CashCountStarted</c> e <c>CashCounted</c> em <c>pos.cash</c>). Herda as conferências da
/// OFF-02 (caixa e época do principal, operador na sessão por PIN com <c>pos.create</c> no instante, ordem e janela de horário) e acrescenta: quem
/// fecha é o operador da sessão ou um supervisor (<c>sales.approve</c> no instante); uma contagem por fechamento; e nenhum esperado vem do
/// aparelho (o servidor calcula a quebra).
/// </summary>
public sealed partial class PosEventIngestion
{
    public const string CountStartedType = "CashCountStarted";
    public const string CountedType = "CashCounted";

    /// <summary>PDV-18: o supervisor encerra o turno de outro operador (ou de um aparelho anterior do caixa), com a contagem dele.</summary>
    public const string EndedBySupervisorType = "CashSessionEndedBySupervisor";
    public const string EndNotReleasableMessage = "Encerramento de turno não é liberado por aqui: use \"Encerrar turno\" em Loja → Caixas.";

    /// <summary>Fechamento da CX-01, sem contagem: vai para a quarentena (o caixa fecha só pelo "Fechar caixa").</summary>
    public const string LegacyClosedType = "CashSessionClosed";
    public const string LegacyClosedMessage = "Fechamento sem contagem recusado: use \"Fechar caixa\" (contagem).";

    private async Task<Projection> ProjectCountAsync(SyncContext context, JsonElement root, string type, CashSession session, Guid operatorId, DateTimeOffset at,
        Projection projection, CancellationToken ct)
    {
        if (!context.Trusted && operatorId != session.OperatorId && !await context.HadPermissionAsync(operators, operatorId, "sales.approve", at, ct))
        {
            return Hold(projection, SyncDivergenceKind.Validation, "Quem fechou não é o operador da sessão nem supervisor.");
        }

        if (type == CountStartedType)
        {
            var started = await closing.StartCountAsync(session.Id, at, ct);
            return started.IsSuccess ? projection : throw CashFailure(started.Error!);
        }

        if (PosSaleReplay.GuidOf(root, "countId") is not { } countId || PosSaleReplay.GuidOf(root, "depositMovementId") is not { } depositMovementId
            || PosSaleReplay.LongOf(root, "keptCents") is not { } kept || PosSaleReplay.LongOf(root, "salesCount") is not { } salesCount
            || !root.TryGetProperty("lines", out var linesElement) || linesElement.ValueKind != JsonValueKind.Array)
        {
            return Hold(projection, SyncDivergenceKind.Validation, "Contagem sem id, fundo que fica, recolhimento, número de vendas ou linhas.");
        }

        if (CountLines(linesElement, out var lines) is { } badLine)
        {
            return Hold(projection, SyncDivergenceKind.Validation, badLine);
        }

        var input = new CashCountInput(session.Id, countId, operatorId, at, kept, depositMovementId, (int)Math.Clamp(salesCount, -1, int.MaxValue), lines, Offline: OfflineFlag(root));
        var result = await closing.CountAsync(input, ct);
        if (result.IsFailure)
        {
            // Contagem repetida (recontar é do supervisor) e dados inválidos ficam na quarentena, com o motivo; nunca são descartados.
            throw result.Error!.Code == "cash_count_repeated"
                ? new ProjectionFailedException(SyncDivergenceKind.CashSession, result.Error.Message)
                : CashFailure(result.Error);
        }

        return projection;
    }

    /// <summary>As linhas da contagem do evento (o contado por forma e, no dinheiro, as peças). Devolve o problema, ou null.</summary>
    private static string? CountLines(JsonElement linesElement, out List<CashCountLineInput> lines)
    {
        lines = [];
        foreach (var line in linesElement.EnumerateArray())
        {
            if (PosSaleReplay.LongOf(line, "countedCents") is not { } counted)
            {
                return "Linha da contagem sem o valor contado.";
            }

            List<CashDenominationInput>? pieces = null;
            if (line.TryGetProperty("denominations", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                pieces = [];
                foreach (var piece in list.EnumerateArray())
                {
                    if (PosSaleReplay.LongOf(piece, "cents") is not { } cents || PosSaleReplay.LongOf(piece, "quantity") is not { } quantity || quantity is < 0 or > int.MaxValue)
                    {
                        return "Contagem por cédula e moeda inválida.";
                    }

                    pieces.Add(new CashDenominationInput(cents, (int)quantity));
                }
            }

            lines.Add(new CashCountLineInput(PosSaleReplay.GuidOf(line, "methodId"), counted, pieces));
        }

        return null;
    }

    /// <summary>
    /// PDV-18 (ADR 0065): o supervisor encerra, neste aparelho, o turno aberto por outro operador ou por um aparelho anterior do caixa (evento
    /// <c>CashSessionEndedBySupervisor</c>). Quem pede é o operador com sessão por PIN neste caixa (conferido antes, como todo evento do caixa); quem
    /// autoriza é o supervisor, pela aprovação por PIN conferida no servidor (<c>pos.supervisor_approvals</c>, ação <c>CloseShift</c>): presa a esta
    /// sessão, a este caixa e aparelho e a estas duas pessoas, dentro do prazo, com rede e para um único evento. A contagem é do supervisor e a quebra
    /// é calculada aqui. Sem a aprovação que confere, o evento fica na quarentena e o turno continua aberto.
    /// </summary>
    private async Task<Projection> ProjectEndAsync(SyncContext context, Guid eventId, JsonElement root, CashSession session, Guid operatorId, DateTimeOffset at,
        Projection projection, CancellationToken ct)
    {
        var supervisorId = PosSaleReplay.GuidOf(root, "authorizedBy");
        var approvalId = PosSaleReplay.GuidOf(root, "approvalId");
        var reason = PosSaleReplay.StringOf(root, "reason")?.Trim();
        if (supervisorId is null || approvalId is null || string.IsNullOrWhiteSpace(reason))
        {
            return Hold(projection, SyncDivergenceKind.Validation, "Encerramento de turno sem o supervisor, a aprovação ou o motivo.");
        }

        if (PosSaleReplay.GuidOf(root, "countId") is not { } countId || PosSaleReplay.GuidOf(root, "depositMovementId") is not { } depositMovementId
            || PosSaleReplay.LongOf(root, "keptCents") is not { } kept || !root.TryGetProperty("lines", out var linesElement) || linesElement.ValueKind != JsonValueKind.Array)
        {
            return Hold(projection, SyncDivergenceKind.Validation, "Encerramento de turno sem a contagem (id, fundo que fica, recolhimento ou linhas).");
        }

        if (CountLines(linesElement, out var lines) is { } badLine)
        {
            return Hold(projection, SyncDivergenceKind.Validation, badLine);
        }

        // O encerramento não se libera da quarentena: sem a aprovação conferida, o caminho é o "Encerrar turno" da retaguarda (com o nome de quem encerra).
        if (context.Trusted)
        {
            return Hold(projection, SyncDivergenceKind.Validation, EndNotReleasableMessage);
        }

        var approvals = new List<SupervisorApproval>();
        var countedCents = lines.Sum(l => l.CountedCents);
        {
            var problems = new List<string>();
            if (supervisorId == operatorId)
            {
                problems.Add("Outra pessoa precisa aprovar.");
            }

            // Quem abriu o turno não pede o encerramento dele: fecha pelo "Fechar caixa", com a própria contagem.
            if (operatorId == session.OperatorId || supervisorId == session.OperatorId)
            {
                problems.Add(CashClosingService.OwnEndMessage);
            }

            await CheckApprovalsAsync(context, eventId, session.Id,
                [new ReplayApproval(approvalId.Value, SupervisorAction.CloseShift, operatorId, supervisorId, null, at, BeforeCents: countedCents, AfterCents: kept)], problems, approvals, ct);
            // Só com rede: o servidor também confere o prazo pelo relógio dele (o horário do evento é do aparelho).
            if (approvals.Any(a => clock.GetUtcNow() > a.ApprovedAt + SupervisorApproval.MaxUseDelay + ClockTolerance))
            {
                problems.Add("A aprovação do supervisor venceu antes de o encerramento chegar ao servidor.");
            }

            // Sem rede não se encerra o turno de outro operador (a aprovação sem rede não vale para esta ação).
            if (approvals.Any(a => !a.Online))
            {
                problems.Add("O encerramento do turno de outro operador só é aprovado com internet.");
            }

            if (problems.Count > 0)
            {
                return Hold(projection, SyncDivergenceKind.Validation, "Encerramento de turno recusado na conferência: " + string.Join(" ", problems.Distinct()));
            }
        }

        // O motivo que vale é o que o supervisor aprovou (o do evento só serve na liberação da quarentena, sem a aprovação).
        var ended = await closing.EndBySupervisorAsync(new CashSessionEndInput(session.Id, supervisorId.Value, approvals.FirstOrDefault()?.Reason ?? reason, at,
            new CashSessionEndCount(countId, depositMovementId, kept, lines)), ct);
        if (ended.IsFailure)
        {
            throw CashFailure(ended.Error!);
        }

        var now = clock.GetUtcNow();
        foreach (var approval in approvals)
        {
            approval.Use(eventId, now);
        }

        return projection;
    }

    /// <summary>
    /// M1 da OFF-02 com a CX-02: a venda tem de estar na janela da sessão (da abertura ao "Fechar caixa", ou a agora, com a folga do relógio). Fora
    /// dela entra com a divergência "Sessão de caixa" e não soma no dinheiro da sessão. A venda concluída antes do "Fechar caixa" (sessão em contagem
    /// ou contada, inclusive saindo da quarentena) soma: o fechamento espera por ela.
    /// </summary>
    public static bool OutsideSession(CashSession session, DateTimeOffset completedAt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        var end = (session.CountStartedAt ?? session.ClosedAt ?? now) + ClockTolerance;
        return session.Status is not (CashSessionStatus.Open or CashSessionStatus.Counting or CashSessionStatus.Counted)
            || completedAt < session.OpenedAt - ClockTolerance || completedAt > end;
    }

    /// <summary>A venda é de depois do "Fechar caixa", ou a sessão já foi fechada: não entra (CX-02, "nada é lançado depois do fechamento").</summary>
    public static string? AfterCountStarted(CashSession session, DateTimeOffset completedAt) => session.Status switch
    {
        CashSessionStatus.Closed or CashSessionStatus.PendingReview => "Venda de uma sessão de caixa já fechada: reabra o caixa antes de liberar.",
        CashSessionStatus.Counting or CashSessionStatus.Counted when session.CountStartedAt is { } started && completedAt > started
            => "Venda concluída depois do \"Fechar caixa\" da sessão.",
        _ => null,
    };
}
