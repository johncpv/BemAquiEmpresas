using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application;

/// <summary>
/// Linha do fechamento (plano §4.3): contrato, tipo (<c>receita</c>, <c>deducao_imposto</c>, <c>custo_repasse</c>, <c>taxa</c>, <c>ajuste</c>), valor com 2 casas, categoria
/// opcional (chave do mapa de contas), <c>memo</c> sem dado pessoal e, só em <c>ajuste</c>, a competência corrigida (<c>AAAA-MM</c>).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerClosingLineBody(string? ContractExternalId, string? Type, decimal? Amount, string? Category = null, string? Memo = null, string? AdjustsCompetence = null);

/// <summary>Saldo de adiantamentos (carteira pré-paga) de um contrato: inicial, recargas, consumo e final.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerContractAdvancesBody(string? ContractExternalId, decimal? Opening, decimal? Topups, decimal? Consumed, decimal? Closing);

/// <summary>Saldo de adiantamentos no total (CA 5b), com a quebra por contrato.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerAdvancesBody(decimal? Opening, decimal? Topups, decimal? Consumed, decimal? Closing, List<PartnerContractAdvancesBody>? ByContract = null);

/// <summary>Totais de conferência: soma por tipo (chave = tipo da linha), número de contratos, número de linhas e resultado; adiantamentos opcionais.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerClosingTotalsBody(Dictionary<string, decimal>? ByType, int? Contracts, int? Lines, decimal? Result, PartnerAdvancesBody? CustomerAdvances = null);

/// <summary><c>cashCheck</c> (CA 6): recebido, repassado e taxas do mês no caixa do aplicativo, para comparar com os lotes.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerCashCheckBody(decimal? Received, decimal? PassedThrough, decimal? Fees);

/// <summary>
/// Fechamento de competência enviado pelo aplicativo (<c>POST /integration/period-closings</c>, INT-09a). Um <c>externalId</c> por tentativa; a competência é o mês
/// calendário (<c>AAAA-MM</c>), já encerrado.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerClosingBody(string? ExternalId, string? Competence, List<PartnerClosingLineBody>? Lines, PartnerClosingTotalsBody? Totals, PartnerCashCheckBody? CashCheck = null);

/// <summary>Um motivo da recusa (CA 2): código estável, mensagem e, quando cabe, o campo, o valor informado e o calculado, e as chaves sem mapa.</summary>
public sealed record PartnerClosingReason(
    string Code, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Informed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Computed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MissingMapKey>? Keys = null);

/// <summary>Motivos de um contrato; <c>ContractExternalId</c> nulo reúne os motivos gerais (totais, mapa de contas).</summary>
public sealed record PartnerClosingContractReasons(string? ContractExternalId, IReadOnlyList<PartnerClosingReason> Reasons);

/// <summary>Somas do fechamento por tipo; o resultado é receita − deduções − repasses − taxas + ajustes.</summary>
public sealed record PartnerClosingSums(decimal Revenue, decimal TaxDeductions, decimal PassThroughCosts, decimal Fees, decimal Adjustments)
{
    public decimal Result => Revenue - TaxDeductions - PassThroughCosts - Fees + Adjustments;

    public decimal OfType(string type) => type switch
    {
        PartnerClosingRules.Revenue => Revenue,
        PartnerClosingRules.TaxDeduction => TaxDeductions,
        PartnerClosingRules.PassThroughCost => PassThroughCosts,
        PartnerClosingRules.Fee => Fees,
        _ => Adjustments,
    };
}

/// <summary>
/// Regras de entrada e conferências do fechamento de competência (INT-09a, plano §4.3 e §5.3), puras: testadas por unidade. O que é formato responde 422
/// <c>validation</c> (ou <c>personal_data_not_allowed</c>) na hora; o que é conferência de negócio vira um motivo da recusa <c>closing_rejected</c>.
/// </summary>
public static partial class PartnerClosingRules
{
    public const string Revenue = "receita";
    public const string TaxDeduction = "deducao_imposto";
    public const string PassThroughCost = "custo_repasse";
    public const string Fee = "taxa";
    public const string Adjustment = "ajuste";

    public const string ClosingRejectedCode = "closing_rejected";
    public const string PreviousPeriodOpenCode = "previous_period_open";
    public const string PeriodClosedCode = "period_closed";
    public const string ClosingPendingCode = "closing_pending";
    public const string TotalsMismatchCode = "totals_mismatch";
    public const string AdvancesMismatchCode = "advances_mismatch";
    public const string ContractNotFoundCode = "contract_not_found";
    public const string ContractNotActiveCode = "contract_not_active";
    public const string PersonalDataCode = "personal_data_not_allowed";
    public const string ExternalIdConflictCode = "external_id_conflict";

