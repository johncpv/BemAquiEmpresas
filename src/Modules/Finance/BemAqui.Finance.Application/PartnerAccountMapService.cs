using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Mapa de contas do aplicativo parceiro (INT-13, ADR 0058 §9 e §10): tipo e categoria da linha → conta e centro de custo; chave de conta → conta financeira.
/// Configurado em tela por aplicativo; o parceiro nunca conhece o plano de contas. O acesso (<c>partner_apps</c> + <c>finance</c>) é das rotas; aqui fica a guarda
/// do <c>clientId</c> (404 igual) e as regras de conta por caminho (CA 4). Mudar o mapa vale para o que chegar depois: nada aqui reclassifica o que já entrou (CA 7).
/// </summary>
public sealed partial class PartnerAccountMapService(IFinanceDb db, IPartnerAppAccess access, PartnerAccountPendingStore pendingStore, ICurrentUser user, TimeProvider clock) : IPartnerAccountMap
{
    public const string MappingMissingCode = "account_mapping_missing";
    public const string UnknownAccountKeyCode = "unknown_account_key";
    public const string DoubleCountCode = "double_count_risk";
    public const string ConflictCode = "map_conflict";

    /// <summary>Teto de linhas e de chaves de conta por chamada de resolução.</summary>
    public const int MaxLinesPerCall = 500;
    public const int MaxKeysPerCall = 50;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex KeyPattern();

    /// <summary>Texto fixo do aviso do CA 5.</summary>
    public const string DoubleCountMessage = "Risco de contar duas vezes: a mesma categoria vai para conta de resultado no Título e no Fechamento. Confirme para salvar assim mesmo.";

