namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Linha da lista Plataforma → Aplicativos parceiros (INT-11 CA 1). Sem "última chamada" (CA 3).</summary>
public sealed record PartnerAppListItem(string ClientId, string Name, bool HasLogo, string Status, int ReleasedTenants);

/// <summary>Cadastro enviado pela tela (criar e alterar). O <c>client_id</c> só vale na criação; o host dos avisos é derivado no servidor.</summary>
public sealed record PartnerAppInput(
    string? ClientId,
    string? Name,
    string? Description,
    string? TechnicalContactName,
    string? TechnicalContactEmail,
    string? TechnicalContactPhone,
    string? StartUrl,
    IReadOnlyList<string>? RedirectUris,
    string? WebhookUrl,
    bool RequiresPairing,
    IReadOnlyList<string>? AllowedScopes,
    IReadOnlyList<string>? EventTypes);

/// <summary>Detalhe do aplicativo (INT-11 CA 10 e 11). <c>Version</c> é o <c>xmin</c>; <c>Problems</c> é o que a carga recusaria hoje.</summary>
public sealed record PartnerAppDetail(
    Guid Id,
    string ClientId,
    string Name,
    string Description,
    bool HasLogo,
    string TechnicalContactName,
    string TechnicalContactEmail,
    string? TechnicalContactPhone,
    string StartUrl,
    IReadOnlyList<string> RedirectUris,
    string WebhookUrl,
    bool RequiresPairing,
    IReadOnlyList<string> AllowedScopes,
    IReadOnlyList<string> EventTypes,
    string Status,
    string? StatusReason,
    DateTimeOffset? StatusChangedAt,
    string? StatusChangedBy,
    bool EverPromoted,
    uint Version,
    string? NextStep,
    IReadOnlyDictionary<string, string> Problems,
    bool HasLiveTestSecret,
    bool HasLiveProductionSecret,
    int ReleasedTenants,
    DateTimeOffset CreatedAt);

/// <summary>Resposta da mudança de situação: o detalhe e, em Suspender e Reativar, se a foto deste processo já mudou (CA 19).</summary>
public sealed record PartnerAppTransitionResult(PartnerAppDetail App, bool? Applied);

public sealed record PartnerAppScopeOption(string Code, string Text, string Module, string ModuleName);

public sealed record PartnerAppEventOption(string Type, string Label, string? Scope);

/// <summary>Opções do formulário (CA 6): só o que é permitido a parceiro, com o texto em português.</summary>
public sealed record PartnerAppOptions(IReadOnlyList<PartnerAppScopeOption> Scopes, IReadOnlyList<PartnerAppEventOption> EventTypes);

/// <summary>Segredo na aba Credenciais (CA 13): nunca o segredo nem o hash; identificado pelos 4 últimos caracteres do id da linha.</summary>
public sealed record PartnerAppSecretRow(Guid Id, string Label, string Environment, DateTimeOffset CreatedAt, string? CreatedBy, DateTimeOffset? ExpiresAt, DateTimeOffset? RevokedAt,
    string State);

/// <summary>O único tipo com o segredo (CA 12): devolvido uma vez, com <c>Cache-Control: no-store</c>.</summary>
public sealed record PartnerAppSecretIssued(string ClientId, string Environment, string Secret, DateTimeOffset? PreviousValidUntil, bool? Applied);

public sealed record PartnerAppRevokeResult(bool Applied);

/// <summary>Empresa liberada (CA 3 e 17): módulo, conexão e último uso (aproximado; "indisponível" quando não deu para ler).</summary>
public sealed record PartnerAppReleaseRow(Guid TenantId, string TenantKey, string TenantName, DateTimeOffset ReleasedAt, string? ReleasedBy, bool ModuleReleased,
    string? Connection, DateTimeOffset? LastUsedAt, bool Unavailable);

/// <summary>Retirada ainda não confirmada no tenant (CA 18): "Retiradas em andamento", com "Tentar de novo".</summary>
public sealed record PartnerAppWithdrawalRow(Guid TenantId, string TenantKey, string TenantName, DateTimeOffset WithdrawnAt);

/// <summary>Aba Empresas: as liberações, as retiradas em andamento e a "Última chamada" (o maior último uso).</summary>
public sealed record PartnerAppReleasesView(IReadOnlyList<PartnerAppReleaseRow> Releases, IReadOnlyList<PartnerAppWithdrawalRow> PendingWithdrawals, DateTimeOffset? LastCallAt);

public sealed record PartnerAppWithdrawResult(bool Revoked);

/// <summary>Linha do Histórico (CA 24): quem, quando e o resumo em português.</summary>
public sealed record PartnerAppHistoryRow(DateTimeOffset At, string Action, string Summary, string? By);
