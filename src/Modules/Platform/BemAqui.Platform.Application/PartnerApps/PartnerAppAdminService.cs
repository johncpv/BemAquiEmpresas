using System.Net.Mail;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>
/// Plataforma → Aplicativos parceiros, cadastro e situação (INT-11 CA 1 a 11, 19 a 24): lista, opções, criar, alterar, logo, descartar rascunho, mudar
/// situação e histórico. Toda ação marcada com 2FA segue a ordem do CA 14 (pré-condições só de leitura → 2FA fora de transação → transação com a auditoria).
/// </summary>
public sealed class PartnerAppAdminService(PartnerAppSupport support, IBackgroundJobClient jobs, IMemoryCache cache, PartnerAppChecklistService checklists)
{
    public static Error InvalidTransition { get; } = Error.Conflict("partner_app_invalid_transition", "Essa mudança de situação não é permitida agora.");

    public static Error NotDeletable { get; } = Error.Conflict("partner_app_not_deletable", "Aplicativo parceiro não é apagado. Suspenda o aplicativo.");

    private IPartnerAppsDb Db => support.Db;

    public async Task<PagedList<PartnerAppListItem>> ListAsync(PageRequest page, string? q, string? status, CancellationToken cancellationToken = default)
    {
        var query = Db.PartnerApps.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = "%" + q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(a => EF.Functions.ILike(a.Name, term) || EF.Functions.ILike(a.ClientId, term));
        }

        if (Enum.TryParse<PartnerAppStatus>(status, ignoreCase: false, out var wanted) && Enum.IsDefined(wanted))
        {
            query = query.Where(a => a.Status == wanted);
        }

