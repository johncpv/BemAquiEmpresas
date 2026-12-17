using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Começo da conexão e consentimento (INT-01 CA 1 a 10). A conexão começa no ERP (intenção de 10 min, uso único, da mesma pessoa); o pedido do
/// aplicativo é conferido antes de qualquer redirecionamento (cliente, URI exata e PKCE S256); só então os erros OAuth voltam ao aplicativo com o
/// <c>state</c>. O consentimento exige 2FA de novo e consome a intenção na mesma transação do código.
/// </summary>
public sealed class OAuthAuthorizeService(
    IIdentityDb db,
    IAppDefinitions apps,
    IPermissionService permissions,
    IStepUpTwoFactor stepUp,
    ITenantBranding branding,
    AppConnectionLifecycle lifecycle,
    TenantContextHolder tenant,
    TimeProvider clock)
{
    public const string AppNotReleasedCode = "app_not_released";
    public const string AppNotReleasedMessage = "Este aplicativo não está liberado para a sua empresa. Fale com o suporte do BemAqui.";

    public const string IntentInvalidCode = "connect_intent_invalid";
    public const string IntentInvalidMessage = "Este pedido de conexão não foi iniciado por você neste ERP.";
    public const string IntentUsedCode = "connect_intent_used";
    public const string IntentUsedMessage = "Este pedido de conexão já foi usado. Comece de novo em Integrações → Conecta.";
    public const string PartnerEditForbiddenMessage = "Só o Proprietário pode conectar ou desconectar um aplicativo.";

    /// <summary>A mesma frase de <see cref="IntentUsedMessage"/> com o nome do aplicativo da definição (INT-06b CA 11); no Conecta sai idêntica.</summary>
    public static string IntentUsedMessageFor(string appName) => "Este pedido de conexão já foi usado. Comece de novo em Integrações → " + appName + ".";

    public const string InvalidCodeMessage = "Código incorreto. Confira no aplicativo autenticador e tente de novo.";
    public const string EnrollMessage = "Para conectar, ative a verificação em duas etapas.";

    public static string NotConfiguredMessage(string appName) => "A conexão com o " + appName + " não está configurada neste ambiente. Fale com o suporte do BemAqui.";

    public const string PairingInvalidMessage = "Código de pareamento inválido. Confira no Conecta: são 8 letras e números, como ABCD-2345.";
    public const string PairingRequiredMessage = "Informe o código de pareamento gerado no Conecta.";

    /// <summary>
    /// INT-06b CA 8: conectar, conferir, autorizar e recusar um aplicativo que exige o módulo <c>partner_apps</c> pede também <c>partner_apps.edit</c>, além do
    /// <c>settings.edit</c> da rota (a rota é a mesma do Conecta, que segue só com <c>settings.edit</c>). Null = pode.
    /// </summary>
    public async Task<Error?> CheckPartnerEditAsync(AppDefinition? definition, Guid userId, CancellationToken cancellationToken = default)
    {
        // Aplicativo desconhecido ou não disponível (não liberado, fora de Homologado) passa sem conferir a permissão: o fluxo recusa os dois com a mesma resposta (sem enumerar client_id).
        if (definition is null || !string.Equals(definition.RequiredModule, ModuleCatalog.PartnerAppsCode, StringComparison.Ordinal) || !PartnerAppRules.IsAvailable(definition, tenant.Resolved))
        {
            return null;
        }

        return (await permissions.GetAsync(userId, cancellationToken)).Has("partner_apps.edit") ? null : Error.Forbidden(Error.Codes.Forbidden, PartnerEditForbiddenMessage);
    }

    /// <summary>
    /// "Conectar" (CA 1): cria a intenção e devolve o endereço do Conecta com o host do tenant e o valor opaco. INT-04 CA 9: o código de pareamento do
    /// Conecta vai como <c>pairing=</c>; é obrigatório quando não há conexão ativa ou suspensa (em "Autorizar de novo" o Conecta já conhece a conta).
    /// </summary>
    public async Task<Result<ConnectStart>> StartAsync(Guid userId, string host, string? pairingCode = null, string? clientId = null, CancellationToken cancellationToken = default)
    {
        // Sem clientId o padrão é o Conecta (INT-06a-1 CA 5); aplicativo desconhecido responde como o não liberado (não enumera client_id).
        var definition = apps.Find(clientId ?? apps.Conecta.ClientId);
        if (definition is null)
        {
            return Error.Forbidden(AppNotReleasedCode, AppNotReleasedMessage);
        }

        // INT-06a-2 CA 7 e 13: parceiro não liberado para o tenant (ou fora de Homologado) não começa conexão, e a linha do aplicativo não nasce.
        if (!PartnerAppRules.IsAvailable(definition, tenant.Resolved))
        {
            return Error.Forbidden(AppNotReleasedCode, AppNotReleasedMessage);
        }

        if (await CheckPartnerEditAsync(definition, userId, cancellationToken) is { } notAllowed)
        {
            return notAllowed;
        }

        if (string.IsNullOrWhiteSpace(definition.StartUrl) || !Uri.TryCreate(definition.StartUrl, UriKind.Absolute, out _))
        {
            return Error.Unavailable("conecta_not_configured", NotConfiguredMessage(definition.Name));
        }

        // CA 8: a linha do parceiro nasce aqui, só no "Conectar".
        var app = await EnsureAppAsync(definition, cancellationToken);
        string? pairing = null;
        if (!string.IsNullOrWhiteSpace(pairingCode))
        {
            pairing = OAuthRules.NormalizePairing(pairingCode);
            if (pairing is null)
            {
                return Error.Validation("pairing_code_invalid", PairingInvalidMessage, new Dictionary<string, string[]> { ["pairingCode"] = [PairingInvalidMessage] });
            }
        }
        else if (definition.RequiresPairing && !await db.AppConnections.AnyAsync(c => c.AppId == app.Id && c.Status != AppConnectionStatus.Revoked, cancellationToken))
        {
            return Error.Validation("pairing_code_required", PairingRequiredMessage, new Dictionary<string, string[]> { ["pairingCode"] = [PairingRequiredMessage] });
        }

        var intent = OpaqueToken.New();
        var now = clock.GetUtcNow();
        db.AppConnectIntents.Add(new AppConnectIntent
        {
            IntentHash = OpaqueToken.Hash(intent), UserId = userId, AppId = app.Id, CreatedAt = now, ExpiresAt = now + AppConnectIntent.Lifetime,
        });
        await db.SaveChangesAsync(cancellationToken);
        List<KeyValuePair<string, string?>> query = [new("erp", host), new("intent", intent)];
        if (pairing is not null)
        {
            query.Add(new("pairing", pairing));
        }

        return new ConnectStart(OAuthRules.AppendQuery(definition.StartUrl, query));
    }

    /// <summary>Confere o pedido e monta a tela (CA 3 a 6). No primeiro pedido válido, amarra a intenção a ele.</summary>
    public async Task<AuthorizeInspection> InspectAsync(AuthorizeRequest request, Guid userId, string host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var check = await CheckAsync(request, userId, host, consent: false, cancellationToken);
        if (check.Inspection is { } done)
        {
            return done;
        }

        var notHeld = check.Grant!.NotHeld.Select(View).ToList();
        var tenant = (await branding.GetAsync(cancellationToken)).Name;
        return new AuthorizeInspection(AuthorizeInspection.Consent, null, null, null, check.Definition!.Name, Label(request.AccountLabel), tenant,
            check.Grant.Granted.Select(View).ToList(), notHeld, check.Definition.SettingsPath);
    }

    /// <summary>"Autorizar" (CA 7 e 9): 2FA de novo, intenção usada na mesma transação do código, e o retorno ao aplicativo com <c>code</c>, <c>state</c> e <c>iss</c>.</summary>
    public async Task<Result<AuthorizeRedirect>> ConsentAsync(AuthorizeConsentInput input, Guid userId, string host, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var request = input.Request;
        if (await CheckPartnerEditAsync(apps.Find(request.ClientId), userId, cancellationToken) is { } notAllowed)
        {
            return notAllowed;
        }

        var check = await CheckAsync(request, userId, host, consent: true, cancellationToken);
        if (check.Inspection is { } done)
        {
            return done.Outcome == AuthorizeInspection.Redirect
                ? new AuthorizeRedirect(done.RedirectTo!)
                : new Error(done.ErrorCode ?? IntentInvalidCode, done.Message ?? IntentInvalidMessage, done.ErrorCode == IntentUsedCode ? ErrorType.Conflict : ErrorType.Validation);
        }

        var enrolled = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.TotpEnabled, cancellationToken);
        if (!enrolled)
        {
            return Error.Forbidden(RecentTwoFactorEndpoints.Code, EnrollMessage) with { Data = new Dictionary<string, object?> { ["enrolled"] = false } };
        }

        if (!await stepUp.VerifyAsync(userId, input.Code, cancellationToken))
        {
            return Error.Validation("auth.2fa_invalid_code", InvalidCodeMessage, new Dictionary<string, string[]> { ["code"] = [InvalidCodeMessage] });
        }

        var now = clock.GetUtcNow();
        var code = OpaqueToken.New();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var intentId = check.Intent!.Id;
        var used = await db.AppConnectIntents.Where(i => i.Id == intentId && i.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAt, now), cancellationToken);
        if (used == 0)
        {
            return Error.Conflict(IntentUsedCode, IntentUsedMessageFor(check.Definition!.Name));
        }

        db.AppAuthorizationCodes.Add(new AppAuthorizationCode
        {
            CodeHash = OpaqueToken.Hash(code), AppId = check.App!.Id, UserId = userId, RedirectUri = request.RedirectUri!, CodeChallenge = request.CodeChallenge!,
            Scopes = [.. check.Grant!.Granted], AccountLabel = Label(request.AccountLabel), CreatedAt = now, ExpiresAt = now + AppAuthorizationCode.Lifetime,
        });
        // Prova do consentimento (LGPD): quem, quando, IP e escopos; nunca o código.
        lifecycle.Audit(check.App.Id, "AppConsentGranted", userId, new { app = check.Definition!.ClientId, scopes = check.Grant.Granted, notHeld = check.Grant.NotHeld, account = Label(request.AccountLabel) }, ip, nameof(ConnectedApp));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AuthorizeRedirect(OAuthRules.AppendQuery(request.RedirectUri!, [new("code", code), new("state", request.State), new("iss", Issuer(host))]));
    }

    /// <summary>"Cancelar" (CA 10): consome a intenção, audita a recusa e volta ao aplicativo com <c>access_denied</c>.</summary>
    public async Task<Result<AuthorizeRedirect>> DenyAsync(AuthorizeRequest request, Guid userId, string host, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await CheckPartnerEditAsync(apps.Find(request.ClientId), userId, cancellationToken) is { } notAllowed)
        {
            return notAllowed;
        }

        var check = await CheckAsync(request, userId, host, consent: true, cancellationToken);
        if (check.Inspection is { Outcome: AuthorizeInspection.Error } done)
        {
            return new Error(done.ErrorCode ?? IntentInvalidCode, done.Message ?? IntentInvalidMessage, ErrorType.Validation);
        }

        if (check.Intent is { } intent)
        {
            intent.MarkUsed(clock.GetUtcNow());
        }

        lifecycle.Audit(check.App!.Id, "AppConsentDenied", userId, new { app = check.Definition!.ClientId }, ip, nameof(ConnectedApp));
        await db.SaveChangesAsync(cancellationToken);
        return new AuthorizeRedirect(ErrorRedirect(request, host, "access_denied"));
    }

    private sealed record Check(AuthorizeInspection? Inspection, ConnectedApp? App, AppConnectIntent? Intent, AppScopeGrant? Grant, AppDefinition? Definition = null);

    private async Task<Check> CheckAsync(AuthorizeRequest request, Guid userId, string host, bool consent, CancellationToken cancellationToken)
    {
        // CA 3: cliente, URI exata e PKCE errados ficam no ERP; nunca redirecionam para um endereço não conferido.
        if (apps.Find(request.ClientId) is not { } definition)
        {
            return Local(AppNotReleasedCode, AppNotReleasedMessage);
        }

        if (!PartnerAppRules.IsAvailable(definition, tenant.Resolved))
        {
            return Local(AppNotReleasedCode, AppNotReleasedMessage);
        }

        if (!OAuthRules.RedirectMatches(request.RedirectUri, definition.RedirectUris.Where(u => u.StartsWith("https://", StringComparison.Ordinal))))
        {
            return Local("invalid_redirect_uri", "O endereço de retorno do aplicativo não confere com o cadastrado. Nada foi enviado ao aplicativo.", definition);
        }

        if (!string.Equals(request.CodeChallengeMethod, "S256", StringComparison.Ordinal) || !OAuthRules.IsValidChallenge(request.CodeChallenge))
        {
            return Local("invalid_request", "O pedido do aplicativo veio incompleto ou fora do padrão de segurança. Comece de novo pelo ERP.", definition);
        }

        // CA 4 e 5: a intenção é desta pessoa, deste aplicativo, válida, não usada e amarrada ao mesmo pedido. A linha do parceiro só existe depois do
        // "Conectar" (INT-06a-2 CA 8): sem ela, não há intenção.
        var app = await FindAppAsync(definition, cancellationToken);
        if (app is null)
        {
            return Local(IntentInvalidCode, IntentInvalidMessage, definition);
        }

        var now = clock.GetUtcNow();
        var intentHash = string.IsNullOrEmpty(request.Intent) ? null : OpaqueToken.Hash(request.Intent);
        var intent = intentHash is null
            ? null
            : await db.AppConnectIntents.FirstOrDefaultAsync(i => i.IntentHash == intentHash, cancellationToken);
        if (intent is null || intent.UserId != userId || intent.AppId != app.Id || intent.ExpiresAt <= now)
        {
            return Local(IntentInvalidCode, IntentInvalidMessage, definition);
        }

        if (intent.UsedAt is not null)
        {
            return Local(consent ? IntentUsedCode : IntentInvalidCode, consent ? IntentUsedMessageFor(definition.Name) : IntentInvalidMessage, definition);
        }

        var binding = OAuthRules.BindingHash(request.State, request.CodeChallenge, request.RedirectUri);
        if (consent ? !string.Equals(intent.RequestBindingHash, binding, StringComparison.Ordinal) : !intent.Bind(binding))
        {
            return Local(IntentInvalidCode, IntentInvalidMessage, definition);
        }

        if (!consent)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        if (!string.Equals(request.ResponseType, "code", StringComparison.Ordinal))
        {
            return new Check(Redirected(request, host, "unsupported_response_type", definition), app, intent, null, definition);
        }

        var effective = await permissions.GetAsync(userId, cancellationToken);
        var grant = ConnectedAppScopes.Compute(ConnectedAppScopes.Parse(request.Scope), definition.AllowedScopes.ToList(), effective.Has);
        if (grant.Unknown.Count > 0 || grant.Granted.Count + grant.NotHeld.Count == 0)
        {
            return new Check(Redirected(request, host, "invalid_scope", definition), app, intent, grant, definition);
        }

        // CA 9: concessão vazia (a pessoa não tem nada do que foi pedido) volta como access_denied.
        return grant.Granted.Count == 0 ? new Check(Redirected(request, host, "access_denied", definition), app, intent, grant, definition) : new Check(null, app, intent, grant, definition);
    }

    /// <summary>
    /// Erro no ERP. Com a definição (aplicativo conhecido <b>e</b> liberado para o tenant), leva o nome e a tela dele para o texto e o link da tela de consentimento
    /// (INT-06b CA 11); cliente desconhecido ou não liberado não revela nome nenhum.
    /// </summary>
    private static Check Local(string code, string message, AppDefinition? definition = null) =>
        new(new AuthorizeInspection(AuthorizeInspection.Error, code, message, null, definition?.Name, null, null, [], [], definition?.SettingsPath), null, null, null);

    private static AuthorizeInspection Redirected(AuthorizeRequest request, string host, string error, AppDefinition definition) =>
        new(AuthorizeInspection.Redirect, error, null, ErrorRedirect(request, host, error), definition.Name, null, null, [], [], definition.SettingsPath);

    private static string ErrorRedirect(AuthorizeRequest request, string host, string error) =>
        OAuthRules.AppendQuery(request.RedirectUri!, [new("error", error), new("state", request.State), new("iss", Issuer(host))]);

    public static string Issuer(string host) => "https://" + host;

    private static AppScopeView View(string scope) => new(scope, ConnectedAppScopes.Text(scope));

    private static string? Label(string? accountLabel)
    {
        var text = accountLabel?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > AppConnection.MaxAccountLabelLength ? text[..AppConnection.MaxAccountLabelLength] : text;
    }

    /// <summary>A linha do aplicativo nasce pelo seeder; se faltar (tenant antigo antes do deploy), nasce aqui.</summary>
    public Task<ConnectedApp> EnsureAppAsync(CancellationToken cancellationToken) => EnsureAppAsync(apps.Conecta, cancellationToken);

    /// <summary>
    /// Linha do aplicativo sem criar a do parceiro (INT-06a-2 CA 7 e 8): o Conecta continua nascendo sob demanda como hoje; o parceiro só tem linha depois
    /// do "Conectar".
    /// </summary>
    public async Task<ConnectedApp?> FindAppAsync(AppDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return string.Equals(definition.ClientId, apps.Conecta.ClientId, StringComparison.Ordinal)
            ? await EnsureAppAsync(definition, cancellationToken)
            : await db.ConnectedApps.FirstOrDefaultAsync(a => a.ClientId == definition.ClientId, cancellationToken);
    }

    /// <summary>Linha do aplicativo só para leitura (GET nunca grava): sem a linha, devolve null, inclusive para o Conecta.</summary>
    public Task<ConnectedApp?> PeekAppAsync(AppDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return db.ConnectedApps.AsNoTracking().FirstOrDefaultAsync(a => a.ClientId == definition.ClientId, cancellationToken);
    }

    public async Task<ConnectedApp> EnsureAppAsync(AppDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var app = await db.ConnectedApps.FirstOrDefaultAsync(a => a.ClientId == definition.ClientId, cancellationToken);
        if (app is null)
        {
            app = new ConnectedApp { ClientId = definition.ClientId, Name = definition.Name, RequiredModule = definition.RequiredModule, CreatedAt = clock.GetUtcNow() };
            db.ConnectedApps.Add(app);
            await db.SaveChangesAsync(cancellationToken);
        }

        return app;
    }
}
