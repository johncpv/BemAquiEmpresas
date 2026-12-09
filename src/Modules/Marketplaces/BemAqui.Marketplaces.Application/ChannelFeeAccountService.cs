using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application;

/// <summary>Uma conta do plano para escolher (só contas analíticas e ativas, fora da receita bruta e do grupo Fora da DRE).</summary>
public sealed record FeeLedgerOption(Guid Id, string Code, string Name);

/// <summary>
/// Uma linha de "Onde lançar cada tarifa": tipo, rótulo, a conta escolhida (nula = linha em âmbar), a sugerida (nunca gravada sozinha) e se a linha já foi marcada
/// como confirmada (quem e quando ficam na linha e no Histórico).
/// </summary>
public sealed record ChannelFeeAccountRow(
    string Kind, string Label, Guid? LedgerAccountId, string? LedgerAccountName, Guid? SuggestedAccountId, string? SuggestedAccountName, bool Confirmed,
    DateTimeOffset? ConfirmedAt);

/// <summary>
/// "Onde lançar cada tarifa" e os parâmetros do título contra o canal (MKT-00l CA 9, 19 e 20). <c>AllConfirmed</c> falso mostra o selo "A confirmar com a contadora".
/// <c>CanEdit</c>: <c>marketplaces.edit</c> e <c>finance.edit</c>; só com ele vêm as contas para escolher.
/// </summary>
public sealed record ChannelFeeAccountsDto(
    Guid AccountId, IReadOnlyList<ChannelFeeAccountRow> Rows, bool AllConfirmed, int? PayoutDaysAfterDelivery, Guid? CostCenterId, string? CostCenterName, bool CanEdit,
    IReadOnlyList<FeeLedgerOption> Options, IReadOnlyList<FeeLedgerOption> CostCenters);

public sealed record ChannelFeeAccountInput(string Kind, Guid? LedgerAccountId);

public sealed record ChannelFeeAccountsInput(IReadOnlyList<ChannelFeeAccountInput> Rows, int? PayoutDaysAfterDelivery, Guid? CostCenterId);

