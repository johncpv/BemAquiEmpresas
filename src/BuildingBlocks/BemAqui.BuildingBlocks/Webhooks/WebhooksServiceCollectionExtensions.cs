using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.BuildingBlocks.Webhooks;

public static class WebhooksServiceCollectionExtensions
{
    /// <summary>Recepção, processamento, expurgo e telas dos webhooks (FND-16). Os provedores entram com <see cref="AddWebhookProvider"/>.</summary>
    public static IServiceCollection AddBemAquiWebhooks(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<WebhookOptions>(configuration.GetSection(WebhookOptions.Section));
        services.TryAddSingleton(TimeProvider.System);
        // MKT-00c2: os provedores de canal de venda vêm de uma fonte (um por conector) e são conferidos junto com os fixos.
        services.TryAddSingleton(sp => WebhookProviderRegistry.From(sp.GetServices<WebhookProvider>(), sp.GetServices<IWebhookProviderSource>()));
        services.TryAddSingleton<WebhookRejectionMonitor>();
        services.TryAddScoped<WebhookReceiver>();
        services.TryAddScoped<WebhookEventsAdmin>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Integration.Overview.IIntegrationStatusSource, WebhookIntegrationStatusSource>()); // ITG-02
        services.TryAddScoped<ScopedWebhookEvents>();
        services.TryAddScoped<WebhookCredentialService>();
        services.TryAddScoped<IStepUpTwoFactor, DenyStepUpTwoFactor>();
        services.AddAuditableEntity<WebhookCredential>("settings");
        return services;
    }

    /// <summary>
    /// Avisos de saída para os aplicativos conectados (INT-02): inscrições, publicador do catálogo, envio com o <c>HttpClient</c>
    /// <c>outbound-webhooks</c> (IP conferido a cada conexão, CA 16), varredor e expurgo. O <see cref="Integration.IConnectedAppAccess"/> vem do Identity.
    /// </summary>
    public static IServiceCollection AddBemAquiOutboundWebhooks(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<OutboundWebhookOptions>(configuration.GetSection(OutboundWebhookOptions.Section));
        services.Configure<ConectaWebhookOptions>(configuration.GetSection(ConectaWebhookOptions.Section));
        // INT-05 CA 18: sem a variável, a URL dos avisos vem do registro no Conecta.
        services.AddSingleton<Microsoft.Extensions.Options.IOptions<ConectaWebhookOptions>>(sp => new BemAqui.BuildingBlocks.Integration.EffectiveOptions<ConectaWebhookOptions>(
            () => ConectaWebhookOptions.Merge(sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ConectaWebhookOptions>>().CurrentValue,
                sp.GetService<Integration.IConectaRegistrationState>()?.Current)));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<OutboundDeliveryScheduler>();
        services.AddScoped<OutboundSubscriptionService>();
        services.AddScoped<SandboxSampleEventService>(); // INT-12a CA 29
        services.AddScoped<OutboundEventFeed>(); // INT-10: releitura de avisos por GET /integration/events
        services.AddScoped<Integration.IOutboundSubscriptions>(sp => sp.GetRequiredService<OutboundSubscriptionService>());
        services.AddScoped<Integration.IOutboundWebhookPublisher, OutboundWebhookPublisher>();
        services.AddScoped<OutboundWebhooksAdmin>();
        // INT-15 CA 4: recusas da API dos aplicativos parceiros (gravação pelo filtro do grupo e leitura pela aba Saúde).
        services.TryAddScoped<Integration.PartnerApiRefusalStore>();
        services.TryAddScoped<Integration.IPartnerApiRefusals>(sp => sp.GetRequiredService<Integration.PartnerApiRefusalStore>());
        // INT-17: evidência do checklist de homologação (idempotência, recusas e entregas de avisos), lida pela plataforma no banco da empresa de teste.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Integration.IPartnerEvidenceSource, Integration.SharedPartnerEvidenceSource>());
        services.AddAuditableEntity<OutboundSubscription>("settings");
        services.AddHttpClient(OutboundWebhookDeliveryJob.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(sp => OutboundUrlGuard.CreateHandler(OutboundSubscriptionService.PrivateAllowed(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OutboundWebhookOptions>>().Value, sp.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>())));
        return services;
    }

    /// <summary>Registra um provedor e o handler dele (scoped, resolvido no escopo do tenant).</summary>
    public static IServiceCollection AddWebhookProvider(this IServiceCollection services, WebhookProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        services.AddSingleton(provider);
        services.TryAddScoped(provider.HandlerType);
        return services;
    }

    /// <summary>A mensagem do outbox e o consumidor que enfileira o processamento (ADR 0031 §3).</summary>
    public static IntegrationEventRegistry AddWebhookEvents(this IntegrationEventRegistry events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events.AddHandler<WebhookReceived, WebhookReceivedConsumer>();
    }
}
