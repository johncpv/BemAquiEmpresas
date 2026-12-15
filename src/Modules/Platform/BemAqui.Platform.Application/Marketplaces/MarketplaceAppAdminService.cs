using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Uma linha da lista de aplicativos de canal: o segredo nunca volta, só "configurado" e a data (CA 3).</summary>
public sealed record MarketplaceAppRow(
    string Channel,
    string ChannelName,
    bool ConnectorRegistered,
    bool ConnectorSupportsPkce,
    string ClientId,
    string RedirectUri,
    string SuggestedRedirectUri,
    string Status,
    bool SecretConfigured,
    DateTimeOffset? SecretUpdatedAt,
    string? PkceExceptionReason,
    int? MaxAccessLifetimeSeconds,
    int? MaxRefreshLifetimeSeconds,
    DateTimeOffset? UpdatedAt,
    uint Version,
    string? PauseReason = null,
    DateTimeOffset? PausedAt = null,
    DateTimeOffset? PreviousSecretUntil = null);

/// <summary>"Salvar aplicativo" (CA 3). <c>Secret</c> vazio mantém o segredo gravado; <c>Version</c> é a lida pela tela (0 para cadastro novo).</summary>
public sealed record MarketplaceAppInput(
    string? ClientId,
    string? Secret,
    string? RedirectUri,
    string? Status,
    string? PkceExceptionReason,
    int? MaxAccessLifetimeSeconds,
    int? MaxRefreshLifetimeSeconds,
    string? TotpCode,
    uint Version);

/// <summary>O que a tela de "Liberar vendedor" mostra (CA 19): só canal, vendedor, empresa atual e desde quando.</summary>
public sealed record MarketplaceSellerLookup(string Channel, string SellerId, string TenantKey, string TenantName, DateTimeOffset Since);

/// <summary>Resultado de "Liberar vendedor": a entrada foi solta; <c>AccountReleased</c> diz se a conta antiga já foi desconectada no pedido (senão, o job conclui).</summary>
public sealed record MarketplaceSellerReleaseResult(bool AccountReleased);

/// <summary>Argumentos do job que conclui a liberação no tenant: só ids e o instante. Nunca motivo.</summary>
public sealed record MarketplaceSellerReleasedArgs(string Channel, string SellerId, Guid AccountId, DateTimeOffset At);

