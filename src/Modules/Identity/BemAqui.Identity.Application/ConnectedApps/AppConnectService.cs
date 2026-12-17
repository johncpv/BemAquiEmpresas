using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Telas Configurações → Integrações → Conecta e Aplicativos conectados (INT-01 CA 20 e 21), a desconexão pelo ERP e a própria conexão vista pelo
/// aplicativo. Desconectar exige <c>settings.edit</c> e não pede 2FA de novo (reduz acesso).
/// </summary>
public sealed class AppConnectService(
    IIdentityDb db,
    IAppDefinitions apps,
    OAuthAuthorizeService authorize,
    AppConnectionLifecycle lifecycle,
    IUserDirectory users,
    IOutboundSubscriptions subscriptions,
    IPermissionService permissions,
    PartnerAppAccess access,
    TenantContextHolder tenant,
    TimeProvider clock)
{
    /// <summary>Página do Conecta (Integrações → Conecta): a definição é a dele.</summary>
    public async Task<ConnectedAppPage> PageAsync(CancellationToken cancellationToken = default)
    {
        var definition = apps.Conecta;
        var app = await authorize.EnsureAppAsync(definition, cancellationToken);
        return new ConnectedAppPage(app.ClientId, definition.Name, definition.IsConfigured, definition.AllowedScopes.Select(View).ToList(), await LatestAsync(app, definition, cancellationToken));
    }

    /// <summary>
    /// Lista da pílula Aplicativos (INT-06b CA 2 e 3): um cartão por aplicativo que <paramref name="userId"/> pode ver, o Conecta primeiro e os parceiros por nome. O
    /// filtro é do servidor: parceiro fora do módulo, sem <c>partner_apps.view</c>, não liberado ou Rascunho, Em teste, Em homologação ou Suspenso sem conexão viva
    /// nem chega à resposta. A linha do parceiro não nasce numa listagem (INT-06a-2 CA 8).
    /// </summary>
    public Task<IReadOnlyList<ConnectedAppListItem>> ListAsync(Guid userId, CancellationToken cancellationToken = default) => ListCoreAsync(userId, false, cancellationToken);

    /// <summary>A mesma lista, só leitura (a Central de integrações, ITG-02): GET nunca grava, então o Conecta sem linha vem sem conexão em vez de nascer.</summary>
    public Task<IReadOnlyList<ConnectedAppListItem>> ListForReadAsync(Guid userId, CancellationToken cancellationToken = default) => ListCoreAsync(userId, true, cancellationToken);

    private async Task<IReadOnlyList<ConnectedAppListItem>> ListCoreAsync(Guid userId, bool readOnly, CancellationToken cancellationToken)
    {
        var held = await permissions.GetAsync(userId, cancellationToken);
        var list = new List<ConnectedAppListItem>();
        var conecta = apps.Conecta;
        if (tenant.Resolved?.IsReleased(conecta.RequiredModule) == true && (held.Has("conecta.view") || held.Has("settings.view")))
        {
            list.Add(await ItemAsync(conecta, ConnectedAppListItem.FirstParty, readOnly, cancellationToken));
        }

        if (tenant.Resolved?.IsReleased(ModuleCatalog.PartnerAppsCode) == true && held.Has("partner_apps.view"))
        {
            foreach (var partner in apps.All.Where(a => !a.IsFirstParty).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.ClientId, StringComparer.Ordinal))
            {
                if (await access.IsVisibleAsync(partner, cancellationToken))
                {
                    list.Add(await ItemAsync(partner, ConnectedAppListItem.Partner, readOnly, cancellationToken));
                }
            }
        }

        return list;
    }

    private async Task<ConnectedAppListItem> ItemAsync(AppDefinition definition, string kind, bool readOnly, CancellationToken cancellationToken)
    {
        var app = readOnly ? await authorize.PeekAppAsync(definition, cancellationToken) : await authorize.FindAppAsync(definition, cancellationToken);
        var connection = app is null ? null : await LatestAsync(app, definition, cancellationToken);
        return new ConnectedAppListItem(definition.ClientId, definition.Name, connection, kind, definition.Description, definition.HasLogo, definition.Status.ToString(), definition.SettingsPath);
    }

    /// <summary>Página do aplicativo parceiro (INT-06b CA 7 e 9): só pela guarda; 404 sempre igual. Não cria a linha do aplicativo (INT-06a-2 CA 8).</summary>
    public async Task<Result<PartnerAppPage>> PartnerPageAsync(string? clientId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } definition)
        {
            return PartnerAppAccess.NotFound;
        }

        var app = await authorize.FindAppAsync(definition, cancellationToken);
        var connection = app is null ? null : await LatestAsync(app, definition, cancellationToken);
        var held = await permissions.GetAsync(userId, cancellationToken);
        var grant = ConnectedAppScopes.Compute(definition.AllowedScopes, definition.AllowedScopes.ToList(), held.Has);
        return new PartnerAppPage(definition.ClientId, definition.Name, definition.Description, definition.HasLogo, definition.Status.ToString(), definition.IsConfigured,
            definition.RequiresPairing, !string.IsNullOrEmpty(definition.WebhookUrl), grant.Granted.Select(View).ToList(), grant.NotHeld.Select(View).ToList(), connection);
    }

    /// <summary>
    /// "Desconectar" um aplicativo parceiro (INT-06b CA 16): a conexão não revogada dele, pela guarda do <c>clientId</c>. Vale também com o aplicativo Suspenso
    /// (reduz acesso). Sem conexão viva: 409 <c>app_connection_revoked</c>.
    /// </summary>
    public async Task<Result> DisconnectPartnerAsync(string? clientId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } definition)
        {
            return PartnerAppAccess.NotFound;
        }

        var app = await authorize.FindAppAsync(definition, cancellationToken);
        var connection = app is null
            ? null
            : await db.AppConnections.Where(c => c.AppId == app.Id && c.Status != AppConnectionStatus.Revoked).OrderByDescending(c => c.ConnectedAt).FirstOrDefaultAsync(cancellationToken);
        return connection is null ? Error.Conflict("app_connection_revoked", "Este aplicativo já está desconectado.") : await RevokeConnectionAsync(connection, userId, cancellationToken);
    }

    /// <summary>
    /// "Desconectar" o Conecta pelo id da conexão (CA 21). A rota por id é só do Conecta (INT-06b CA 16): conexão de outro aplicativo responde 404, como se não
    /// existisse; o parceiro desconecta por <see cref="DisconnectPartnerAsync"/>.
    /// </summary>
    public async Task<Result> RevokeAsync(Guid connectionId, Guid userId, CancellationToken cancellationToken = default)
    {
        var conectaId = apps.Conecta.ClientId;
        var connection = await (from c in db.AppConnections
                                join a in db.ConnectedApps on c.AppId equals a.Id
                                where c.Id == connectionId && a.ClientId == conectaId
                                select c).FirstOrDefaultAsync(cancellationToken);
        if (connection is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conexão não encontrada.");
        }

        if (connection.Status == AppConnectionStatus.Revoked)
        {
            return Error.Conflict("app_connection_revoked", "Esta conexão já está desconectada.");
        }

        return await RevokeConnectionAsync(connection, userId, cancellationToken);
    }

    /// <summary>Conexão e tokens revogados na mesma gravação, cache invalidado, auditado e notificado (o mesmo <see cref="AppConnectionLifecycle"/> do Conecta).</summary>
    private async Task<Result> RevokeConnectionAsync(AppConnection connection, Guid userId, CancellationToken cancellationToken)
    {

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var name = await users.DisplayNameAsync(userId, cancellationToken);
        await lifecycle.RevokeAsync(connection, AppConnectionReason.DisconnectedByUser, AppConnectionLifecycle.ByUserText(name, clock.GetUtcNow()), userId, notifyOwners: true, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        lifecycle.AfterSave(connection);
        return Result.Success();
    }

    public async Task<IntegrationConnectionView?> SelfAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        // O client_id é o do aplicativo da conexão do token, não o do Conecta (INT-06a-1 CA 9).
        var connection = await (from c in db.AppConnections.AsNoTracking()
                                join a in db.ConnectedApps.AsNoTracking() on c.AppId equals a.Id
                                where c.Id == connectionId
                                select new { Connection = c, a.ClientId }).FirstOrDefaultAsync(cancellationToken);
        return connection is null
            ? null
            : new IntegrationConnectionView(connection.Connection.Id, connection.ClientId, connection.Connection.Status.ToString(), connection.Connection.GrantedScopes,
                connection.Connection.AccountLabel, connection.Connection.ConnectedAt, connection.Connection.ReconsentDueAt);
    }

    private async Task<AppConnectionView?> LatestAsync(ConnectedApp app, AppDefinition definition, CancellationToken cancellationToken)
    {
        var connection = await db.AppConnections.AsNoTracking().Where(c => c.AppId == app.Id)
            .OrderBy(c => c.Status == AppConnectionStatus.Revoked ? 1 : 0).ThenByDescending(c => c.ConnectedAt).FirstOrDefaultAsync(cancellationToken);
        if (connection is null)
        {
            return null;
        }

        var name = await users.DisplayNameAsync(connection.GrantorUserId, cancellationToken);
        var (status, reason) = Texts(connection, name, definition.Name);
        var canGain = connection.Status == AppConnectionStatus.Active ? await CanGainAsync(connection, definition, cancellationToken) : [];
        return new AppConnectionView(connection.Id, connection.Status.ToString(), connection.StatusReason.ToString(), status, reason, connection.AccountLabel,
            connection.GrantorUserId, name, connection.ConnectedAt, connection.ReconsentDueAt, connection.LastUsedAt, connection.RevokedAt,
            connection.GrantedScopes.Select(View).ToList(), canGain);
    }

    /// <summary>
    /// "O Conecta pode ganhar" (INT-04 CA 8): escopos que hoje seriam concedidos (o aplicativo pode pedir e quem autorizou tem) e a concessão não tem, e
    /// tipos de aviso que a concessão permite e a inscrição não tem. "Autorizar de novo" cria a conexão nova com os escopos e a inscrição com os tipos, numa vez só.
    /// </summary>
    private async Task<IReadOnlyList<AppScopeView>> CanGainAsync(AppConnection connection, AppDefinition definition, CancellationToken cancellationToken)
    {
        var granted = connection.GrantedScopes.ToHashSet(StringComparer.Ordinal);
        var held = await permissions.GetAsync(connection.GrantorUserId, cancellationToken);
        var scopes = ConnectedAppScopes.Compute(definition.AllowedScopes.Where(s => !granted.Contains(s)), definition.AllowedScopes.ToList(), held.Has).Granted.Select(View).ToList();
        var events = (await subscriptions.MissingEventsAsync(connection.Id, granted, cancellationToken))
            .Select(t => new AppScopeView(t, "Receber o aviso “" + (BuildingBlocks.Webhooks.OutboundWebhookCatalog.Find(t)?.Label ?? t) + "”"));
        return [.. scopes, .. events];
    }

    /// <summary>Chip e motivo em linguagem simples (CA 20); o nome do aplicativo vem da definição (INT-06b), e o do Conecta sai idêntico ao de antes.</summary>
    public static (string Status, string Reason) Texts(AppConnection connection, string? grantorName, string appName = "Conecta")
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Status switch
        {
            AppConnectionStatus.Active => ("Conectado", "Conectado em " + AppConnectionLifecycle.Day(connection.ConnectedAt) + " por " + (grantorName ?? "um Proprietário")
                + (connection.AccountLabel is { } account ? " · conta " + account : string.Empty)),
            AppConnectionStatus.Suspended => ("Suspensa", connection.StatusReason == AppConnectionReason.GrantorInactive
                ? "Quem autorizou perdeu o acesso"
                : "Autorização vencida: autorize de novo para continuar."),
            _ when connection.StatusReason == AppConnectionReason.CredentialReuse => ("Desconectada por segurança", "O " + appName + " usou uma credencial antiga. Conecte de novo."),
            _ => ("Desconectada", connection.RevokedReason ?? "Desconectada"),
        };
    }

    private static AppScopeView View(string scope) => new(scope, ConnectedAppScopes.Text(scope));
}
