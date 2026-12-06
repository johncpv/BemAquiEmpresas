using BemAqui.BuildingBlocks.Integration;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application;

/// <summary>Contrato do fechamento que não está mais ativo no aceite (decisão da INT-09b): o <c>externalId</c> do aplicativo, o número do ERP e a situação.</summary>
public sealed record PartnerClosingInactiveContract(string ContractExternalId, string Number, string Status);

/// <summary>
/// Regras do aceite do fechamento de competência (INT-09b), puras: testadas por unidade. Os lançamentos saem das linhas guardadas na chegada (conta e centro de custo do
/// mapa naquele momento), somados por contrato, tipo, conta, centro e competência corrigida, na competência do fechamento.
/// </summary>
public static class PartnerClosingAcceptanceRules
{
    public const string ConcurrencyCode = "concurrency_conflict";
    public const string InactiveContractsCode = "closing_contracts_inactive";
    public const string OpeningMissingCode = "advances_opening_missing";
    public const string OpeningLockedCode = "advances_opening_locked";
    public const string OpeningPendingCode = "advances_opening_pending";
    public const int MaxReasonLength = 500;

    /// <summary>Efeito da linha no resultado: receita e ajuste com o sinal enviado; dedução de imposto, custo de repasse e taxa diminuem o resultado.</summary>
    public static decimal Effect(string type, decimal amount) => type switch
    {
        PartnerClosingRules.Revenue or PartnerClosingRules.Adjustment => amount,
        _ => -amount,
    };

    /// <summary>
    /// Lançamentos do aceite (CA 1, 1b, 5, 6 e 7): as linhas somadas por contrato, tipo, conta, centro de custo e competência corrigida (zeros não entram), mais o consumo do
    /// adiantamento de cada contrato (negativo: o passivo diminui; a receita do consumo já está na linha <c>receita</c>, não entra de novo). O centro do consumo é o das
    /// recargas do contrato (<paramref name="advanceCenters"/>), para o filtro por centro de custo do DRE fechar.
    /// </summary>
    public static List<PartnerClosingEntry> Entries(
        PartnerPeriodClosing closing, IEnumerable<PartnerPeriodClosingLine> lines, IEnumerable<PartnerPeriodClosingContract> contracts,
        IReadOnlyDictionary<Guid, Guid?> advanceCenters, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(closing);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(advanceCenters);
        var rows = contracts.ToDictionary(c => c.ContractId);
        var entries = lines
            .GroupBy(l => (l.ContractId, l.ContractExternalId, l.LineType, l.AccountId, l.CostCenterId, l.AdjustsCompetence))
            .Select(g => (g.Key, Amount: g.Sum(l => Effect(l.LineType, l.Amount)), Count: g.Count()))
            .Where(x => x.Amount != 0)
            .OrderBy(x => x.Key.ContractExternalId, StringComparer.Ordinal).ThenBy(x => x.Key.LineType, StringComparer.Ordinal)
            .Select(x => new PartnerClosingEntry
            {
                ClosingId = closing.Id, AppId = closing.AppId, Competence = closing.Competence, Kind = PartnerClosingEntryKind.Result, ContractId = x.Key.ContractId,
                ContractExternalId = x.Key.ContractExternalId, ContractNumber = rows.TryGetValue(x.Key.ContractId, out var row) ? row.ContractNumber : string.Empty,
                ProjectId = row?.ProjectId, LineType = x.Key.LineType, AccountId = x.Key.AccountId, CostCenterId = x.Key.CostCenterId, Amount = x.Amount,
                AdjustsCompetence = x.Key.AdjustsCompetence, LineCount = x.Count, CreatedAt = now,
            }).ToList();

        foreach (var row in rows.Values.Where(r => r.AdvancesConsumed is > 0).OrderBy(r => r.ContractExternalId, StringComparer.Ordinal))
        {
            entries.Add(new PartnerClosingEntry
            {
                ClosingId = closing.Id, AppId = closing.AppId, Competence = closing.Competence, Kind = PartnerClosingEntryKind.AdvanceConsumption, ContractId = row.ContractId,
                ContractExternalId = row.ContractExternalId, ContractNumber = row.ContractNumber, ProjectId = row.ProjectId, Amount = -row.AdvancesConsumed!.Value,
                CostCenterId = advanceCenters.GetValueOrDefault(row.ContractId), CreatedAt = now,
            });
        }

        return entries;
    }