        // CA 1: a ordenação é do servidor. Suspenso e Em homologação (pedem ação) primeiro, depois por nome.
        return await query
            .OrderBy(a => a.Status == PartnerAppStatus.Suspended ? 0 : a.Status == PartnerAppStatus.Certifying ? 1 : 2).ThenBy(a => a.Name).ThenBy(a => a.ClientId)
            .Select(a => new PartnerAppListItem(a.ClientId, a.Name, a.Logo != null, a.Status.ToString(), Db.TenantPartnerApps.Count(r => r.PartnerAppId == a.Id)))
            .ToPagedListAsync(page, cancellationToken);
    }

    /// <summary>Escopos e tipos de aviso permitidos a parceiro, com o texto em português (CA 6): o proibido nem aparece.</summary>
    public static PartnerAppOptions Options()
    {
        var scopes = PartnerAppRules.PartnerFinanceV1Scopes.Where(PartnerAppRules.IsScopeAllowed)
            .Select(s =>
            {
                var module = s[..s.IndexOf('.', StringComparison.Ordinal)];
                return new PartnerAppScopeOption(s, ConnectedAppScopes.Text(s), module, ModuleCatalog.Find(module)?.Name ?? module);
            }).ToList();
        var events = OutboundWebhookCatalog.All.Where(t => PartnerAppRules.IsPartnerEventAllowed(t.Type, scopes.Select(s => s.Code).ToList()))
            .Select(t => new PartnerAppEventOption(t.Type, t.Label, t.Scope)).ToList();
        return new PartnerAppOptions(scopes, events);
    }

    public async Task<Result<PartnerAppDetail>> GetAsync(string clientId, CancellationToken cancellationToken = default) =>
        await support.ReadAsync(clientId, cancellationToken) is { } app ? await DetailAsync(app, cancellationToken) : PartnerAppSupport.NotFound;

    /// <summary>"Novo aplicativo" (CA 5 e 6): nasce em Rascunho, sem credencial e sem empresa. Sem 2FA.</summary>
    public async Task<Result<PartnerAppDetail>> CreateAsync(Guid adminId, PartnerAppInput input, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var clientId = input.ClientId?.Trim() ?? string.Empty;
        if (await InvalidAsync(clientId, input, null, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var now = support.Now;
        var app = new PartnerApp { ClientId = clientId, Name = PartnerAppRules.NormalizeName(input.Name), CreatedAt = now, CreatedByAdminId = adminId, UpdatedAt = now };
        Apply(app, input);
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            await support.LockRegistryAsync(cancellationToken);
            if (await UniquenessAsync(app.ClientId, app.Name, null, cancellationToken) is { } taken)
            {
                return taken;
            }

            Db.PartnerApps.Add(app);
            support.Audit(app, "PartnerAppCreated", adminId, ip, new { clientId = app.ClientId, fields = Snapshot(app), hasLogo = false });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await DetailAsync(app, cancellationToken);
    }

    /// <summary>
    /// "Salvar cadastro" (CA 7 e 11): confere a versão lida; depois de qualquer mudança de situação, pede o 2FA de novo (ação <c>partner_app.update</c>). Audita
    /// o antes e o depois de cada campo. Trocar o host dos avisos ou o nome de um Homologado avisa os Proprietários das empresas conectadas (CA 22).
    /// </summary>
    public async Task<Result<PartnerAppDetail>> UpdateAsync(Guid adminId, string clientId, PartnerAppInput input, uint version, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (current.Version != version)
        {
            return PartnerAppSupport.Changed;
        }

        if (await InvalidAsync(current.ClientId, input, current.Id, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var proposed = new PartnerApp { ClientId = current.ClientId, Name = PartnerAppRules.NormalizeName(input.Name) };
        Apply(proposed, input);
        var before = Snapshot(current);
        var after = Snapshot(proposed);
        var changes = before.Keys.Where(k => !Equals(Json(before[k]), Json(after[k]))).ToDictionary(k => k, k => new { before = before[k], after = after[k] });
        if (changes.Count == 0)
        {
            return await DetailAsync(current, cancellationToken);
        }

        if (current.EverPromoted && await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionUpdate, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        var oldHosts = current.WebhookAllowedHosts;
        PartnerApp app;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            await support.LockRegistryAsync(cancellationToken);
            if (await UniquenessAsync(current.ClientId, proposed.Name, current.Id, cancellationToken) is { } taken)
            {
                return taken;
            }

            app = (await support.LockAsync(current.Id, cancellationToken))!;
            if (app.Version != version)
            {
                return PartnerAppSupport.Changed;
            }

            app.Name = proposed.Name;
            Apply(app, input);
            app.UpdatedAt = support.Now;
            support.Audit(app, "PartnerAppUpdated", adminId, ip, new { clientId = app.ClientId, changes });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await support.RefreshAsync(_ => true, cancellationToken);
        var hostChanged = !oldHosts.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(app.WebhookAllowedHosts.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        if (hostChanged && oldHosts.Length > 0)
        {
            await NoticeAsync(app, PartnerAppNotice.WebhookChanged, null, cancellationToken);
        }

        if (!string.Equals(current.Name, app.Name, StringComparison.Ordinal) && current.Status == PartnerAppStatus.Homologated)
        {
            await NoticeAsync(app, PartnerAppNotice.NameChanged, current.Name, cancellationToken);
        }

        return await DetailAsync(app, cancellationToken);
    }

    /// <summary>"Descartar rascunho" (CA 9): só o Rascunho que nunca saiu de Rascunho; o resto responde 409 <c>partner_app_not_deletable</c>.</summary>
    public async Task<Result> DiscardAsync(Guid adminId, string clientId, string? ip, CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (!current.IsDiscardable)
        {
            return NotDeletable;
        }

        await using var transaction = await Db.Database.BeginTransactionAsync(cancellationToken);
        var app = await support.LockAsync(current.Id, cancellationToken);
        if (app is null || !app.IsDiscardable)
        {
            return NotDeletable;
        }

        Db.PartnerAppSecrets.RemoveRange(await Db.PartnerAppSecrets.Where(s => s.PartnerAppId == app.Id).ToListAsync(cancellationToken));
        Db.PartnerApps.Remove(app);
        support.Audit(app, "PartnerAppDraftDiscarded", adminId, ip, new { clientId = app.ClientId, name = app.Name });
        await Db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>Enviar o logo (CA 8): PNG ou JPEG pela assinatura e pelas dimensões; 2FA depois de qualquer mudança de situação (ação <c>partner_app.logo</c>).</summary>
    public async Task<Result> SetLogoAsync(Guid adminId, string clientId, byte[]? bytes, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var type = bytes is null ? null : PartnerAppLogoRules.Detect(bytes);
        if (type is null)
        {
            return Error.Validation(Error.Codes.Validation, PartnerAppLogoRules.Refused, new Dictionary<string, string[]> { ["file"] = [PartnerAppLogoRules.Refused] });
        }

        return await ChangeLogoAsync(adminId, current, bytes, type, totpCode, ip, cancellationToken);
    }

    public async Task<Result> RemoveLogoAsync(Guid adminId, string clientId, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        return current is null ? PartnerAppSupport.NotFound : await ChangeLogoAsync(adminId, current, null, null, totpCode, ip, cancellationToken);
    }

    /// <summary>Pré-visualização na plataforma: o logo gravado, só se ainda passa pela conferência (o tenant lê pelo <see cref="IPartnerAppLogos"/>).</summary>
    public async Task<PartnerAppLogo?> LogoAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var row = await Db.PartnerApps.AsNoTracking().Where(a => a.ClientId == clientId && a.Logo != null).Select(a => new { a.Logo }).FirstOrDefaultAsync(cancellationToken);
        return row?.Logo is { } bytes && PartnerAppLogoRules.Detect(bytes) is { } type ? new PartnerAppLogo(bytes, type) : null;
    }

    private async Task<Result> ChangeLogoAsync(Guid adminId, PartnerApp current, byte[]? bytes, string? type, string? totpCode, string? ip, CancellationToken cancellationToken)
    {
        if (current.EverPromoted && await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionLogo, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            if (app is null)
            {
                return PartnerAppSupport.NotFound;
            }

            // B3: o 2FA foi decidido pela leitura de antes da trava. Sem 2FA, nada pode ter mudado desde então (inclusive sair de Rascunho em paralelo).
            if (!current.EverPromoted && (app.EverPromoted || app.Version != current.Version))
            {
                return PartnerAppSupport.Changed;
            }

            app.Logo = bytes;
            app.LogoContentType = type;
            app.UpdatedAt = support.Now;
            support.Audit(app, bytes is null ? "PartnerAppLogoRemoved" : "PartnerAppLogoChanged", adminId, ip,
                new { clientId = app.ClientId, type, size = bytes?.Length ?? 0 });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        cache.Remove(PartnerAppLogoRules.CacheKey(current.ClientId));
        await support.RefreshAsync(_ => true, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Mudança de situação (CA 10, 11, 19 e 21) pela tabela do <see cref="PartnerAppLifecycle"/>. Confere a versão e a situação lidas; Homologar, Voltar para
    /// rascunho, Suspender e Reativar pedem 2FA. Suspender e Reativar recarregam a foto no próprio pedido e devolvem <c>applied</c>.
    /// </summary>
    public async Task<Result<PartnerAppTransitionResult>> MoveAsync(Guid adminId, string clientId, string? to, string? reason, uint version, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (current.Version != version)
        {
            return PartnerAppSupport.Changed;
        }

        if (!Enum.TryParse<PartnerAppStatus>(to, ignoreCase: false, out var target) || !Enum.IsDefined(target)
            || PartnerAppLifecycle.CanMove(current.Status, target) is not { } transition)
        {
            return InvalidTransition;
        }

        if (PartnerAppSupport.ReasonProblem(reason, transition.RequiresReason) is { } reasonProblem)
        {
            return reasonProblem;
        }

        if (target == PartnerAppStatus.Testing && current.Status == PartnerAppStatus.Draft)
        {
            if (await InvalidAsync(current.ClientId, InputOf(current), current.Id, cancellationToken) is { } invalid)
            {
                return invalid;
            }
        }

        var now = support.Now;
        if (target == PartnerAppStatus.Certifying
            && !await Db.PartnerAppSecrets.AnyAsync(s => s.PartnerAppId == current.Id && s.Environment == PartnerAppEnvironment.Test && s.RevokedAt == null
                && (s.ExpiresAt == null || s.ExpiresAt > now), cancellationToken))
        {
            return Error.Conflict("partner_app_invalid_transition", "Falta gerar a credencial de teste.");
        }

        if (transition.RequiresStepUp && await support.StepUpAsync(adminId, totpCode, transition.StepUpAction!, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        // INT-17 CA 4: promover a Homologado só com o checklist cumprido. A evidência das empresas de teste só é lida DEPOIS do 2FA válido (B4 da revisão: sem 2FA,
        // ninguém abre os bancos de teste pela promoção); as marcas são conferidas de novo na transação.
        var promoting = current.Status == PartnerAppStatus.Certifying && target == PartnerAppStatus.Homologated;
        PartnerEvidenceSet? evidence = null;
        if (promoting)
        {
            var (view, collected) = await checklists.EvaluateAsync(current, cancellationToken);
            if (!view.CanPromote)
            {
                return PartnerAppChecklistService.Pending(view.PromoteBlockedReason!);
            }

            evidence = collected;
        }

        PartnerApp app;
        var releases = 0;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            app = (await support.LockAsync(current.Id, cancellationToken))!;
            if (app.Version != version || app.Status != current.Status)
            {
                return PartnerAppSupport.Changed;
            }

            PartnerAppChecklistView? checklist = null;
            if (promoting)
            {
                checklist = await checklists.ViewAsync(app, evidence!, now, cancellationToken);
                if (!checklist.CanPromote)
                {
                    return PartnerAppChecklistService.Pending(checklist.PromoteBlockedReason!);
                }
            }

            var text = PartnerAppSupport.CleanReason(reason);
            app.MoveTo(target, text, adminId, support.Now);
            if (target is PartnerAppStatus.Suspended || (current.Status == PartnerAppStatus.Suspended && target == PartnerAppStatus.Homologated))
            {
                releases = await Db.TenantPartnerApps.CountAsync(r => r.PartnerAppId == app.Id, cancellationToken);
                support.Audit(app, target == PartnerAppStatus.Suspended ? "PartnerAppSuspended" : "PartnerAppReactivated", adminId, ip,
                    new { clientId = app.ClientId, reason = text, releasedTenants = releases });
            }
            else if (checklist is not null)
            {
                // INT-17: a promoção guarda a foto do checklist (situação, evidência mais recente e quem marcou cada item manual) e as empresas de teste lidas.
                support.Audit(app, "PartnerAppHomologated", adminId, ip, new
                {
                    clientId = app.ClientId, from = current.Status.ToString(), to = target.ToString(), reason = text,
                    checklist = PartnerAppChecklist.Snapshot(checklist.Items), sandboxes = checklist.Sandboxes.Where(s => s.Read).Select(s => s.Key).ToList(),
                });
            }
            else if (current.Status == PartnerAppStatus.Certifying && target == PartnerAppStatus.Testing)
            {
                support.Audit(app, "PartnerAppBackToTesting", adminId, ip, new { clientId = app.ClientId, from = current.Status.ToString(), to = target.ToString(), reason = text });
            }
            else
            {
                support.Audit(app, "PartnerAppStatusChanged", adminId, ip, new { clientId = app.ClientId, from = current.Status.ToString(), to = target.ToString(), reason = text });
            }

            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // CA 19: a foto deste processo é recarregada no pedido; applied só se ela já mostra a nova situação.
        var homologated = target == PartnerAppStatus.Homologated;
        var applied = await support.RefreshAsync(
            snapshot => homologated == snapshot.Any(d => d.ClientId == app.ClientId && d.Status == AppStatus.Homologated), cancellationToken);
        bool? reported = null;
        if (target == PartnerAppStatus.Suspended || (current.Status == PartnerAppStatus.Suspended && homologated))
        {
            reported = applied;
            await NoticeAsync(app, target == PartnerAppStatus.Suspended ? PartnerAppNotice.Suspended : PartnerAppNotice.Reactivated, null, cancellationToken);
        }

        return new PartnerAppTransitionResult(await DetailAsync(app, cancellationToken), reported);
    }

    /// <summary>Histórico do aplicativo (CA 24): a auditoria do catálogo, da mais nova para a mais antiga, paginada no servidor.</summary>
    public async Task<Result<PagedList<PartnerAppHistoryRow>>> HistoryAsync(string clientId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        if (app is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var id = app.Id.ToString();
        var rows = await Db.AuditEntries.AsNoTracking().Where(e => e.Entity == "PartnerApp" && e.EntityId == id)
            .OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Select(e => new { e.At, e.Action, e.UserId })
            .ToPagedListAsync(page, cancellationToken);
        var ids = rows.Items.Select(r => r.UserId).OfType<Guid>().Distinct().ToList();
        var emails = await Db.PlatformAdmins.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Email, cancellationToken);
        return new PagedList<PartnerAppHistoryRow>(
            rows.Items.Select(r => new PartnerAppHistoryRow(r.At, r.Action, Summary(r.Action), r.UserId is { } u && emails.TryGetValue(u, out var e) ? e : null)).ToList(),
            rows.Page, rows.PageSize, rows.Total);
    }

    public static string Summary(string action) => action switch
    {
        "PartnerAppCreated" => "Aplicativo criado",
        "PartnerAppUpdated" => "Cadastro alterado",
        "PartnerAppLogoChanged" => "Logo trocado",
        "PartnerAppLogoRemoved" => "Logo removido",
        "PartnerAppStatusChanged" => "Situação mudou",
        "PartnerAppSuspended" => "Suspenso",
        "PartnerAppReactivated" => "Reativado",
        "PartnerAppCredentialGenerated" => "Credencial gerada",
        "PartnerAppSecretRotated" => "Segredo trocado",
        "PartnerAppSecretRevoked" => "Segredo revogado",
        "PartnerAppReleased" => "Liberado para uma empresa",
        "PartnerAppReleaseWithdrawn" => "Liberação retirada de uma empresa",
        "PartnerAppWithdrawalConfirmed" => "Conexão da empresa encerrada",
        "PartnerAppHomologated" => "Promovido a Homologado, com o checklist cumprido",
        "PartnerAppBackToTesting" => "Voltou para Em teste",
        "PartnerAppChecklistItemMarked" => "Item do checklist marcado como conferido",
        "PartnerAppChecklistItemUnmarked" => "Item do checklist desmarcado",
        _ => action,
    };

    /// <summary>Um job por empresa liberada avisa os Proprietários (CA 22). Argumentos: só o <c>clientId</c>, o fato, o instante e, na troca de nome, o nome anterior.</summary>
    private async Task NoticeAsync(PartnerApp app, PartnerAppNotice notice, string? previousName, CancellationToken cancellationToken)
    {
        var tenants = await Db.TenantPartnerApps.AsNoTracking().Where(r => r.PartnerAppId == app.Id).Select(r => r.TenantId).ToListAsync(cancellationToken);
        var at = support.Now;
        foreach (var tenantId in tenants)
        {
            var args = new PartnerAppNoticeArgs(app.ClientId, notice, at, previousName);
            jobs.Create<PartnerAppStatusNoticeJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(BemAqui.BuildingBlocks.Jobs.JobQueues.Default));
        }
    }

    private async Task<Error?> InvalidAsync(string clientId, PartnerAppInput input, Guid? id, CancellationToken cancellationToken)
    {
        var record = RecordOf(clientId, input);
        var problems = new Dictionary<string, string>(PartnerAppRules.Validate(record, await support.ValidationContextAsync(cancellationToken)), StringComparer.Ordinal);
        var contactName = input.TechnicalContactName?.Trim() ?? string.Empty;
        if (contactName.Length is 0 or > 120)
        {
            problems["technicalContactName"] = "Informe o nome do contato técnico (até 120 caracteres).";
        }

        var email = input.TechnicalContactEmail?.Trim() ?? string.Empty;
        if (email.Length is 0 or > 320 || !MailAddress.TryCreate(email, out var parsed) || !string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase))
        {
            problems["technicalContactEmail"] = "Informe um e-mail válido.";
        }

        if ((input.TechnicalContactPhone?.Trim().Length ?? 0) > 32)
        {
            problems["technicalContactPhone"] = "Use até 32 caracteres.";
        }

        if (id is null && problems.Count == 0 && await Db.PartnerApps.AnyAsync(a => a.ClientId == clientId, cancellationToken))
        {
            problems["clientId"] = "Já existe um aplicativo com este identificador.";
        }

        return problems.Count == 0
            ? null
            : Error.Validation(Error.Codes.Validation, problems.First().Value, problems.ToDictionary(p => p.Key, p => new[] { p.Value }));
    }

    /// <summary>Nome único sem diferenciar maiúsculas, acentos e espaços; dentro da transação, depois da trava consultiva (CA 6).</summary>
    private async Task<Error?> UniquenessAsync(string clientId, string name, Guid? id, CancellationToken cancellationToken)
    {
        var key = PartnerAppRules.NameKey(name);
        var names = await Db.PartnerApps.AsNoTracking().Where(a => id == null || a.Id != id).Select(a => new { a.ClientId, a.Name }).ToListAsync(cancellationToken);
        if (id is null && names.Any(n => n.ClientId == clientId))
        {
            return Error.Validation(Error.Codes.Validation, "Já existe um aplicativo com este identificador.",
                new Dictionary<string, string[]> { ["clientId"] = ["Já existe um aplicativo com este identificador."] });
        }

        return names.Any(n => PartnerAppRules.NameKey(n.Name) == key)
            ? Error.Validation(Error.Codes.Validation, "Já existe um aplicativo com este nome.", new Dictionary<string, string[]> { ["name"] = ["Já existe um aplicativo com este nome."] })
            : null;
    }

    public static PartnerAppRecord RecordOf(string clientId, PartnerAppInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var webhook = input.WebhookUrl?.Trim() ?? string.Empty;
        return new PartnerAppRecord(clientId, PartnerAppRules.NormalizeName(input.Name), AppStatus.Draft, Clean(input.RedirectUris), input.StartUrl?.Trim() ?? string.Empty,
            webhook, Hosts(webhook), Clean(input.AllowedScopes), Clean(input.EventTypes), input.RequiresPairing, [], input.Description?.Trim() ?? string.Empty);
    }

    private static string[] Clean(IReadOnlyList<string>? values) => values is null ? [] : [.. values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())];

    /// <summary>T6: o servidor grava só o host da URL de avisos; a tela não pede a lista.</summary>
    private static string[] Hosts(string webhook) => webhook.Length > 0 && Uri.TryCreate(webhook, UriKind.Absolute, out var uri) ? [uri.Host.ToLowerInvariant()] : [];

    private static void Apply(PartnerApp app, PartnerAppInput input)
    {
        var record = RecordOf(app.ClientId, input);
        app.Description = record.Description;
        app.TechnicalContactName = input.TechnicalContactName?.Trim() ?? string.Empty;
        app.TechnicalContactEmail = input.TechnicalContactEmail?.Trim() ?? string.Empty;
        app.TechnicalContactPhone = string.IsNullOrWhiteSpace(input.TechnicalContactPhone) ? null : input.TechnicalContactPhone.Trim();
        app.StartUrl = record.StartUrl;
        app.RedirectUris = [.. record.RedirectUris];
        app.WebhookUrl = record.WebhookUrl;
        app.WebhookAllowedHosts = [.. record.WebhookAllowedHosts];
        app.RequiresPairing = input.RequiresPairing;
        app.AllowedScopes = [.. record.AllowedScopes];
        app.EventTypes = [.. record.EventTypes];
    }

    private static PartnerAppInput InputOf(PartnerApp app) => new(app.ClientId, app.Name, app.Description, app.TechnicalContactName, app.TechnicalContactEmail,
        app.TechnicalContactPhone, app.StartUrl, app.RedirectUris, app.WebhookUrl, app.RequiresPairing, app.AllowedScopes, app.EventTypes);

    /// <summary>Campos do cadastro para a auditoria (nunca o logo).</summary>
    private static Dictionary<string, object?> Snapshot(PartnerApp app) => new(StringComparer.Ordinal)
    {
        ["name"] = app.Name,
        ["description"] = app.Description,
        ["technicalContactName"] = app.TechnicalContactName,
        ["technicalContactEmail"] = app.TechnicalContactEmail,
        ["technicalContactPhone"] = app.TechnicalContactPhone,
        ["startUrl"] = app.StartUrl,
        ["redirectUris"] = app.RedirectUris,
        ["webhookUrl"] = app.WebhookUrl,
        ["requiresPairing"] = app.RequiresPairing,
        ["allowedScopes"] = app.AllowedScopes,
        ["eventTypes"] = app.EventTypes,
    };

    private static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);

    private async Task<PartnerAppDetail> DetailAsync(PartnerApp app, CancellationToken cancellationToken)
    {
        var fresh = await Db.PartnerApps.AsNoTracking().FirstAsync(a => a.Id == app.Id, cancellationToken);
        var now = support.Now;
        var live = await Db.PartnerAppSecrets.AsNoTracking().Where(s => s.PartnerAppId == app.Id && s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
            .Select(s => s.Environment).Distinct().ToListAsync(cancellationToken);
        var releases = await Db.TenantPartnerApps.CountAsync(r => r.PartnerAppId == app.Id, cancellationToken);
        var context = await support.ValidationContextAsync(cancellationToken);
        var problems = PartnerAppRules.Validate(RecordOf(fresh.ClientId, InputOf(fresh)) with { Status = AppStatus.Draft }, context);
        return new PartnerAppDetail(fresh.Id, fresh.ClientId, fresh.Name, fresh.Description, fresh.Logo != null, fresh.TechnicalContactName, fresh.TechnicalContactEmail,
            fresh.TechnicalContactPhone, fresh.StartUrl, fresh.RedirectUris, fresh.WebhookUrl, fresh.RequiresPairing, fresh.AllowedScopes, fresh.EventTypes,
            fresh.Status.ToString(), fresh.StatusReason, fresh.StatusChangedAt, await support.AdminEmailAsync(fresh.StatusChangedByAdminId, cancellationToken),
            fresh.EverPromoted, fresh.Version, PartnerAppLifecycle.NextStep(fresh.Status)?.ToString(), problems,
            live.Contains(PartnerAppEnvironment.Test), live.Contains(PartnerAppEnvironment.Production), releases, fresh.CreatedAt);
    }
}
