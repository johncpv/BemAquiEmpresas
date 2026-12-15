using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.Finance.Application.PartnerSettlement;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// Conferência do corpo do título, sem banco (INT-08a, plano 4.2 e 4.3): formatos, datas, valor, composição e texto livre. Pura: testada por unidade. O que depende do
/// tenant (cliente, contrato, mapa, competência) é conferido pelo serviço depois.
/// </summary>
public static class PartnerReceivableValidation
{
    public const string TotalsMismatchCode = SettlementBatchValidation.TotalsMismatchCode;
    public const int MaxDescriptionLength = 80;
    public const int MaxReasonLength = 200;
    public const decimal MaxAmount = 9_999_999_999.99m;

    /// <summary>Emissão aceita até tantos meses para trás (revisão de segurança, M3).</summary>
    public const int MaxIssueAgeMonths = 12;

    /// <summary>Distância máxima, em meses, entre a competência e o mês da emissão (revisão de segurança, M3).</summary>
    public const int MaxCompetenceGapMonths = 1;

    /// <summary>Naturezas aceitas na composição (ADR 0058, plano D2).</summary>
    public static readonly IReadOnlyList<string> Natures = [PartnerReceivablePart.OwnRevenue, PartnerReceivablePart.PassThrough];

    /// <summary>Valor recebido diferente do título (INT-08b CA 2): baixa parcial fica fora.</summary>
    public const string SettlementAmountMismatchCode = "settlement_amount_mismatch";

    /// <summary>Formas do recebimento aceitas em <c>settlement.method</c> (INT-08b): só para a trilha, não mudam a baixa.</summary>
    public static readonly IReadOnlyList<string> SettlementMethods = ["pix", "boleto", "cartao", "transferencia", "dinheiro", "outro"];

    /// <summary>Null se o corpo serve; senão o primeiro erro (422).</summary>
    public static Error? Validate(string? externalId, PartnerReceivableBody? body, DateOnly today)
    {
        if (SettlementBatchValidation.ExternalId(externalId, "externalId") is { } badId)
        {
            return badId;
        }

        if (body is null)
        {
            return Invalid("body", "Envie o título.");
        }

        if (SettlementBatchValidation.ExternalId(body.PartyExternalId, "partyExternalId") is { } badParty)
        {
            return badParty;
        }

        if (body.ContractExternalId is { } contract && SettlementBatchValidation.ExternalId(contract, "contractExternalId") is { } badContract)
        {
            return badContract;
        }

        if (body.Category is { } category && !SettlementBatchValidation.IsKey(category))
        {
            return Invalid("category", "Categoria com minúsculas, números e _, até 40 caracteres.");
        }

        if (body.Description is { } description)
        {
            if (description.Trim().Length is 0 || description.Length > MaxDescriptionLength)
            {
                return Invalid("description", $"A descrição tem de 1 a {MaxDescriptionLength} caracteres.");
            }

            if (PartnerFreeText.Validate(description, "description") is { } personal)
            {
                return personal;
            }
        }

        var month = default(DateOnly);
        if (body.Competence is { } competence && !PartnerClosingRules.TryParseCompetence(competence, out month))
        {
            return Invalid("competence", "Informe a competência no formato AAAA-MM.");
        }

        // Revisão de segurança (M3): emissão de até 12 meses para trás e nunca no futuro.
        if (body.IssueDate is not { } issue || issue > today || issue < today.AddMonths(-MaxIssueAgeMonths))
        {
            return Invalid("issueDate", $"Informe a data de emissão (AAAA-MM-DD): até hoje e no máximo {MaxIssueAgeMonths} meses para trás.");
        }

        // Revisão de segurança (M3): competência até o mês corrente e a no máximo 1 mês do mês da emissão.
        if (body.Competence is not null)
        {
            var issueMonth = new DateOnly(issue.Year, issue.Month, 1);
            if (month > new DateOnly(today.Year, today.Month, 1))
            {
                return Invalid("competence", "A competência vai no máximo até o mês corrente.");
            }

            if (month < issueMonth.AddMonths(-MaxCompetenceGapMonths) || month > issueMonth.AddMonths(MaxCompetenceGapMonths))
            {
                return Invalid("competence", "A competência fica no mês da emissão ou a no máximo 1 mês de distância dele.");
            }
        }

        if (body.DueDate is not { } due || due < issue || due > today.AddYears(1))
        {
            return Invalid("dueDate", "Informe o vencimento (AAAA-MM-DD): a partir da emissão e até 1 ano depois de hoje.");
        }

        if (!Money(body.Amount))
        {
            return Invalid("amount", "Informe o valor do título: maior que zero, com até 2 casas decimais.");
        }

        if (body.Collection is not (PartnerReceivable.CollectionErp or PartnerReceivable.CollectionNone))
        {
            return Invalid("collection", "Informe a cobrança: erp (o ERP emite boleto com Pix e aplica a régua) ou none (só o título).");
        }

        if (body.Composition is { } parts)
        {
            if (parts.Count is 0 || parts.Count > Natures.Count)
            {
                return Invalid("composition", "A composição tem uma linha por natureza: receita_propria e repasse_terceiros.");
            }

            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (part is null || part.Nature is not { } nature || !Natures.Contains(nature, StringComparer.Ordinal))
                {
                    return Invalid($"composition[{i}].nature", "Natureza desconhecida. Use: receita_propria ou repasse_terceiros.");
                }

                if (!Money(part.Amount))
                {
                    return Invalid($"composition[{i}].amount", "Valor da parte maior que zero, com até 2 casas decimais.");
                }
            }

            if (parts.Select(p => p.Nature).Distinct(StringComparer.Ordinal).Count() != parts.Count)
            {
                return Invalid("composition", "Cada natureza aparece uma vez só na composição.");
            }

            if (parts.Sum(p => p.Amount) != body.Amount)
            {
                return Error.Validation(TotalsMismatchCode, "A soma da composição é diferente do valor do título. Nada foi gravado.",
                    new Dictionary<string, string[]> { ["composition"] = ["A soma das partes precisa ser igual ao valor do título."] });
            }
        }