/// <summary>
/// Casos de uso de "Onde lançar cada tarifa" (MKT-00l CA 19 e 20). Editar exige <c>marketplaces.edit</c> (na rota) <b>e</b> <c>finance.edit</c> (aqui). A conta do
/// plano é conferida na fonte, pelo contrato do Financeiro: precisa existir no tenant (senão 404, igual ao de id inexistente), estar ativa, aceitar lançamento e
/// não ser de receita bruta nem do grupo Fora da DRE. A sugestão nunca é gravada sozinha. As linhas são auditadas com antes e depois.
/// </summary>
public sealed class ChannelFeeAccountService(IMarketplacesDb db, IChartOfAccounts chart, IPermissionChecker permissions, ICurrentUser currentUser, TimeProvider clock)
{
    /// <summary>Palavras que apontam a conta sugerida de cada tipo (sem acento, minúsculas). Só sugestão: a pessoa escolhe e a contadora confirma (D-13).</summary>
    private static readonly IReadOnlyDictionary<string, string[]> Hints = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [ChannelFeeKinds.Commission] = ["comissao", "comissoes", "marketplace", "tarifa"],
        [ChannelFeeKinds.FixedFee] = ["tarifa", "marketplace"],
        [ChannelFeeKinds.SellerShipping] = ["frete", "entrega"],
        [ChannelFeeKinds.Advance] = ["antecipa", "financeira", "juros"],
        [ChannelFeeKinds.WithheldTax] = ["imposto", "retido", "tributo"],
        [ChannelFeeKinds.Refund] = ["estorno", "devolu"],
        [ChannelFeeKinds.Adjustment] = ["ajuste", "tarifa"],
        [ChannelFeeKinds.Other] = ["tarifa", "despesa"],
    };

    public async Task<Result<ChannelFeeAccountsDto>> GetAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        var rows = await db.ChannelFeeAccounts.AsNoTracking().Where(r => r.AccountId == accountId).ToListAsync(cancellationToken);
        var canEdit = await CanEditAsync(cancellationToken);
        // Revisão B8: os nomes das contas do plano e as sugestões só para quem vê o Financeiro.
        var canSeeLedger = canEdit || await permissions.HasPermissionAsync("finance", "view", cancellationToken);
        var options = canSeeLedger ? await OptionsAsync(cancellationToken) : [];
        var chosenIds = rows.Where(r => r.LedgerAccountId is not null).Select(r => r.LedgerAccountId!.Value).Distinct().ToList();
        var chosen = chosenIds.Count == 0 || !canSeeLedger ? [] : (await chart.FindAsync(chosenIds, cancellationToken)).ToDictionary(a => a.Id);
        var list = ChannelFeeKinds.All.Select(kind =>
        {
            var row = rows.FirstOrDefault(r => r.FeeKind == kind);
            var suggested = Suggest(kind, options);
            var current = row?.LedgerAccountId is { } id && chosen.TryGetValue(id, out var a) ? a.Code + " " + a.Name : null;
            return new ChannelFeeAccountRow(kind, ChannelFeeKinds.Label(kind), row?.LedgerAccountId, current, suggested?.Id,
                suggested is null ? null : suggested.Code + " " + suggested.Name, row?.Confirmed == true, row?.ConfirmedAt);
        }).ToList();
        var centers = canEdit || (canSeeLedger && account.CostCenterId is not null) ? await chart.CostCentersAsync(cancellationToken) : [];
        var centerName = centers.FirstOrDefault(c => c.Id == account.CostCenterId) is { } center ? center.Code + " " + center.Name : null;
        return new ChannelFeeAccountsDto(accountId, list, list.All(r => r.Confirmed), account.PayoutDaysAfterDelivery, account.CostCenterId, centerName, canEdit,
            canEdit ? options : [], canEdit ? [.. centers.Select(c => new FeeLedgerOption(c.Id, c.Code, c.Name))] : []);
    }

    public async Task<Result<ChannelFeeAccountsDto>> SaveAsync(Guid accountId, ChannelFeeAccountsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        if (!await CanEditAsync(cancellationToken))
        {
            return Error.Forbidden("forbidden", "Escolher onde lançar cada tarifa exige poder editar Canais de venda e o Financeiro.");
        }

        var rows = input.Rows ?? [];
        if (rows.Any(r => r is null || !ChannelFeeKinds.IsKnown(r.Kind)) || rows.GroupBy(r => r.Kind).Any(g => g.Count() > 1))
        {
            return Error.Validation(Error.Codes.Validation, "Tipo de tarifa desconhecido ou repetido.");
        }

        if (await CheckLedgerAsync(rows.Where(r => r.LedgerAccountId is not null).Select(r => r.LedgerAccountId!.Value).Distinct().ToList(), cancellationToken) is { } refused)
        {
            return refused;
        }

        if (input.CostCenterId is { } center && (await chart.CostCentersAsync(cancellationToken)).All(c => c.Id != center))
        {
            return Error.NotFound(Error.Codes.NotFound, "Centro de custo não encontrado.");
        }

        var parameters = account.SetPayoutParameters(input.PayoutDaysAfterDelivery, input.CostCenterId);
        if (parameters.IsFailure)
        {
            return parameters.Error!;
        }

        var existing = await db.ChannelFeeAccounts.Where(r => r.AccountId == accountId).ToListAsync(cancellationToken);
        foreach (var change in rows)
        {
            var row = existing.FirstOrDefault(r => r.FeeKind == change.Kind);
            if (row is null)
            {
                if (change.LedgerAccountId is null)
                {
                    continue;
                }

                row = ChannelFeeAccount.Create(accountId, change.Kind);
                db.ChannelFeeAccounts.Add(row);
            }

            row.SetLedgerAccount(change.LedgerAccountId);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(accountId, cancellationToken);
    }

    /// <summary>"Marcar como confirmado" (CA 19): as linhas com conta ganham quem e quando; o selo some quando todas estão confirmadas.</summary>
    public async Task<Result<ChannelFeeAccountsDto>> ConfirmAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return NotFound();
        }

        if (!await CanEditAsync(cancellationToken))
        {
            return Error.Forbidden("forbidden", "Confirmar onde lançar cada tarifa exige poder editar Canais de venda e o Financeiro.");
        }

        var rows = await db.ChannelFeeAccounts.Where(r => r.AccountId == accountId).ToListAsync(cancellationToken);
        if (rows.Count(r => r.LedgerAccountId is not null) < ChannelFeeKinds.All.Count)
        {
            return Error.Validation("fee_accounts_incomplete", "Escolha a conta de todas as tarifas antes de marcar como confirmado.");
        }

        var by = currentUser.UserId ?? Guid.Empty;
        var at = clock.GetUtcNow();
        foreach (var row in rows)
        {
            row.Confirm(by, at);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(accountId, cancellationToken);
    }

    private async Task<bool> CanEditAsync(CancellationToken cancellationToken) =>
        await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken) && await permissions.HasPermissionAsync("finance", "edit", cancellationToken);

    /// <summary>CA 20: a conta existe no tenant (senão 404), está ativa, aceita lançamento e não é de receita bruta nem Fora da DRE (conferido na fonte).</summary>
    private async Task<Error?> CheckLedgerAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return null;
        }

        var found = await chart.FindAsync(ids, cancellationToken);
        if (found.Count != ids.Count)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do plano de contas não encontrada.");
        }

        var postable = (await chart.PostableAsync(null, cancellationToken)).Select(a => a.Id).ToHashSet();
        if (found.Any(a => !postable.Contains(a.Id)))
        {
            return Error.Validation("fee_account_not_postable", "Escolha uma conta ativa que aceite lançamento.");
        }

        if (found.Any(a => a.DreGroup is DreGroup.GrossRevenue or DreGroup.OutsideDre))
        {
            return Error.Validation("fee_account_not_allowed", "A tarifa do canal não vai para a receita bruta nem para o grupo Fora da DRE: escolha uma conta de despesa ou dedução.");
        }

        return null;
    }

    private async Task<IReadOnlyList<FeeLedgerOption>> OptionsAsync(CancellationToken cancellationToken) =>
        [.. (await chart.PostableAsync(null, cancellationToken)).Where(a => a.DreGroup is not (DreGroup.GrossRevenue or DreGroup.OutsideDre))
            .Select(a => new FeeLedgerOption(a.Id, a.Code, a.Name))];

    private static FeeLedgerOption? Suggest(string kind, IReadOnlyList<FeeLedgerOption> options)
    {
        foreach (var hint in Hints.GetValueOrDefault(kind) ?? [])
        {
            if (options.FirstOrDefault(o => Plain(o.Name).Contains(hint, StringComparison.Ordinal)) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static string Plain(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