    /// <summary>Até 2.000 linhas por fechamento (plano §4.2).</summary>
    public const int MaxLines = 2_000;
    public const int MaxMemoLength = 80;
    public const int MaxCategoryLength = 40;

    /// <summary>Teto de cada valor, em módulo (cabe com folga em <c>decimal(18,2)</c>).</summary>
    public const decimal MaxAmount = 1_000_000_000_000m;

    public static IReadOnlyList<string> Types { get; } = PartnerLineTypes.ByPath[PartnerMapPath.Closing];

    private static readonly JsonSerializerOptions HashJson = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex CategoryPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}$")]
    private static partial Regex CompetencePattern();

    [GeneratedRegex(@"[^\s@]+@[^\s@]+\.[^\s@]+")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\d[\d\s.()/+-]{6,}\d")]
    private static partial Regex DigitRunPattern();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}")]
    private static partial Regex RandomKeyPattern();

    /// <summary><c>AAAA-MM</c> → primeiro dia do mês; false fora do formato.</summary>
    public static bool TryParseCompetence(string? text, out DateOnly month)
    {
        month = default;
        if (text is null || !CompetencePattern().IsMatch(text))
        {
            return false;
        }

        var year = int.Parse(text.AsSpan(0, 4), CultureInfo.InvariantCulture);
        var number = int.Parse(text.AsSpan(5, 2), CultureInfo.InvariantCulture);
        if (year < 2000 || number is < 1 or > 12)
        {
            return false;
        }

        month = new DateOnly(year, number, 1);
        return true;
    }

    /// <summary><c>AAAA-MM</c> → primeiro dia do mês; null fora do formato.</summary>
    public static DateOnly? ParseCompetence(string? text) => TryParseCompetence(text, out var month) ? month : null;

    public static string FormatCompetence(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Competência para a mensagem: <c>11/2026</c>.</summary>
    public static string Label(DateOnly month) => month.ToString("MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// Texto livre com cara de dado pessoal (plano §4.2 e §7): e-mail, sequência de 8 dígitos ou mais (CPF, CNPJ, telefone, conta) e chave Pix aleatória. Conservador
    /// de propósito: o <c>memo</c> do fechamento é um rótulo curto, sem número de pessoa.
    /// </summary>
    public static bool ContainsPersonalData(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (EmailPattern().IsMatch(text) || RandomKeyPattern().IsMatch(text))
        {
            return true;
        }

        return DigitRunPattern().Matches(text).Any(m => m.Value.Count(char.IsAsciiDigit) >= 8);
    }

    /// <summary>Regras de formato (null se serve; senão o 422 com o campo). <paramref name="today"/> é a data de negócio (America/Sao_Paulo).</summary>
    public static Error? Validate(PartnerClosingBody? body, DateOnly today)
    {
        if (body is null)
        {
            return Invalid("body", "Envie o fechamento.");
        }

        if (PartnerCodes.Validate(body.ExternalId, "externalId", PartnerPeriodClosing.MaxExternalIdLength) is { } badId)
        {
            return badId;
        }

        if (!TryParseCompetence(body.Competence, out var competence))
        {
            return Invalid("competence", "Informe a competência no formato AAAA-MM.");
        }

        if (competence >= new DateOnly(today.Year, today.Month, 1))
        {
            return Invalid("competence", "A competência precisa estar encerrada: envie um mês anterior ao atual.");
        }

        if (body.Lines is null || body.Lines.Count > MaxLines)
        {
            return Invalid("lines", $"Envie as linhas do fechamento, até {MaxLines}.");
        }

        for (var i = 0; i < body.Lines.Count; i++)
        {
            if (ValidateLine(body.Lines[i], $"lines[{i}]", competence) is { } bad)
            {
                return bad;
            }
        }

        return ValidateTotals(body.Totals) ?? ValidateCash(body.CashCheck);
    }

    private static Error? ValidateLine(PartnerClosingLineBody? line, string at, DateOnly competence)
    {
        if (line is null)
        {
            return Invalid(at, "Linha vazia.");
        }

        if (PartnerCodes.Validate(line.ContractExternalId, at + ".contractExternalId") is { } badContract)
        {
            return badContract;
        }

        if (line.Type is null || !Types.Contains(line.Type))
        {
            return Invalid(at + ".type", "O tipo da linha é receita, deducao_imposto, custo_repasse, taxa ou ajuste.");
        }

        if (line.Amount is not { } amount || !IsMoney(amount))
        {
            return Invalid(at + ".amount", "Informe o valor com até 2 casas.");
        }

        var adjustment = line.Type == Adjustment;
        if (adjustment ? amount == 0 : amount <= 0)
        {
            return Invalid(at + ".amount", adjustment ? "O ajuste não pode ser zero." : "O valor é positivo: o tipo da linha dá o sinal. Só 'ajuste' aceita valor negativo.");
        }

        if (!string.IsNullOrEmpty(line.Category) && !CategoryPattern().IsMatch(line.Category))
        {
            return Invalid(at + ".category", $"A categoria tem até {MaxCategoryLength} caracteres: minúsculas, números e _.");
        }

        if (line.Memo is { } memo)
        {
            if (memo.Length > MaxMemoLength)
            {
                return Invalid(at + ".memo", $"O memo tem até {MaxMemoLength} caracteres.");
            }

            if (ContainsPersonalData(memo))
            {
                return Error.Validation(PersonalDataCode, "O memo não pode ter dado pessoal (CPF, CNPJ, telefone, e-mail ou chave Pix).",
                    new Dictionary<string, string[]> { [at + ".memo"] = ["Sem dado pessoal: CPF, CNPJ, telefone, e-mail ou chave Pix."] });
            }
        }

        if (!adjustment)
        {
            return line.AdjustsCompetence is null ? null : Invalid(at + ".adjustsCompetence", "Só a linha 'ajuste' informa a competência corrigida.");
        }

        if (!TryParseCompetence(line.AdjustsCompetence, out var adjusts) || adjusts >= competence)
        {
            return Invalid(at + ".adjustsCompetence", "Informe a competência corrigida (AAAA-MM), anterior à do fechamento.");
        }

        return null;
    }

    private static Error? ValidateTotals(PartnerClosingTotalsBody? totals)
    {
        if (totals is null)
        {
            return Invalid("totals", "Envie os totais de conferência.");
        }

        if (totals.ByType is null)
        {
            return Invalid("totals.byType", "Envie a soma por tipo de linha.");
        }

        foreach (var (type, value) in totals.ByType)
        {
            if (!Types.Contains(type))
            {
                return Invalid("totals.byType", "Tipo desconhecido nos totais. Use receita, deducao_imposto, custo_repasse, taxa e ajuste.");
            }

            if (!IsMoney(value) || (type != Adjustment && value < 0))
            {
                return Invalid("totals.byType." + type, "Informe a soma com até 2 casas, sem sinal (só o ajuste aceita negativo).");
            }
        }

        if (totals.Contracts is not (>= 0 and <= MaxLines) || totals.Lines is not (>= 0 and <= MaxLines))
        {
            return Invalid("totals", "Informe o número de contratos e de linhas.");
        }

        if (totals.Result is not { } result || !IsMoney(result))
        {
            return Invalid("totals.result", "Informe o resultado com até 2 casas.");
        }

        return ValidateAdvances(totals.CustomerAdvances);
    }

    private static Error? ValidateAdvances(PartnerAdvancesBody? advances)
    {
        if (advances is null)
        {
            return null;
        }

        if (!Balance(advances.Opening, advances.Topups, advances.Consumed, advances.Closing))
        {
            return Invalid("totals.customerAdvances", "Informe saldo inicial, recargas, consumo e saldo final, com até 2 casas, sem sinal.");
        }

        if (advances.ByContract is null)
        {
            return null;
        }

        if (advances.ByContract.Count > MaxLines)
        {
            return Invalid("totals.customerAdvances.byContract", $"Até {MaxLines} contratos.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < advances.ByContract.Count; i++)
        {
            var item = advances.ByContract[i];
            var at = $"totals.customerAdvances.byContract[{i}]";
            if (item is null || PartnerCodes.Validate(item.ContractExternalId, at + ".contractExternalId") is not null)
            {
                return PartnerCodes.Validate(item?.ContractExternalId, at + ".contractExternalId") ?? Invalid(at, "Contrato vazio.");
            }

            if (!seen.Add(item.ContractExternalId!))
            {
                return Invalid(at + ".contractExternalId", "Contrato repetido nos adiantamentos.");
            }

            if (!Balance(item.Opening, item.Topups, item.Consumed, item.Closing))
            {
                return Invalid(at, "Informe saldo inicial, recargas, consumo e saldo final, com até 2 casas, sem sinal.");
            }
        }

        return null;
    }

    private static Error? ValidateCash(PartnerCashCheckBody? cash) =>
        cash is null || (Positive(cash.Received) && Positive(cash.PassedThrough) && Positive(cash.Fees))
            ? null
            : Invalid("cashCheck", "Informe recebido, repassado e taxas do mês, com até 2 casas, sem sinal.");

    private static bool Balance(decimal? opening, decimal? topups, decimal? consumed, decimal? closing) =>
        Positive(opening) && Positive(topups) && Positive(consumed) && Positive(closing);

    private static bool Positive(decimal? value) => value is { } v && v >= 0 && IsMoney(v);

    private static bool IsMoney(decimal value) => decimal.Round(value, 2) == value && Math.Abs(value) <= MaxAmount;

    /// <summary>Somas por tipo das linhas.</summary>
    public static PartnerClosingSums Sum(IEnumerable<(string Type, decimal Amount)> lines)
    {
        decimal revenue = 0, deductions = 0, costs = 0, fees = 0, adjustments = 0;
        foreach (var (type, amount) in lines)
        {
            switch (type)
            {
                case Revenue: revenue += amount; break;
                case TaxDeduction: deductions += amount; break;
                case PassThroughCost: costs += amount; break;
                case Fee: fees += amount; break;
                default: adjustments += amount; break;
            }
        }

        return new PartnerClosingSums(revenue, deductions, costs, fees, adjustments);
    }

    /// <summary>
    /// Conferência dos totais (plano §5.3): soma por tipo, número de linhas, número de contratos e resultado. Cada diferença vira um motivo <c>totals_mismatch</c> com o
    /// informado e o calculado.
    /// </summary>
    public static List<PartnerClosingReason> CheckTotals(PartnerClosingBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var lines = body.Lines ?? [];
        var totals = body.Totals!;
        var sums = Sum(lines.Select(l => (l.Type!, l.Amount!.Value)));
        var reasons = new List<PartnerClosingReason>();
        foreach (var type in Types)
        {
            var informed = totals.ByType!.TryGetValue(type, out var value) ? value : 0m;
            if (informed != sums.OfType(type))
            {
                reasons.Add(new PartnerClosingReason(TotalsMismatchCode, $"A soma das linhas '{type}' não bate com o total informado.", "totals.byType." + type, informed, sums.OfType(type)));
            }
        }

        if (totals.Lines != lines.Count)
        {
            reasons.Add(new PartnerClosingReason(TotalsMismatchCode, "O número de linhas não bate com o total informado.", "totals.lines", totals.Lines, lines.Count));
        }

        var contracts = lines.Select(l => l.ContractExternalId).Distinct(StringComparer.Ordinal).Count();
        if (totals.Contracts != contracts)
        {
            reasons.Add(new PartnerClosingReason(TotalsMismatchCode, "O número de contratos não bate com o total informado.", "totals.contracts", totals.Contracts, contracts));
        }

        if (totals.Result != sums.Result)
        {
            reasons.Add(new PartnerClosingReason(TotalsMismatchCode, "O resultado não bate com as linhas (receita − deduções − repasses − taxas + ajustes).", "totals.result", totals.Result, sums.Result));
        }

        return reasons;
    }

    /// <summary>
    /// Conta dos adiantamentos (CA 5b): saldo inicial + recargas − consumo = saldo final, no total e em cada contrato, e a soma dos contratos igual ao total. A diferença
    /// no total é motivo geral; a de um contrato, motivo do contrato.
    /// </summary>
    public static (List<PartnerClosingReason> General, Dictionary<string, List<PartnerClosingReason>> ByContract) CheckAdvances(PartnerAdvancesBody? advances)
    {
        var general = new List<PartnerClosingReason>();
        var byContract = new Dictionary<string, List<PartnerClosingReason>>(StringComparer.Ordinal);
        if (advances is null)
        {
            return (general, byContract);
        }

        var expected = advances.Opening!.Value + advances.Topups!.Value - advances.Consumed!.Value;
        if (expected != advances.Closing)
        {
            general.Add(new PartnerClosingReason(AdvancesMismatchCode, "O saldo final de adiantamentos não fecha: inicial + recargas − consumo.", "totals.customerAdvances.closing", advances.Closing, expected));
        }

        if (advances.ByContract is not { Count: > 0 } items)
        {
            return (general, byContract);
        }

        foreach (var item in items)
        {
            var computed = item.Opening!.Value + item.Topups!.Value - item.Consumed!.Value;
            if (computed != item.Closing)
            {
                byContract[item.ContractExternalId!] =
                    [new PartnerClosingReason(AdvancesMismatchCode, "O saldo final de adiantamentos do contrato não fecha: inicial + recargas − consumo.", "closing", item.Closing, computed)];
            }
        }

        void Compare(string field, decimal total, decimal sum)
        {
            if (total != sum)
            {
                general.Add(new PartnerClosingReason(AdvancesMismatchCode, "A soma dos adiantamentos por contrato não bate com o total.", "totals.customerAdvances." + field, total, sum));
            }
        }

        Compare("opening", advances.Opening.Value, items.Sum(i => i.Opening!.Value));
        Compare("topups", advances.Topups.Value, items.Sum(i => i.Topups!.Value));
        Compare("consumed", advances.Consumed.Value, items.Sum(i => i.Consumed!.Value));
        Compare("closing", advances.Closing!.Value, items.Sum(i => i.Closing!.Value));
        return (general, byContract);
    }

    /// <summary>
    /// O contrato serve para o fechamento (CA 2)? Desconhecido: <c>contract_not_found</c>; cancelado no ERP ou encerrado antes do início da competência:
    /// <c>contract_not_active</c>. O contrato encerrado durante ou depois da competência ainda recebe o fechamento daquele mês (o último mês da relação).
    /// </summary>
    public static PartnerClosingReason? ContractProblem(PartnerContractLink? link, DateOnly competence)
    {
        if (link is null)
        {
            return new PartnerClosingReason(ContractNotFoundCode, "Contrato desconhecido. Envie o contrato por PUT /contracts/{externalId} antes do fechamento.");
        }

        var endedBefore = link.Status == ContractState.Completed && link.CompletedAt is { } completed && DateOnly.FromDateTime(BusinessTime.ToBusiness(completed).DateTime) < competence;
        return link.Status == ContractState.Cancelled || endedBefore
            ? new PartnerClosingReason(ContractNotActiveCode, "O contrato não está ativo na competência (cancelado no ERP ou encerrado antes dela).")
            : null;
    }

    /// <summary>
    /// Ordem das competências do aplicativo (CA 3 e 4, plano §14 "fechamentos em ordem"): competência já aceita (ou anterior a uma aceita) é 409 <c>period_closed</c>; com
    /// outro fechamento dela aguardando aceite, 409 <c>closing_pending</c>; a partir do segundo fechamento, a competência anterior precisa estar aceita (422
    /// <c>previous_period_open</c>). O primeiro fechamento do aplicativo pode ser de qualquer mês encerrado.
    /// </summary>
    public static Error? PeriodState(DateOnly competence, IReadOnlyCollection<(DateOnly Competence, PartnerClosingStatus Status)> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var live = history.Where(h => h.Status != PartnerClosingStatus.Rejected).ToList();
        if (live.Any(h => h.Status == PartnerClosingStatus.Accepted && h.Competence >= competence))
        {
            return Error.Conflict(PeriodClosedCode, $"A competência {Label(competence)} já está fechada para o aplicativo. Corrija com uma linha 'ajuste' no próximo fechamento.");
        }

        if (live.Any(h => h.Status == PartnerClosingStatus.AwaitingAcceptance && h.Competence == competence))
        {
            return Error.Conflict(ClosingPendingCode, $"Já há um fechamento de {Label(competence)} aguardando aceite. Espere o aceite ou a recusa antes de mandar outro.");
        }

        var previous = competence.AddMonths(-1);
        return live.Count > 0 && !live.Any(h => h.Status == PartnerClosingStatus.Accepted && h.Competence == previous)
            ? Error.Validation(PreviousPeriodOpenCode, $"A competência anterior ({Label(previous)}) ainda não foi aceita. Os fechamentos entram em ordem de competência.",
                new Dictionary<string, string[]> { ["competence"] = [$"Feche {Label(previous)} antes."] })
            : null;
    }

    /// <summary>SHA-256 do corpo normalizado (soma por tipo em ordem alfabética): o mesmo <c>externalId</c> com outro corpo é outra tentativa (409).</summary>
    public static string BodyHash(PartnerClosingBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var normalized = body.Totals?.ByType is { } byType
            ? body with { Totals = body.Totals with { ByType = new Dictionary<string, decimal>(byType.OrderBy(p => p.Key, StringComparer.Ordinal)) } }
            : body;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized, HashJson))));
    }

    /// <summary>Categoria normalizada: vazia vira null.</summary>
    public static string? CategoryOf(string? category) => string.IsNullOrEmpty(category) ? null : category;

    internal static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);
}