    /// <summary>
    /// Contratos do fechamento que não estão mais ativos no aceite (decisão da INT-09b, pendente de confirmação do PO): cancelado no ERP, concluído **antes** da
    /// competência, ou que deixou de existir para o aplicativo. A regra é a mesma da entrada (<see cref="PartnerClosingRules.ContractProblem"/>): concluído durante ou
    /// depois da competência continua valendo para ela (o último mês da relação fecha). O aceite deles exige a confirmação explícita de quem aceita; sem ela, nada entra.
    /// </summary>
    public static List<PartnerClosingInactiveContract> InactiveContracts(
        IEnumerable<PartnerPeriodClosingContract> contracts, IReadOnlyDictionary<string, PartnerContractRef> links, DateOnly competence)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(links);
        return contracts
            .Select(c => (Row: c, Link: links.GetValueOrDefault(c.ContractExternalId)))
            .Where(x => x.Link is null || x.Link.ContractId != x.Row.ContractId || PartnerClosingRules.ContractProblem(x.Link, competence) is not null)
            .Select(x => new PartnerClosingInactiveContract(x.Row.ContractExternalId, x.Row.ContractNumber, x.Link is null || x.Link.ContractId != x.Row.ContractId
                ? "removed"
                : x.Link.Status == ContractState.Cancelled ? "cancelled" : "completed"))
            .OrderBy(x => x.ContractExternalId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Aceite automático (CA 3): só com o parâmetro ligado, com todos os contratos ativos e com **conferência efetiva** (revisão de segurança M1): o caixa precisa ter
    /// sido enviado e conferido com os lotes do mês, os adiantamentos (quando vierem) conferidos com os lotes, nenhum aviso e nenhuma linha de ajuste (ajuste mexe em
    /// competência já fechada: uma pessoa olha). Omitir a conferência nunca leva ao aceite sozinho; qualquer divergência deixa o fechamento para uma pessoa.
    /// </summary>
    public static bool CanAutoAccept(bool enabled, PartnerPeriodClosing closing, int inactiveContracts, bool hasAdjustments)
    {
        ArgumentNullException.ThrowIfNull(closing);
        var cashChecked = closing.CashReceived is not null && closing.BatchReceived is not null;
        var advancesChecked = closing.AdvancesOpening is null || closing.AdvancesLedgerChecked;
        return enabled && inactiveContracts == 0 && !hasAdjustments && closing.Adjustments == 0 && cashChecked && advancesChecked
            && closing.Status == PartnerClosingStatus.AwaitingAcceptance && PartnerClosingService.Warnings(closing).Count == 0;
    }

    /// <summary>Motivo da recusa por pessoa (CA 2): obrigatório, até 500 caracteres e sem dado pessoal (ele vai no aviso ao aplicativo).</summary>
    public static Error? ValidateReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Invalid("reason", "Informe o motivo da recusa. Ele vai para o aplicativo corrigir e mandar outro fechamento.");
        }

        if (reason.Trim().Length > MaxReasonLength)
        {
            return Invalid("reason", $"O motivo tem até {MaxReasonLength} caracteres.");
        }

        return PartnerFreeText.Validate(reason, "reason");
    }

    /// <summary>
    /// Saldo inicial de adiantamentos de um contrato no fechamento (decisão do PO na INT-09b, falha fechada). Na primeira vez que o contrato traz saldo (nenhum fechamento
    /// aceito dele com adiantamentos antes), o saldo inicial informado precisa ser o que o ERP conhece: o saldo de abertura registrado (anterior à integração) mais as
    /// recargas dos lotes antes do mês. Diferente e sem saldo de abertura registrado: <c>advances_opening_missing</c> (informe o saldo de abertura); com ele:
    /// <c>advances_mismatch</c>. Nas competências seguintes vale a conferência do saldo final com os lotes (INT-09a CA 5b).
    /// </summary>
    public static PartnerClosingReason? OpeningProblem(decimal informed, decimal? registeredOpening, decimal topupsBefore, bool hasAcceptedBefore)
    {
        if (hasAcceptedBefore)
        {
            return null;
        }

        var known = (registeredOpening ?? 0m) + topupsBefore;
        if (informed == known)
        {
            return null;
        }

        return registeredOpening is null
            ? new PartnerClosingReason(OpeningMissingCode,
                "O saldo inicial de adiantamentos do contrato é anterior à integração e o ERP não o conhece. Peça ao Financeiro para informar o saldo de abertura e mande de novo.",
                "opening", informed, known)
            : new PartnerClosingReason(PartnerClosingRules.AdvancesMismatchCode,
                "O saldo inicial de adiantamentos do contrato não bate com o saldo de abertura informado no ERP mais as recargas dos lotes.", "opening", informed, known);
    }

    public static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);
}