/// <summary>
/// Plataforma → Canais de venda (MKT-00b1 CA 3, 10 e 19): cadastro do aplicativo do ERP em cada canal e "Liberar vendedor" preso no índice. Toda gravação pede
/// o 2FA no ato do super admin e é auditada no catálogo, sem o segredo (só "segredo trocado"). O motivo da liberação fica só na auditoria do catálogo.
/// </summary>
public sealed class MarketplaceAppAdminService(
    IMarketplaceCatalogDb db,
    PlatformAuthService auth,
    ISecretProtector secrets,
    IMarketplaceChannelInfo channels,
    ITenantScopeFactory scopes,
    IBackgroundJobClient jobs,
    IOptions<MarketplacePlatformOptions> options,
    TimeProvider clock)
{
    public const string SaveAction = "marketplace_app.save";
    public const string ReleaseAction = "marketplace_seller.release";

    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Aplicativo de canal não encontrado.");

    public static Error SellerNotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Nenhuma empresa tem este vendedor ativo neste canal.");

    /// <summary>Teto da desconexão no tenant dentro do pedido; passado, o job conclui.</summary>
    public static readonly TimeSpan ReleaseLimit = TimeSpan.FromSeconds(10);

    public async Task<IReadOnlyList<MarketplaceAppRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var apps = await db.MarketplaceApps.AsNoTracking().OrderBy(a => a.Channel).ToListAsync(cancellationToken);
        return apps.Select(Row).ToList();
    }

    public MarketplaceAppRow Row(MarketplaceApp a)
    {
        ArgumentNullException.ThrowIfNull(a);
        return new MarketplaceAppRow(a.Channel, channels.NameOf(a.Channel), channels.IsRegistered(a.Channel), channels.SupportsPkce(a.Channel), a.ClientId, a.RedirectUri,
            SuggestedRedirect(a.Channel), a.Status.ToString(), a.CredentialsCipher is not null, a.CredentialsUpdatedAt, a.PkceExceptionReason, a.MaxAccessLifetimeSeconds,
            a.MaxRefreshLifetimeSeconds, a.UpdatedAt, a.Version, a.PausedAt is null ? null : a.PauseReason, a.PausedAt,
            a.PreviousCredentialsCipher is not null && a.PreviousCredentialsExpiresAt > clock.GetUtcNow() ? a.PreviousCredentialsExpiresAt : null);
    }

    public const string RotateAction = "marketplace_app.rotate_secret";
    public const string CompleteRotationAction = "marketplace_app.complete_rotation";
    public const string ResumeAction = "marketplace_app.resume";

    /// <summary>
    /// "Trocar segredo" (MKT-00b2 CA 12): o segredo atual passa a anterior (vale junto até o prazo configurado) e o novo vira o atual. As chamadas usam o novo
    /// e, diante de erro do aplicativo, repetem uma vez com o anterior. 2FA no ato; auditado sem o segredo.
    /// </summary>
    public async Task<Result<MarketplaceAppRow>> RotateSecretAsync(Guid adminId, string channel, string? secret, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var app = MarketplaceAppRules.IsChannel(channel) ? await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken) : null;
        if (app is null)
        {
            return NotFound;
        }

        if (!MarketplaceAppRules.IsSecret(secret))
        {
            return Error.Validation(Error.Codes.Validation, "Confira o segredo novo.", new Dictionary<string, string[]> { ["secret"] = ["O segredo deve ter de 8 a 512 caracteres, sem espaços."] });
        }

        if (app.CredentialsCipher is null)
        {
            return Error.Conflict("marketplace_app_no_secret", "Este aplicativo ainda não tem segredo. Use \"Editar\" para informar o primeiro.");
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, RotateAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var now = clock.GetUtcNow();
        app.PreviousCredentialsCipher = app.CredentialsCipher;
        app.PreviousCredentialsExpiresAt = now + TimeSpan.FromHours(Math.Max(1, options.Value.SecretOverlapHours));
        app.CredentialsCipher = secrets.Protect(SecretScope.Platform, SecretKind.MarketplaceAppCredentials, app.Id, new Secret(secret!));
        app.CredentialsUpdatedAt = now;
        app.UpdatedAt = now;
        app.UpdatedByAdminId = adminId;
        Audit("MarketplaceApp", channel, "MarketplaceAppSecretRotated", adminId, ip, new { channel, previousValidUntil = app.PreviousCredentialsExpiresAt });
        return await CommitAsync(app, null, cancellationToken);
    }

    /// <summary>"Concluir a troca" (CA 12): apaga o segredo anterior. 2FA no ato; auditado.</summary>
    public async Task<Result<MarketplaceAppRow>> CompleteRotationAsync(Guid adminId, string channel, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var app = MarketplaceAppRules.IsChannel(channel) ? await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken) : null;
        if (app is null)
        {
            return NotFound;
        }

        if (app.PreviousCredentialsCipher is null)
        {
            return Error.Conflict("marketplace_app_no_rotation", "Não há troca de segredo em andamento.");
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, CompleteRotationAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        app.PreviousCredentialsCipher = null;
        app.PreviousCredentialsExpiresAt = null;
        app.UpdatedAt = clock.GetUtcNow();
        app.UpdatedByAdminId = adminId;
        Audit("MarketplaceApp", channel, "MarketplaceAppSecretRotationCompleted", adminId, ip, new { channel });
        return await CommitAsync(app, null, cancellationToken);
    }

    /// <summary>
    /// "Retomar" (MKT-00b2 CA 10 e 11): tira a pausa da plataforma e a pausa temporária do aplicativo e zera as contagens de recusa e do disjuntor. As contas que
    /// ficaram em "Acesso vencido" na janela são conferidas uma a uma (o alerta lista); nenhuma volta sozinha. 2FA no ato; auditado.
    /// </summary>
    public async Task<Result<MarketplaceAppRow>> ResumeAppAsync(Guid adminId, string channel, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var app = MarketplaceAppRules.IsChannel(channel) ? await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken) : null;
        if (app is null)
        {
            return NotFound;
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, ResumeAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var reason = app.PauseReason;
        app.PausedAt = null;
        app.PauseReason = null;
        app.UpdatedAt = clock.GetUtcNow();
        app.UpdatedByAdminId = adminId;
        var control = MarketplaceAppQuota.ControlWindow;
        Audit("MarketplaceApp", channel, "MarketplaceAppResumed", adminId, ip, new { channel, previousReason = reason });
        return await CommitAsync(app, async ct =>
        {
            await db.MarketplaceAppQuotas.Where(q => q.Channel == channel && q.WindowStart == control)
                .ExecuteUpdateAsync(u => u.SetProperty(q => q.PausedUntil, (DateTimeOffset?)null).SetProperty(q => q.PauseLevel, 0), ct);
            await db.MarketplaceAppRefusals.Where(r => r.Channel == channel).ExecuteDeleteAsync(ct);
            await db.MarketplaceAccountFailures.Where(r => r.Channel == channel).ExecuteDeleteAsync(ct);
        }, cancellationToken);
    }

    /// <summary>
    /// Grava a troca do segredo, a conclusão ou a retomada numa transação: o aplicativo, as limpezas do catálogo e a auditoria juntos. Uma pausa ou outra edição
    /// concorrente muda a versão do aplicativo: conflito vira 409, nada é gravado (revisão de segurança do PR #364, item 11).
    /// </summary>
    private async Task<Result<MarketplaceAppRow>> CommitAsync(MarketplaceApp app, Func<CancellationToken, Task>? bulk, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (bulk is not null)
            {
                await bulk(cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Row(app);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Error.Conflict("concurrency_conflict", "O aplicativo mudou enquanto você confirmava. Recarregue a página e tente de novo.");
        }
    }

    /// <summary>A URL de retorno esperada para o canal (propositivo: o formulário já vem com ela).</summary>
    public string SuggestedRedirect(string channel) => "https://" + options.Value.IntegrationsHost + "/oauth/" + channel + "/callback";

    /// <summary>
    /// "Salvar aplicativo" (CA 3 e 10): cria ou edita. Confere tudo antes de pedir o 2FA (erro de digitação não gasta código); o segredo é cifrado com o id do
    /// aplicativo como item e nunca volta. Ativar exige conector registrado e, sem PKCE no conector, a exceção com o motivo.
    /// </summary>
    public async Task<Result<MarketplaceAppRow>> SaveAsync(Guid adminId, string channel, MarketplaceAppInput input, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!MarketplaceAppRules.IsChannel(channel))
        {
            return NotFound;
        }

        var app = await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken);
        if (app is not null && app.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "O aplicativo mudou desde que você abriu. Recarregue.");
        }

        var fields = new Dictionary<string, string[]>();
        var clientId = input.ClientId?.Trim() ?? string.Empty;
        if (!MarketplaceAppRules.IsClientId(clientId))
        {
            fields["clientId"] = ["Informe o client_id do aplicativo, com até 80 letras, números, ponto, hífen ou sublinhado."];
        }

        var secret = string.IsNullOrEmpty(input.Secret) ? null : input.Secret;
        if (secret is not null && !MarketplaceAppRules.IsSecret(secret))
        {
            fields["secret"] = ["O segredo deve ter de 8 a 512 caracteres, sem espaços."];
        }

        var redirect = input.RedirectUri?.Trim() ?? string.Empty;
        if (!MarketplaceAppRules.IsRedirectUri(redirect, channel, options.Value.IntegrationsHost))
        {
            fields["redirectUri"] = ["Use " + SuggestedRedirect(channel) + ". A URL de retorno precisa ser https e do host de integrações da plataforma."];
        }

        if (!Enum.TryParse<MarketplaceAppStatus>(input.Status, ignoreCase: false, out var status) || !Enum.IsDefined(status))
        {
            fields["status"] = ["Escolha a situação do aplicativo."];
        }

        var reason = string.IsNullOrWhiteSpace(input.PkceExceptionReason) ? null : input.PkceExceptionReason.Trim();
        if (reason is not null && !MarketplaceAppRules.IsReason(reason))
        {
            fields["pkceExceptionReason"] = ["Escreva o motivo da exceção com 10 a 300 caracteres."];
        }

        if (!MarketplaceAppRules.IsLifetime(input.MaxAccessLifetimeSeconds) || !MarketplaceAppRules.IsLifetime(input.MaxRefreshLifetimeSeconds))
        {
            fields["limits"] = ["Os tetos de validade vão de 60 segundos a 400 dias."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira o cadastro do aplicativo.", fields);
        }

        var refusal = MarketplaceAppRules.ActivationRefusal(status, channels.IsRegistered(channel), channels.SupportsPkce(channel), reason,
            secret is not null || app?.CredentialsCipher is not null, clientId.Length > 0);
        if (refusal is not null)
        {
            return Error.Validation("marketplace_app_not_ready", refusal, new Dictionary<string, string[]> { ["status"] = [refusal] });
        }

        if ((await auth.VerifyStepUpAsync(adminId, input.TotpCode, SaveAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var now = clock.GetUtcNow();
        var created = app is null;
        app ??= new MarketplaceApp { Channel = channel, CreatedAt = now };
        var before = Snapshot(app);
        app.ClientId = clientId;
        app.RedirectUri = redirect;
        app.Status = status;
        app.MaxAccessLifetimeSeconds = input.MaxAccessLifetimeSeconds;
        app.MaxRefreshLifetimeSeconds = input.MaxRefreshLifetimeSeconds;
        if (reason != app.PkceExceptionReason)
        {
            app.PkceExceptionReason = reason;
            app.PkceExceptionAt = reason is null ? null : now;
            app.PkceExceptionByAdminId = reason is null ? null : adminId;
        }

        if (secret is not null)
        {
            app.CredentialsCipher = secrets.Protect(SecretScope.Platform, SecretKind.MarketplaceAppCredentials, app.Id, new Secret(secret));
            app.CredentialsUpdatedAt = now;
        }

        app.UpdatedAt = now;
        app.UpdatedByAdminId = adminId;
        if (created)
        {
            db.MarketplaceApps.Add(app);
        }

        Audit("MarketplaceApp", channel, created ? "MarketplaceAppCreated" : "MarketplaceAppUpdated", adminId, ip,
            new { channel, before = created ? null : before, after = Snapshot(app), secretChanged = secret is not null });
        await db.SaveChangesAsync(cancellationToken);
        return Row(app);
    }

    /// <summary>"Liberar vendedor" (CA 19), passo 1: quem está com o vendedor. Só canal, vendedor, empresa atual e desde quando.</summary>
    public async Task<Result<MarketplaceSellerLookup>> LookupSellerAsync(string? channel, string? sellerId, CancellationToken cancellationToken = default)
    {
        if (!MarketplaceAppRules.IsChannel(channel) || !MarketplaceAppRules.IsSellerId(sellerId))
        {
            return SellerNotFound;
        }

        var found = await (from s in db.MarketplaceSellerIndex.AsNoTracking()
                           join t in db.Tenants.AsNoTracking() on s.TenantId equals t.Id
                           where s.Channel == channel && s.SellerId == sellerId && s.Status == MarketplaceSellerStatus.Active
                           select new MarketplaceSellerLookup(s.Channel, s.SellerId, t.Key, t.TradeName ?? t.LegalName, s.UpdatedAt)).FirstOrDefaultAsync(cancellationToken);
        return found is null ? SellerNotFound : found;
    }

    /// <summary>
    /// "Liberar vendedor" (CA 19): 2FA no ato e motivo obrigatório. Solta a entrada do índice, audita no catálogo (com o motivo) e, no tenant, a conta antiga vai a
    /// <c>Disconnected</c> com o token apagado e os Proprietários são avisados. O job é agendado antes da tentativa no pedido, como segunda tentativa.
    /// </summary>
    public async Task<Result<MarketplaceSellerReleaseResult>> ReleaseSellerAsync(Guid adminId, string? channel, string? sellerId, string? reason, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var text = reason?.Trim();
        if (!MarketplaceAppRules.IsReason(text))
        {
            return Error.Validation(Error.Codes.Validation, "Escreva o motivo da liberação com 10 a 300 caracteres.",
                new Dictionary<string, string[]> { ["reason"] = ["Escreva o motivo da liberação com 10 a 300 caracteres."] });
        }

        if (!MarketplaceAppRules.IsChannel(channel) || !MarketplaceAppRules.IsSellerId(sellerId))
        {
            return SellerNotFound;
        }

        var entry = await db.MarketplaceSellerIndex.FirstOrDefaultAsync(s => s.Channel == channel && s.SellerId == sellerId && s.Status == MarketplaceSellerStatus.Active, cancellationToken);
        if (entry is null)
        {
            return SellerNotFound;
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, ReleaseAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var now = clock.GetUtcNow();
        entry.Status = MarketplaceSellerStatus.Inactive;
        entry.UpdatedAt = now;
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == entry.TenantId, cancellationToken);
        Audit("MarketplaceSeller", channel + ":" + sellerId, "MarketplaceSellerReleased", adminId, ip,
            new { channel, sellerId, tenant = tenant.Key, account = entry.AccountId, reason = text });
        await db.SaveChangesAsync(cancellationToken);

        var args = new MarketplaceSellerReleasedArgs(entry.Channel, entry.SellerId, entry.AccountId, now);
        jobs.Create<MarketplaceSellerReleasedJob>(j => j.ExecuteAsync(entry.TenantId, args, CancellationToken.None), new ScheduledState(TimeSpan.FromMinutes(1)));
        var released = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ReleaseLimit);
            await using var scope = await scopes.CreateScopeAsync(new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active), limit.Token);
            released = await scope.ServiceProvider.GetRequiredService<IMarketplaceTenantOps>().ReleaseAccountAsync(entry.AccountId, entry.Channel, entry.SellerId, now, limit.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // O índice já está solto; a desconexão no tenant é idempotente e o job agendado conclui.
        }

        return new MarketplaceSellerReleaseResult(released);
    }

    private static object Snapshot(MarketplaceApp a) => new
    {
        clientId = a.ClientId,
        redirectUri = a.RedirectUri,
        status = a.Status.ToString(),
        pkceExceptionReason = a.PkceExceptionReason,
        maxAccessLifetimeSeconds = a.MaxAccessLifetimeSeconds,
        maxRefreshLifetimeSeconds = a.MaxRefreshLifetimeSeconds,
    };

    private void Audit(string entity, string entityId, string action, Guid adminId, string? ip, object details) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = entity,
            EntityId = entityId.Length > 64 ? entityId[..64] : entityId,
            Action = action,
            UserId = adminId,
            At = clock.GetUtcNow(),
            Ip = ip,
            Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(details),
        });
}