    // CA 8: proposta pelo plano padrão (seed key do ChartOfAccountsSeeder), só para o Fechamento (contas de resultado). As transitórias (Fora da DRE) não existem no
    // plano padrão: a pessoa escolhe a conta, e a tela diz isso.
    private static readonly Dictionary<string, string> ClosingSuggestions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["receita"] = "1.9",
        ["deducao_imposto"] = "2.5",
        ["custo_repasse"] = "2.6",
        ["taxa"] = "3.9",
        ["ajuste"] = "1.4",
    };

    /// <summary>Conta que o caminho aceita (CA 4 e ADR 0058 §10): Título, receita ou Fora da DRE; Liquidação, só Fora da DRE; Fechamento, só resultado.</summary>
    public static bool PathAccepts(PartnerMapPath path, AccountType type, DreGroup group) => path switch
    {
        PartnerMapPath.Receivable => type == AccountType.Revenue || group == DreGroup.OutsideDre,
        PartnerMapPath.Settlement => group == DreGroup.OutsideDre,
        PartnerMapPath.Closing => group != DreGroup.OutsideDre,
        _ => false,
    };

    public static string PathCode(PartnerMapPath path) => path.ToString().ToLowerInvariant();

    // ---------- leitura ----------

    public async Task<Result<PartnerAccountMapView>> GetAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var rules = await db.PartnerAccountRules.AsNoTracking().Where(r => r.ClientId == clientId).ToListAsync(cancellationToken);
        var keys = await db.PartnerAccountKeys.AsNoTracking().Where(k => k.ClientId == clientId).ToListAsync(cancellationToken);
        var pending = await db.PartnerAccountPending.AsNoTracking().Where(p => p.ClientId == clientId).ToListAsync(cancellationToken);
        var settings = await db.PartnerAccountSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == clientId, cancellationToken);
        var accounts = await db.Accounts.AsNoTracking().ToListAsync(cancellationToken);
        var centers = await db.CostCenters.AsNoTracking().ToListAsync(cancellationToken);
        var banks = await db.BankAccounts.AsNoTracking().ToListAsync(cancellationToken);
        var accountById = accounts.ToDictionary(a => a.Id);
        var centerById = centers.ToDictionary(c => c.Id);

        string? AccountLabel(Guid id) => accountById.TryGetValue(id, out var a) ? a.Code + " " + a.Name : null;
        string? CenterLabel(Guid? id) => id is { } v && centerById.TryGetValue(v, out var c) ? c.Code + " " + c.Name : null;

        var rows = new List<PartnerMapRow>();
        foreach (var path in Enum.GetValues<PartnerMapPath>())
        {
            foreach (var type in PartnerLineTypes.ByPath[path])
            {
                var ofType = rules.Where(r => r.Path == path && r.LineType == type).ToList();
                var typeRule = ofType.FirstOrDefault(r => r.Category.Length == 0);
                var pendingOfType = pending.Where(p => p.Kind == PartnerAccountPending.KindLine && p.Path == PathCode(path) && p.LineType == type).ToList();
                if (typeRule is not null)
                {
                    rows.Add(RuleRow(typeRule));
                }
                else
                {
                    var typePending = pendingOfType.Where(p => p.Category.Length == 0).Select(p => (DateTimeOffset?)p.LastSeenAt).DefaultIfEmpty(null).Max();
                    var proposal = Propose(path, type, accounts);
                    rows.Add(proposal is not null
                        ? new PartnerMapRow(null, path, type, null, proposal.Id, AccountLabel(proposal.Id), false, null, null, false, PartnerMapStatus.Proposal, typePending)
                        : new PartnerMapRow(null, path, type, null, null, null, false, null, null, false, typePending is null ? PartnerMapStatus.Empty : PartnerMapStatus.Pending, typePending));
                }

                foreach (var rule in ofType.Where(r => r.Category.Length > 0).OrderBy(r => r.Category, StringComparer.Ordinal))
                {
                    rows.Add(RuleRow(rule));
                }

                if (typeRule is null)
                {
                    foreach (var p in pendingOfType.Where(p => p.Category.Length > 0 && !ofType.Any(r => r.Category == p.Category)).OrderBy(p => p.Category, StringComparer.Ordinal))
                    {
                        rows.Add(new PartnerMapRow(null, path, type, p.Category, null, null, false, null, null, false, PartnerMapStatus.Pending, p.LastSeenAt));
                    }
                }
            }
        }

        PartnerMapRow RuleRow(PartnerAccountRule r) => new(r.Id, r.Path, r.LineType, r.Category.Length == 0 ? null : r.Category, r.AccountId, AccountLabel(r.AccountId),
            !accountById.TryGetValue(r.AccountId, out var a) || !a.IsActive || !a.AcceptsEntries, r.CostCenterId, CenterLabel(r.CostCenterId),
            r.CostCenterId is { } rc && (!centerById.TryGetValue(rc, out var cc) || !cc.IsActive),
            r.IsSuggested ? PartnerMapStatus.Suggested : PartnerMapStatus.Mapped, null);

        var bankById = banks.ToDictionary(b => b.Id);
        var keyRows = keys.OrderBy(k => k.AccountKey, StringComparer.Ordinal).Select(k => new PartnerAccountKeyRow(k.Id, k.AccountKey, k.BankAccountId,
            bankById.TryGetValue(k.BankAccountId, out var bank) ? bank.Name : null, !bankById.TryGetValue(k.BankAccountId, out var b2) || !b2.IsActive, null)).ToList();
        keyRows.AddRange(pending.Where(p => p.Kind == PartnerAccountPending.KindAccountKey && !keys.Any(k => k.AccountKey == p.AccountKey))
            .OrderBy(p => p.AccountKey, StringComparer.Ordinal).Select(p => new PartnerAccountKeyRow(null, p.AccountKey, null, null, false, p.LastSeenAt)));

        var doubleCounts = DoubleCounts(rules.Select(r => (r.Path, r.Category, r.AccountId)), accountById).Select(c => new PartnerDoubleCount(c.Length == 0 ? null : c)).ToList();
        return new PartnerAccountMapView(clientId, rows, keyRows, settings?.DefaultCostCenterId, CenterLabel(settings?.DefaultCostCenterId),
            rows.Any(r => r.Status == PartnerMapStatus.Proposal), rules.Any(r => r.IsSuggested), settings?.ConfirmedAt, doubleCounts);
    }

    // ---------- escrita ----------

    public async Task<Result<PartnerAccountMapView>> SaveRuleAsync(string clientId, PartnerMapRuleInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var category = (input.Category ?? string.Empty).Trim();
        if (!Enum.IsDefined(input.Path) || !PartnerLineTypes.IsKnown(input.Path, input.LineType))
        {
            return Invalid("lineType", "Escolha um tipo de linha deste caminho.");
        }

        if (category.Length > 0 && !KeyPattern().IsMatch(category))
        {
            return Invalid("category", "Use até 40 caracteres: letras minúsculas, números e _, começando por letra.");
        }

        var accounts = await db.Accounts.ToListAsync(cancellationToken);
        var account = accounts.FirstOrDefault(a => a.Id == input.AccountId);
        if (account is null || !account.IsActive || !account.AcceptsEntries)
        {
            return Invalid("accountId", "Escolha uma conta ativa que receba lançamento.");
        }

        if (!PathAccepts(input.Path, account.Type, account.DreGroup))
        {
            return Invalid("accountId", input.Path switch
            {
                PartnerMapPath.Settlement => "Na Liquidação só entram contas do grupo Fora da DRE.",
                PartnerMapPath.Closing => "No Fechamento só entram contas de resultado, fora do grupo Fora da DRE.",
                _ => "No Título só entram contas de receita ou do grupo Fora da DRE.",
            });
        }

        if (input.CostCenterId is { } center && !await db.CostCenters.AnyAsync(c => c.Id == center && c.IsActive, cancellationToken))
        {
            return Invalid("costCenterId", "Escolha um centro de custo ativo.");
        }

        var rules = await db.PartnerAccountRules.Where(r => r.ClientId == clientId).ToListAsync(cancellationToken);
        var rule = rules.FirstOrDefault(r => r.Path == input.Path && r.LineType == input.LineType && r.Category == category);

        // CA 5: a projeção do mapa depois da gravação decide o aviso, antes de mexer em qualquer linha.
        var accountById = accounts.ToDictionary(a => a.Id);
        var projected = rules.Where(r => r != rule).Select(r => (r.Path, r.Category, r.AccountId)).Append((input.Path, category, input.AccountId)).ToList();
        if (!input.ConfirmDoubleCount && DoubleCounts(projected, accountById).Contains(category, StringComparer.Ordinal))
        {
            return Error.Validation(DoubleCountCode, DoubleCountMessage, new Dictionary<string, string[]> { ["accountId"] = [DoubleCountMessage] });
        }

        var now = clock.GetUtcNow();
        if (rule is null)
        {
            db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = input.Path, LineType = input.LineType, Category = category, AccountId = input.AccountId, CostCenterId = input.CostCenterId, UpdatedAt = now });
        }
        else
        {
            rule.AccountId = input.AccountId;
            rule.CostCenterId = input.CostCenterId;
            rule.IsSuggested = false;
            rule.UpdatedAt = now;
        }

        await ClearPendingAsync(clientId, PartnerAccountPending.KindLine, PathCode(input.Path), input.LineType, category.Length == 0 ? null : category, null, cancellationToken);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    public async Task<Result<PartnerAccountMapView>> DeleteRuleAsync(string clientId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var rule = await db.PartnerAccountRules.FirstOrDefaultAsync(r => r.Id == ruleId && r.ClientId == clientId, cancellationToken);
        if (rule is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Linha do mapa não encontrada.");
        }

        db.PartnerAccountRules.Remove(rule);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    public async Task<Result<PartnerAccountMapView>> SaveAccountKeyAsync(string clientId, PartnerAccountKeyInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var key = (input.AccountKey ?? string.Empty).Trim();
        if (!KeyPattern().IsMatch(key))
        {
            return Invalid("accountKey", "Use até 40 caracteres: letras minúsculas, números e _, começando por letra.");
        }

        if (!await db.BankAccounts.AnyAsync(b => b.Id == input.BankAccountId && b.IsActive, cancellationToken))
        {
            return Invalid("bankAccountId", "Escolha uma conta financeira ativa.");
        }

        var row = await db.PartnerAccountKeys.FirstOrDefaultAsync(k => k.ClientId == clientId && k.AccountKey == key, cancellationToken);
        if (row is null)
        {
            db.PartnerAccountKeys.Add(new PartnerAccountKey { ClientId = clientId, AccountKey = key, BankAccountId = input.BankAccountId, UpdatedAt = clock.GetUtcNow() });
        }
        else
        {
            row.BankAccountId = input.BankAccountId;
            row.UpdatedAt = clock.GetUtcNow();
        }

        await ClearPendingAsync(clientId, PartnerAccountPending.KindAccountKey, string.Empty, string.Empty, null, key, cancellationToken);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    public async Task<Result<PartnerAccountMapView>> DeleteAccountKeyAsync(string clientId, Guid keyId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var row = await db.PartnerAccountKeys.FirstOrDefaultAsync(k => k.Id == keyId && k.ClientId == clientId, cancellationToken);
        if (row is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Chave de conta não encontrada.");
        }

        db.PartnerAccountKeys.Remove(row);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    public async Task<Result<PartnerAccountMapView>> SetDefaultCostCenterAsync(string clientId, PartnerDefaultCostCenterInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        if (!await db.CostCenters.AnyAsync(c => c.Id == input.CostCenterId && c.IsActive, cancellationToken))
        {
            return Invalid("costCenterId", "Escolha um centro de custo ativo.");
        }

        var settings = await SettingsAsync(clientId, cancellationToken);
        settings.DefaultCostCenterId = input.CostCenterId;
        settings.UpdatedAt = clock.GetUtcNow();
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    /// <summary>"Usar sugestão" (CA 8): grava as propostas do plano padrão como linhas "A confirmar com a contadora"; só as linhas que ainda não têm mapa.</summary>
    public async Task<Result<PartnerAccountMapView>> UseSuggestionAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var accounts = await db.Accounts.AsNoTracking().ToListAsync(cancellationToken);
        var rules = await db.PartnerAccountRules.Where(r => r.ClientId == clientId).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var added = false;
        foreach (var path in Enum.GetValues<PartnerMapPath>())
        {
            foreach (var type in PartnerLineTypes.ByPath[path].Where(t => !rules.Any(r => r.Path == path && r.LineType == t && r.Category.Length == 0)))
            {
                if (Propose(path, type, accounts) is { } account)
                {
                    db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = path, LineType = type, AccountId = account.Id, IsSuggested = true, UpdatedAt = now });
                    await ClearPendingAsync(clientId, PartnerAccountPending.KindLine, PathCode(path), type, null, null, cancellationToken);
                    added = true;
                }
            }
        }

        if (added)
        {
            var settings = await SettingsAsync(clientId, cancellationToken);
            settings.SuggestedAt = now;
            settings.ConfirmedAt = null;
            settings.ConfirmedBy = null;
            settings.UpdatedAt = now;
            if (await SaveAsync(cancellationToken) is { } conflict)
            {
                return conflict;
            }

        }

        return await GetAsync(clientId, cancellationToken);
    }

    /// <summary>"Marcar como conferido" (CA 8): a contadora (ou quem responde por ela) confirmou; as linhas sugeridas viram mapeadas.</summary>
    public async Task<Result<PartnerAccountMapView>> ConfirmAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is null)
        {
            return PartnerAppErrors.NotFound;
        }

        var now = clock.GetUtcNow();
        foreach (var rule in await db.PartnerAccountRules.Where(r => r.ClientId == clientId && r.IsSuggested).ToListAsync(cancellationToken))
        {
            rule.IsSuggested = false;
            rule.UpdatedAt = now;
        }

        var settings = await SettingsAsync(clientId, cancellationToken);
        settings.ConfirmedAt = now;
        settings.ConfirmedBy = user.UserId;
        settings.UpdatedAt = now;
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return await GetAsync(clientId, cancellationToken);
    }

    // ---------- resolução (IPartnerAccountMap) ----------

    public async Task<Result<IReadOnlyList<ResolvedPartnerLine>>> ResolveLinesAsync(string clientId, IReadOnlyCollection<PartnerLineKey> lines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        // O clientId vem sempre da concessão do token do aplicativo (nunca do corpo); aqui só se valida o que ele manda: nada inválido vira pendência.
        if (lines.Count > MaxLinesPerCall)
        {
            return Invalid("lines", $"Envie no máximo {MaxLinesPerCall} linhas por vez.");
        }

        if (lines.Any(l => !Enum.IsDefined(l.Path) || !PartnerLineTypes.IsKnown(l.Path, l.Type) || (!string.IsNullOrWhiteSpace(l.Category) && !KeyPattern().IsMatch(l.Category.Trim()))))
        {
            return Invalid("lines", "Tipo de linha fora do caminho ou categoria fora do formato (minúsculas, números e _, até 40 caracteres).");
        }

        var rules = await db.PartnerAccountRules.AsNoTracking().Where(r => r.ClientId == clientId).ToListAsync(cancellationToken);
        var settings = await db.PartnerAccountSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == clientId, cancellationToken);
        var usable = (await db.Accounts.AsNoTracking().Where(a => a.IsActive && a.AcceptsEntries).Select(a => new { a.Id, a.Type, a.DreGroup }).ToListAsync(cancellationToken)).ToDictionary(a => a.Id, a => (a.Type, a.DreGroup));
        var activeCenters = (await db.CostCenters.AsNoTracking().Where(c => c.IsActive).Select(c => c.Id).ToListAsync(cancellationToken)).ToHashSet();
        Guid? defaultCenter = settings?.DefaultCostCenterId is { } d && activeCenters.Contains(d) ? d : null;

        var resolved = new List<ResolvedPartnerLine>();
        var missing = new List<PartnerLineKey>();
        foreach (var line in lines)
        {
            var category = (line.Category ?? string.Empty).Trim();
            var rule = (category.Length > 0 ? rules.FirstOrDefault(r => r.Path == line.Path && r.LineType == line.Type && r.Category == category) : null)
                ?? rules.FirstOrDefault(r => r.Path == line.Path && r.LineType == line.Type && r.Category.Length == 0);
            // CA 4 também na leitura: a regra do caminho vale na hora de usar, não só na gravação (o plano pode ter mudado depois).
            // Centro de custo da regra inativado: faltante, sem cair no padrão (o financeiro escolhe outro).
            if (rule is null || !usable.TryGetValue(rule.AccountId, out var account) || !PathAccepts(line.Path, account.Type, account.DreGroup)
                || (rule.CostCenterId is { } ruleCenter && !activeCenters.Contains(ruleCenter)))
            {
                missing.Add(line with { Category = category.Length == 0 ? null : category });
                continue;
            }

            var center = rule.CostCenterId ?? defaultCenter;
            resolved.Add(new ResolvedPartnerLine(line, rule.AccountId, center));
        }

        if (missing.Count > 0)
        {
            var distinct = missing.Distinct().ToList();
            await pendingStore.RecordAsync(clientId, distinct.Select(m => (PartnerAccountPending.KindLine, PathCode(m.Path), m.Type, m.Category ?? string.Empty, string.Empty)).ToList(), cancellationToken);
            var keys = distinct.Select(m => new MissingMapKey(PathCode(m.Path), m.Type, m.Category)).ToList();
            return Error.Validation(MappingMissingCode, "Falta o mapa de contas de " + distinct.Count + " tipo(s) de linha. Peça ao financeiro para completar o mapa do aplicativo.") with
            {
                Data = new Dictionary<string, object?> { ["keys"] = keys },
            };
        }

        if (resolved.Count > 0 && defaultCenter is null)
        {
            // CA 6: o centro de custo padrão é obrigatório; sem ele o mapa está incompleto.
            return Error.Validation(MappingMissingCode, "Falta o centro de custo padrão do aplicativo. Peça ao financeiro para completar o mapa.") with
            {
                Data = new Dictionary<string, object?> { ["keys"] = Array.Empty<MissingMapKey>(), ["defaultCostCenter"] = true },
            };
        }

        return resolved;
    }

    public async Task<Result<IReadOnlyDictionary<string, Guid>>> ResolveAccountKeysAsync(string clientId, IReadOnlyCollection<string> accountKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountKeys);
        var wanted = accountKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count > MaxKeysPerCall)
        {
            return Invalid("accountKeys", $"Envie no máximo {MaxKeysPerCall} chaves de conta por vez.");
        }

        // Chave fora do formato nunca é gravada nem devolvida na mensagem.
        if (wanted.Any(k => !KeyPattern().IsMatch(k)))
        {
            return Invalid("accountKeys", "Chave de conta fora do formato (minúsculas, números e _, até 40 caracteres).");
        }

        var mapped = await db.PartnerAccountKeys.AsNoTracking().Where(k => k.ClientId == clientId && wanted.Contains(k.AccountKey)).ToListAsync(cancellationToken);
        var active = (await db.BankAccounts.AsNoTracking().Where(b => b.IsActive).Select(b => b.Id).ToListAsync(cancellationToken)).ToHashSet();
        var found = mapped.Where(k => active.Contains(k.BankAccountId)).ToDictionary(k => k.AccountKey, k => k.BankAccountId, StringComparer.Ordinal);
        var missing = wanted.Where(k => !found.ContainsKey(k)).ToList();
        if (missing.Count > 0)
        {
            await pendingStore.RecordAsync(clientId, missing.Select(k => (PartnerAccountPending.KindAccountKey, string.Empty, string.Empty, string.Empty, k)).ToList(), cancellationToken);
            return Error.Validation(UnknownAccountKeyCode, "Chave de conta sem conta financeira ligada no ERP: " + string.Join(", ", missing) + ".") with
            {
                Data = new Dictionary<string, object?> { ["accountKeys"] = missing },
            };
        }

        return found;
    }

    public async Task<Guid?> DefaultCostCenterAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var id = await db.PartnerAccountSettings.AsNoTracking().Where(s => s.ClientId == clientId).Select(s => s.DefaultCostCenterId).FirstOrDefaultAsync(cancellationToken);
        return id is { } v && await db.CostCenters.AnyAsync(c => c.Id == v && c.IsActive, cancellationToken) ? v : null;
    }

    // ---------- internos ----------

    /// <summary>
    /// Categorias (vazia = sem categoria) em que uma conta de resultado do Título e uma do Fechamento coincidem na categoria (CA 5). Só conta se a regra dos dois
    /// caminhos aponta para conta fora do grupo Fora da DRE.
    /// </summary>
    private static List<string> DoubleCounts(IEnumerable<(PartnerMapPath Path, string Category, Guid AccountId)> rules, Dictionary<Guid, Account> accounts)
    {
        bool IsResult(Guid accountId) => accounts.TryGetValue(accountId, out var a) && a.DreGroup != DreGroup.OutsideDre;
        var list = rules.ToList();
        var title = list.Where(r => r.Path == PartnerMapPath.Receivable && IsResult(r.AccountId)).Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        var closing = list.Where(r => r.Path == PartnerMapPath.Closing && IsResult(r.AccountId)).Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        return title.Intersect(closing, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static Account? Propose(PartnerMapPath path, string type, IEnumerable<Account> accounts) =>
        path == PartnerMapPath.Closing && ClosingSuggestions.TryGetValue(type, out var seed)
            ? accounts.FirstOrDefault(a => a.SeedKey == seed && a.IsActive && a.AcceptsEntries && a.DreGroup != DreGroup.OutsideDre)
            : null;

    private async Task<PartnerAccountSettings> SettingsAsync(string clientId, CancellationToken cancellationToken)
    {
        var settings = await db.PartnerAccountSettings.FirstOrDefaultAsync(s => s.ClientId == clientId, cancellationToken);
        if (settings is null)
        {
            settings = new PartnerAccountSettings { ClientId = clientId, UpdatedAt = clock.GetUtcNow() };
            db.PartnerAccountSettings.Add(settings);
        }

        return settings;
    }

    private async Task ClearPendingAsync(string clientId, string kind, string path, string lineType, string? category, string? accountKey, CancellationToken cancellationToken)
    {
        // Mapa do tipo cobre qualquer categoria pendente do tipo; mapa de categoria cobre só a dela.
        var rows = await db.PartnerAccountPending.Where(p => p.ClientId == clientId && p.Kind == kind && p.Path == path && p.LineType == lineType
            && (accountKey == null ? (category == null || p.Category == category) : p.AccountKey == accountKey)).ToListAsync(cancellationToken);
        db.PartnerAccountPending.RemoveRange(rows);
    }

    /// <summary>
    /// Grava as mudanças do mapa. Duas gravações simultâneas da mesma linha, chave ou configuração perdem num índice único: a segunda responde 409 em vez de 500
    /// (a entidade nova sai do rastreador, como no AccountService).
    /// </summary>
    private async Task<Error?> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added && e.Entity is PartnerAccountRule or PartnerAccountKey or PartnerAccountSettings).ToList())
            {
                entry.State = EntityState.Detached;
            }

            return Error.Conflict(ConflictCode, "O mapa foi alterado ao mesmo tempo por outra pessoa. Abra de novo e repita a mudança.");
        }
    }

    private static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);
}
