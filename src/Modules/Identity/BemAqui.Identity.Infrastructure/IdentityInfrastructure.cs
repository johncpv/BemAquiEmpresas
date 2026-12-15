using Microsoft.EntityFrameworkCore;
using BemAqui.BuildingBlocks.Attachments;

using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Ai;
using BemAqui.Identity.Infrastructure.Ai;
using BemAqui.Identity.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BemAqui.Identity.Infrastructure;

public static class IdentityInfrastructure
{
    /// <summary>Hash PBKDF2 do ASP.NET Core Identity, emissão de JWT e validação do security stamp (FND-04a).</summary>
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.TryAddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.ISecurityStampValidator, CachedSecurityStampValidator>();
        services.TryAddScoped<ISecurityStampCache>(sp => (CachedSecurityStampValidator)sp.GetRequiredService<BemAqui.BuildingBlocks.Identity.ISecurityStampValidator>());
        services.TryAddScoped<AuthService>();
        services.TryAddScoped<UserLifecycle>();
        services.TryAddScoped<AccountRecovery>();
        services.TryAddScoped<Invites>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITwoFactorRequirementRule, TenantRequiresTwoFactorRule>());
        services.TryAddScoped<TwoFactorRequirement>();
        services.TryAddScoped<TwoFactorService>();
        // 2FA de novo antes de ação sensível (D6): o webhook da FND-16 e, na BNK-01a, as credenciais do Inter.
        // DEMO-02 CA 15: pela política única; com o 2FA desligado no tenant (demonstração), a ação segue sem código.
        services.AddScoped<BemAqui.BuildingBlocks.Identity.IStepUpTwoFactor>(sp => new BemAqui.BuildingBlocks.Identity.PolicyStepUpTwoFactor(
            sp.GetRequiredService<TwoFactorService>(), sp.GetService<BemAqui.BuildingBlocks.Tenancy.ITenantContext>(), sp.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, ModuleCatalogSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, GroupSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.IProfileSeedPackage, IdentityRetailSeedPackage>()); // PERF-04
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, SeedPatchSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITwoFactorRequirementRule, GroupRequiresTwoFactorRule>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITwoFactorRequirementRule, ApproverRequiresTwoFactorRule>());
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IPermissionService, PermissionService>();
        services.TryAddScoped<GroupService>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IUserDirectory, UserDirectory>();
        services.TryAddScoped<UserService>();
        services.TryAddScoped<DemoUsers>(); // DEMO-03: usuários prontos dos ambientes de demonstração
        services.TryAddScoped<SandboxInviteGate>(); // INT-12a CA 14
        services.TryAddEnumerable(ServiceDescriptor.Singleton<BemAqui.BuildingBlocks.Sandbox.ISandboxSeedPackage, IdentitySandboxSeedPackage>()); // INT-12a CA 8
        services.TryAddScoped<BemAqui.BuildingBlocks.Sandbox.ISandboxAccountRecipients, SandboxAccountRecipients>(); // INT-12a CA 10
        services.TryAddScoped<SecuritySettings>();
        services.TryAddScoped<Preferences>();
        services.TryAddScoped<Profile>();
        services.TryAddScoped<HelpAccess>();
        AddAi(services);

        // Permissão real no lugar do DenyAll e entidades com histórico consultável (FND-07 + FND-06c).
        services.AddScoped<BemAqui.BuildingBlocks.Authorization.IPermissionChecker, CurrentUserPermissionChecker>();
        services.AddScoped<BemAqui.BuildingBlocks.Privacy.IBuyerDataAccess, CurrentUserBuyerDataAccess>(); // MKT-00o: comprador do canal inteiro
        services.AddAuditableEntity<Group>("identity");
        services.AddAuditableEntity<User>("identity");
        services.AddAuditableEntity<TenantSetting>("settings");
        // Configurações da empresa (CAD-06): perfil, logo, numeração e parâmetros.
        services.TryAddScoped<CompanySettings>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Tenancy.ITenantBranding>(sp => sp.GetRequiredService<CompanySettings>());
        services.TryAddScoped<BemAqui.Identity.Contracts.ICompanyIdentity>(sp => sp.GetRequiredService<CompanySettings>());
        services.TryAddScoped<BemAqui.BuildingBlocks.Pdf.IPdfCompanySource>(sp => sp.GetRequiredService<CompanySettings>());
        services.TryAddScoped<BemAqui.Identity.Contracts.ICompanyFiscalProfile>(sp => sp.GetRequiredService<CompanySettings>());
        services.TryAddScoped<TenantParametersService>();
        services.TryAddScoped<BemAqui.Identity.Contracts.ITenantParameters>(sp => sp.GetRequiredService<TenantParametersService>());
        services.TryAddScoped<BemAqui.Identity.Contracts.IUserEmployeeLink, UserEmployeeLink>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, TenantParametersSeeder>());
        services.AddAuditableEntity<CompanyProfile>("settings");
        services.AddAuditableEntity<BemAqui.BuildingBlocks.Persistence.Numbering.NumberFormatOverride>("settings");
        services.AddAttachmentOwner(CompanyProfile.LogoOwnerType, new AttachmentOwnerRules("settings", CompanySettings.LogoTypes, CompanySettings.LogoMaxSize, CompanySettings.LogoMaxSide,
            async (sp, id, ct) => await sp.GetRequiredService<IIdentityDb>().CompanyProfiles.AnyAsync(p => p.Id == id, ct),
            MaxImagePixels: CompanySettings.LogoMaxPixels));
        services.AddAuditableEntity<AiSettings>("settings");
        services.TryAddScoped<BemAqui.Platform.Contracts.ITenantOwnerOnboarding, IdentityOwnerOnboarding>();
        // Chão de fábrica (PRD-03b, ADR 0026): aparelho registrado, PIN e sessão por PIN conferida a cada request.
        services.TryAddScoped<Application.Shopfloor.ShopfloorRevocations>();
        services.TryAddScoped<Application.Shopfloor.ShopfloorDeviceGate>();
        services.TryAddScoped<Application.Shopfloor.ShopfloorDeviceService>();
        services.TryAddScoped<Application.Shopfloor.PinService>();
        // Ponto no tablet (RH-01a): o aparelho da marcação e o fim da sessão por PIN depois de marcar.
        services.TryAddScoped<BemAqui.Identity.Contracts.IShopfloorDevices, Application.Shopfloor.ShopfloorDevicesContract>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IPinSessionValidator, Application.Shopfloor.PinSessionValidator>();
        services.AddAuditableEntity<ShopfloorDevice>("settings");
        // Caixa do PDV (PDV-01, ADR 0048): registro com loja e caixa, último contato para o Pos e o esquema Device (segredo + assinatura ECDSA).
        services.TryAddScoped<Application.Shopfloor.RegisterDeviceService>();
        services.TryAddScoped<BemAqui.Identity.Contracts.IRegisterDevices>(sp => sp.GetRequiredService<Application.Shopfloor.RegisterDeviceService>());
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IDeviceAuthenticator>(sp => sp.GetRequiredService<Application.Shopfloor.RegisterDeviceService>());
        services.AddAuditableEntity<UserPin>("identity");
        // PIN no caixa do PDV (PDV-01 CA 11) e usuário de operação (CA 12, ADR 0049).
        services.TryAddScoped<Application.Shopfloor.PosDeviceCookieGate>();
        services.TryAddScoped<Application.Shopfloor.PosStoreOperators>();
        services.TryAddScoped<BemAqui.Identity.Contracts.IPosStoreOperators>(sp => sp.GetRequiredService<Application.Shopfloor.PosStoreOperators>()); // OFF-01
        services.TryAddScoped<Application.Shopfloor.PosPinService>();
        services.TryAddScoped<BemAqui.Identity.Contracts.IPosSupervisorPins>(sp => sp.GetRequiredService<Application.Shopfloor.PosPinService>()); // PDV-04: PIN do supervisor no balcão
        services.TryAddScoped<BemAqui.Identity.Contracts.IPosRegisterDevice, Application.Shopfloor.PosRegisterDeviceResolver>(); // PDV-06: o caixa da devolução
        services.TryAddScoped<BemAqui.Identity.Contracts.IPosOperatorHistory, Application.Shopfloor.PosOperatorHistory>(); // OFF-02: operador e permissão no instante
        services.TryAddScoped<Application.Shopfloor.PosOfflineAccessService>();
        services.TryAddScoped<BemAqui.Identity.Contracts.IPosOfflineAccess>(sp => sp.GetRequiredService<Application.Shopfloor.PosOfflineAccessService>()); // OFF-03: PIN sem rede
        services.TryAddScoped<OperationUserService>();
        services.AddAuditableEntity<PosPin>("identity");
        // Painel da TV (PNL-01a, ADR 0030): telas com token de uso único, sessão de quiosque conferida a cada request e a troca da rota.
        services.TryAddSingleton<Application.Kiosk.KioskSessionVersions>();
        services.TryAddSingleton<BemAqui.BuildingBlocks.Identity.IKioskRealtime, BemAqui.BuildingBlocks.Identity.NoKioskRealtime>();
        services.TryAddScoped<Application.Kiosk.KioskNotices>();
        services.TryAddScoped<Application.Kiosk.KioskScreenService>();
        services.TryAddScoped<Application.Kiosk.KioskSessionService>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IKioskSessionValidator>(sp => sp.GetRequiredService<Application.Kiosk.KioskSessionService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, KioskLegacyRouteSeeder>());
        services.AddAuditableEntity<KioskScreen>("kiosk");

        // Configurações → Privacidade (LGPD-01a, ADR 0018 e 0037): pedido do titular só do Proprietário, provedor do Identity, exportação
        // pelo job e o ZIP como arquivo do sistema do pedido. O dono PrivacyRequest não grava nem lê pela rota genérica de anexos (só o
        // Proprietário, pelo link de uso único); o histórico do pedido sai pela rota própria (com o IP), não pela genérica.
        services.TryAddScoped<Application.Privacy.PrivacyRequestService>();
        services.TryAddScoped<Application.Privacy.PrivacyExportService>();
        services.TryAddScoped<Application.Privacy.PrivacyDueNotices>();
        services.TryAddScoped<Application.Privacy.PrivacyExportPurge>();
        // LGPD-01b: anonimização pelos provedores (um escopo e uma transação por módulo) e a tabela de retenção pré-configurada e editável.
        services.TryAddScoped<Application.Privacy.PrivacyAnonymizationService>();
        services.TryAddScoped<Application.Privacy.RetentionRuleService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, RetentionRulesSeeder>());
        services.AddAuditableEntity<RetentionRule>("settings");
        services.TryAddScoped<BemAqui.BuildingBlocks.Pdf.IPdfRenderer, BemAqui.BuildingBlocks.Pdf.QuestPdfRenderer>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, Application.Privacy.IdentityPersonalDataProvider>());
        services.AddAttachmentOwner(PrivacyRequest.OwnerType, new AttachmentOwnerRules("settings", ["application/zip"],
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<IIdentityDb>().PrivacyRequests.AnyAsync(r => r.Id == id, ct),
            CanAttach: SystemOnly, CheckedOnly: true));
        AddConnectedApps(services);
        return services;
    }

    /// <summary>
    /// Aplicativos conectados (INT-01, ADR 0053): o Conecta pela configuração do ambiente, o servidor de autorização, o esquema <c>App</c> (achado
    /// pelo hash com cache de 30 s), a vida da conexão e a rotina diária. A inscrição de avisos (INT-02) vem do BuildingBlocks; aqui, a reavaliação da conexão (<c>IConnectedAppAccess</c>).
    /// </summary>
    private static void AddConnectedApps(IServiceCollection services)
    {
        services.AddOptions<Application.ConnectedApps.ConnectedAppOptions>().BindConfiguration(Application.ConnectedApps.ConnectedAppOptions.Section);
        // INT-05 CA 17 e 18: o IOptions efetivo soma o registro no Conecta (em memória) à variável do ambiente, a cada leitura.
        services.AddSingleton<Microsoft.Extensions.Options.IOptions<Application.ConnectedApps.ConnectedAppOptions>>(sp => new BemAqui.BuildingBlocks.Integration.EffectiveOptions<Application.ConnectedApps.ConnectedAppOptions>(
            () => Application.ConnectedApps.ConnectedAppOptions.Merge(sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Application.ConnectedApps.ConnectedAppOptions>>().CurrentValue,
                sp.GetService<BemAqui.BuildingBlocks.Integration.IConectaRegistrationState>()?.Current)));
        // INT-06a-1: o Conecta é a única definição, montada das duas IOptions efetivas (mesmo cache e mesma invalidação de hoje).
        services.TryAddSingleton<BemAqui.BuildingBlocks.Integration.IAppDefinitions, Application.ConnectedApps.ConfiguredAppDefinitions>();
        services.TryAddSingleton<Application.ConnectedApps.AppConnectionCache>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Security.ConnectedAppContext>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IConnectedAppAccess, Application.ConnectedApps.ConnectedAppAccess>();
        services.TryAddScoped<Application.ConnectedApps.AppConnectionLifecycle>();
        services.TryAddScoped<Application.ConnectedApps.OAuthAuthorizeService>();
        services.TryAddScoped<Application.ConnectedApps.OAuthTokenService>();
        services.TryAddScoped<Application.ConnectedApps.AppConnectService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.Overview.IIntegrationStatusSource, Application.ConnectedApps.ConnectedAppsIntegrationStatusSource>()); // ITG-02
        services.TryAddScoped<Application.ConnectedApps.PartnerAppAccess>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IPartnerAppAccess>(sp => sp.GetRequiredService<Application.ConnectedApps.PartnerAppAccess>());
        services.TryAddScoped<Application.ConnectedApps.ConnectedAppMaintenance>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IPartnerAppTenantOps, Application.ConnectedApps.PartnerAppTenantOps>(); // INT-11
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.IPartnerEvidenceSource, Application.ConnectedApps.PartnerConnectionEvidence>()); // INT-17
        services.TryAddScoped<BemAqui.BuildingBlocks.Identity.IConnectedAppAuthenticator, Application.ConnectedApps.AppTokenAuthenticator>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.ITenantSeeder, ConnectedAppSeeder>());
        services.AddAuditableEntity<AppConnection>("settings");
    }

    private static Task<BemAqui.SharedKernel.Error?> SystemOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<BemAqui.SharedKernel.Error?>(BemAqui.SharedKernel.Error.Validation("attachment.system_only", "Este documento é gerado pelo sistema e não aceita anexos."));

    /// <summary>Pergunte ao BemAqui (FND-15): um HttpClient por provedor, sem log de requisição (o corpo leva a pergunta).</summary>
    private static void AddAi(IServiceCollection services)
    {
        services.AddOptions<AiOptions>().BindConfiguration(AiOptions.Section);
        services.AddHttpClient<AnthropicProvider>((sp, c) => c.BaseAddress = sp.GetRequiredService<IOptions<AiOptions>>().Value.AnthropicBaseUrl).RemoveAllLoggers();
        services.AddHttpClient<GeminiProvider>((sp, c) => c.BaseAddress = sp.GetRequiredService<IOptions<AiOptions>>().Value.GeminiBaseUrl).RemoveAllLoggers();
        services.AddHttpClient<OpenAiProvider>((sp, c) => c.BaseAddress = sp.GetRequiredService<IOptions<AiOptions>>().Value.OpenAiBaseUrl).RemoveAllLoggers();
        services.AddTransient<IAiProvider>(sp => sp.GetRequiredService<AnthropicProvider>());
        services.AddTransient<IAiProvider>(sp => sp.GetRequiredService<GeminiProvider>());
        services.AddTransient<IAiProvider>(sp => sp.GetRequiredService<OpenAiProvider>());
        services.TryAddScoped<AiSettingsService>();
        services.TryAddScoped<HelpAnswerService>();
    }
}