        return body.Settlement is { } settlement ? Settlement(settlement, issue, body.Amount, today) : null;
    }

    /// <summary>
    /// Recebimento já acontecido (INT-08b): data paga a partir da emissão e nunca futura (a emissão já fica nos 12 meses, M3), valor igual ao do título (baixa parcial
    /// fica fora: 422 <see cref="SettlementAmountMismatchCode"/>), chave da conta no formato do mapa e forma da lista.
    /// </summary>
    public static Error? Settlement(PartnerReceivableSettlementBody settlement, DateOnly issueDate, decimal amount, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(settlement);
        if (settlement.PaidOn is not { } paidOn || paidOn > today || paidOn < issueDate)
        {
            return Invalid("settlement.paidOn", "Informe a data do recebimento (AAAA-MM-DD): a partir da emissão do título e nunca no futuro.");
        }

        if (!Money(settlement.Amount))
        {
            return Invalid("settlement.amount", "Informe o valor recebido: maior que zero, com até 2 casas decimais.");
        }

        if (settlement.Amount != amount)
        {
            return Error.Validation(SettlementAmountMismatchCode, "O valor recebido é diferente do valor do título. Baixa parcial não é aceita pela API. Nada foi gravado.",
                new Dictionary<string, string[]> { ["settlement.amount"] = ["O valor recebido precisa ser igual ao valor do título."] });
        }

        if (!SettlementBatchValidation.IsKey(settlement.AccountKey))
        {
            return Invalid("settlement.accountKey", "Informe a chave da conta financeira do mapa: minúsculas, números e _, até 40 caracteres.");
        }

        if (settlement.Method is { } method && !SettlementMethods.Contains(method, StringComparer.Ordinal))
        {
            return Invalid("settlement.method", "Forma do recebimento desconhecida. Use: " + string.Join(", ", SettlementMethods) + ".");
        }

        return null;
    }

    /// <summary>Motivo do cancelamento (CA 4): obrigatório, até 200 caracteres e sem dado pessoal.</summary>
    public static Error? Reason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxReasonLength)
        {
            return Invalid("reason", $"Informe o motivo do cancelamento, com até {MaxReasonLength} caracteres.");
        }

        return PartnerFreeText.Validate(reason, "reason");
    }

    /// <summary>Partes efetivas: a composição enviada ou, sem ela, tudo como <c>receita_propria</c> (CA 1b).</summary>
    public static IReadOnlyList<(string Nature, decimal Amount)> Parts(PartnerReceivableBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body.Composition is { Count: > 0 } parts
            ? parts.OrderBy(p => p.Nature, StringComparer.Ordinal).Select(p => (p.Nature!, p.Amount)).ToList()
            : [(PartnerReceivablePart.OwnRevenue, body.Amount)];
    }

    /// <summary>Competência efetiva (dia 1): a enviada ou o mês da emissão.</summary>
    public static DateOnly CompetenceOf(PartnerReceivableBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var issue = body.IssueDate!.Value;
        return PartnerClosingRules.ParseCompetence(body.Competence) ?? new DateOnly(issue.Year, issue.Month, 1);
    }

    /// <summary>A descrição do título no ERP: a enviada ou "Título {aplicativo} {externalId}".</summary>
    public static string DescriptionOf(PartnerReceivableBody body, string appName, string externalId)
    {
        ArgumentNullException.ThrowIfNull(body);
        var text = string.IsNullOrWhiteSpace(body.Description) ? $"Título {appName} {externalId}" : body.Description.Trim();
        return text.Length <= 200 ? text : text[..200];
    }

    /// <summary>Corpo normalizado (com a competência e as partes efetivas): o reenvio idêntico não refaz nada.</summary>
    public static string BodyHash(string externalId, PartnerReceivableBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var builder = new StringBuilder();
        builder.Append(externalId).Append('|').Append(body.PartyExternalId).Append('|').Append(body.ContractExternalId).Append('|').Append(body.Category).Append('|')
            .Append(body.Description?.Trim()).Append('|').Append(PartnerClosingRules.FormatCompetence(CompetenceOf(body))).Append('|')
            .Append(body.IssueDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|').Append(body.DueDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append('|').Append(body.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append('|').Append(body.Collection);
        foreach (var (nature, amount) in Parts(body))
        {
            builder.Append('\n').Append(nature).Append('=').Append(amount.ToString("0.00", CultureInfo.InvariantCulture));
        }

        // INT-08b: o recebimento entra na impressão só quando vem (o hash do título sem settlement continua o mesmo da INT-08a).
        if (body.Settlement is { } paid)
        {
            builder.Append("\nsettled=").Append(paid.PaidOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|')
                .Append(paid.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append('|').Append(paid.AccountKey).Append('|').Append(paid.Method);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>
    /// O que mudou além do que a API deixa mudar (plano 4.3: vencimento, valor, composição e descrição). Lista vazia: a alteração é aceita.
    /// </summary>
    public static IReadOnlyList<string> LockedChanges(PartnerReceivable current, DateOnly issueDate, PartnerReceivableBody body, string? category)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(body);
        var changed = new List<string>();
        if (!string.Equals(current.PartyExternalId, body.PartyExternalId, StringComparison.Ordinal))
        {
            changed.Add("partyExternalId");
        }

        if (!string.Equals(current.ContractExternalId, body.ContractExternalId, StringComparison.Ordinal))
        {
            changed.Add("contractExternalId");
        }

        if (!string.Equals(current.Category, category, StringComparison.Ordinal))
        {
            changed.Add("category");
        }

        if (current.Competence != CompetenceOf(body))
        {
            changed.Add("competence");
        }

        if (issueDate != body.IssueDate)
        {
            changed.Add("issueDate");
        }

        if (!string.Equals(current.Collection, body.Collection, StringComparison.Ordinal))
        {
            changed.Add("collection");
        }

        return changed;
    }

    /// <summary>Id do pedido do boleto (Idempotency do boleto, BNK-01b CA 9) por título e versão: tentar de novo nunca pede dois boletos para a mesma versão.</summary>
    public static Guid SlipRequestId(Guid partnerReceivableId, int revision)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("partner-receivable:" + partnerReceivableId.ToString("N") + ":" + revision.ToString(CultureInfo.InvariantCulture)));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static bool Money(decimal value) => value > 0 && value <= MaxAmount && decimal.Round(value, 2) == value;

    private static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);
}
