using BemAqui.BuildingBlocks.Attachments;
using Microsoft.EntityFrameworkCore;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using Microsoft.Extensions.Configuration;
using BemAqui.Marketplaces.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace BemAqui.Marketplaces.Infrastructure;

public static class MarketplacesInfrastructure
{
    /// <summary>
    /// Serviços do módulo: o registro de conectores (singleton, conferido na subida), o resolvedor por tenant e as contas do canal. Os conectores de canal do
    /// build publicado entram por <see cref="Connectors.ChannelConnectors.AddChannelConnectors"/> (MKT-01a em diante); o de teste, só nos projetos de teste.
    /// </summary>
    public static IServiceCollection AddMarketplacesInfrastructure(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ConnectorRegistry(sp.GetServices<IMarketplaceConnector>()));
        Connectors.ChannelConnectors.AddChannelConnectors(services);
        services.AddHostedService<ConnectorRegistryStartupCheck>();
        services.TryAddScoped<ConnectorResolver>();
        services.TryAddScoped<ChannelAccountService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.Overview.IIntegrationStatusSource, ChannelsIntegrationStatusSource>()); // ITG-02
        // MKT-00b1: autorização da conta (state, PKCE, cookie de início), serviço de tokens e o que a plataforma pede ao módulo.
        services.TryAddSingleton<BemAqui.Marketplaces.Application.Authorization.OAuthStateCodec>();
        services.TryAddScoped<ChannelTokenStore>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Authorization.ChannelAuthorizationService>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IMarketplaceTenantOps, BemAqui.Marketplaces.Application.Authorization.MarketplaceTenantOps>();
        services.TryAddSingleton<BemAqui.BuildingBlocks.Integration.IMarketplaceChannelInfo, BemAqui.Marketplaces.Application.Authorization.ConnectorChannelInfo>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IMarketplaceTestUsers, BemAqui.Marketplaces.Application.Authorization.AppOwnerTestUsers>();
        services.AddAuditableEntity<ChannelAccount>("marketplaces");

        // Fila de chamadas ao canal (MKT-00d1): a configuração, o orçamento, o enfileirador, o executor e as varreduras. Sem conector registrado e sem a porta de
        // tokens (MKT-00b2), nada chama o canal: os pedidos ficam pendentes.
        if (configuration is not null)
        {
            services.Configure<ChannelQueueOptions>(configuration.GetSection(ChannelQueueOptions.Section));
        }
        else
        {
            services.AddOptions<ChannelQueueOptions>();
        }

        services.TryAddScoped<ChannelBudget>();
        services.TryAddScoped<IChannelHealth, ChannelHealthService>();
        services.TryAddScoped<SyncKindCatalog>();
        services.TryAddScoped<SyncQueueService>();
        services.TryAddScoped<ISyncQueue>(sp => sp.GetRequiredService<SyncQueueService>());
        services.TryAddScoped<SyncRunner>();
        services.TryAddScoped<ChannelQueueScheduler>();
        services.TryAddScoped<ChannelQueuePurge>();
        // MKT-00b2: a porta de tokens de verdade (renovação atômica com trava com dono), desconectar e a saída da empresa. A configuração da renovação é
        // conferida na subida: tempo limite da chamada maior que a trava derruba a aplicação (CA 4).
        var tokenOptions = services.AddOptions<BemAqui.Marketplaces.Application.Authorization.ChannelTokenOptions>();
        if (configuration is not null)
        {
            tokenOptions.Bind(configuration.GetSection(BemAqui.Marketplaces.Application.Authorization.ChannelTokenOptions.Section));
        }

        tokenOptions.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<BemAqui.Marketplaces.Application.Authorization.ChannelTokenOptions>,
            BemAqui.Marketplaces.Application.Authorization.ChannelTokenOptionsValidator>());
        services.TryAddScoped<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewal>();
        services.TryAddScoped<IChannelTokens>(sp => sp.GetRequiredService<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewal>());
        services.TryAddScoped<BemAqui.Marketplaces.Application.Authorization.ChannelAccountDisconnection>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.IMarketplaceTenantExit>(sp => sp.GetRequiredService<BemAqui.Marketplaces.Application.Authorization.ChannelAccountDisconnection>());
        services.TryAddTransient<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalJob>();
        services.TryAddTransient<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalRecurringJob>();
        // Saúde da integração (MKT-00d2): a leitura, a validade do acesso (lida do cofre de tokens da MKT-00b2, só a data) e o aviso dos eventos urgentes.
        services.TryAddScoped<IChannelAccessInfo, ChannelTokenAccessInfo>();
        services.TryAddScoped<ChannelHealthReader>();
        services.TryAddScoped<UrgentEventNotifier>();
        // Avisos do canal (MKT-00c2): a leitura do aviso pela rota do host de integrações, um provedor de aviso por canal (dono = módulo do canal), o handler,
        // o destino do aviso (MKT-01b: o tópico vira pedido de reconsulta na fila), a memória curta de recurso negado e a leitura própria da aba Avisos.
        services.TryAddSingleton<ChannelNoticeReader>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<BemAqui.BuildingBlocks.Webhooks.IWebhookProviderSource, ChannelNoticeProviders>());
        services.TryAddScoped<BemAqui.Marketplaces.Application.Notices.ChannelNoticeHandler>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Notices.IChannelNoticeSink, BemAqui.Marketplaces.Application.Notices.QueueNoticeSink>();
        // MKT-01b2: a conferência dos avisos perdidos é uma por aplicativo, num job de plataforma com o acesso do dono do aplicativo; o tipo de pedido da
        // conferência por conta fica só para concluir o que tenha sobrado na fila.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Notices.RetiredMissedNoticesExecutor>());
        services.TryAddScoped<ChannelAppOwnerAccess>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Notices.AppMissedNoticesConference>();
        services.TryAddTransient<BemAqui.Marketplaces.Application.Notices.AppMissedNoticesJob>();
        services.TryAddSingleton<BemAqui.Marketplaces.Application.Notices.DeniedResourceStore>();
        services.TryAddScoped<IDeniedResourceMemory, BemAqui.Marketplaces.Application.Notices.DeniedResourceMemory>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Notices.ChannelNoticeService>();
        services.TryAddScoped<IChannelQueueDispatcher, HangfireChannelQueueDispatcher>();

        // Anúncios (MKT-00e1): importar, mostrar e manter em dia. Os executores entram no catálogo da fila pelo tipo de pedido; a primeira importação vem do evento.
        if (configuration is not null)
        {
            services.Configure<ListingImportOptions>(configuration.GetSection(ListingImportOptions.Section));
        }
        else
        {
            services.AddOptions<ListingImportOptions>();
        }

        services.TryAddScoped<ListingImporter>();
        services.TryAddScoped<ListingService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ImportListingsExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, FetchListingExecutor>());

        // Ficha do anúncio (MKT-06a): o serviço, o recálculo das pendências, a leitura do perfil da conta pela fila e os consumidores (registrados no HostEvents).
        services.TryAddScoped<ListingDraftService>();
        services.TryAddScoped<ListingDraftIssueCalculator>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingProfileExecutor>());
        services.AddAuditableEntity<ListingDraft>("marketplaces");
        // Categoria e ficha técnica (MKT-06b): leitura pelo cache da plataforma, o serviço, os executores por conta (sugestões, tipos de anúncio, conferência) e o
        // job de plataforma que escreve o cache (só ele, R-07).
        services.TryAddScoped<ListingSpecReader>();
        services.TryAddScoped<ListingSpecService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, CategoryPredictExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingTypesExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingValidateExecutor>());
        services.TryAddScoped<ChannelCategoryRefresh>();
        services.TryAddTransient<ChannelCategoriesJob>();
        services.AddAuditableEntity<ListingDraftSpecValue>("marketplaces");
        services.AddAuditableEntity<CategoryMemory>("marketplaces");
        // Fotos e descrição (MKT-06c): leitura pela galeria do Catálogo, o serviço da seção, o pedido de envio das fotos e os executores (foto pelos bytes,
        // descrição do anúncio criado).
        services.TryAddScoped<ListingMediaReader>();
        services.TryAddScoped<ListingMediaService>();
        services.TryAddScoped<ListingPictureUploads>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingPictureExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingDescriptionExecutor>());
        services.AddAuditableEntity<ListingDraftPicture>("marketplaces");
        // Publicar e acompanhar a moderação (MKT-06d): a prévia, o serviço, a adoção do anúncio criado, os avisos e os executores da fila (publicar, conferir no
        // canal antes de recriar, moderação e tarifas). O 2FA na publicação é configuração (Marketplaces:Publish:RequireTwoFactor), desligado até o PO decidir.
        if (configuration is not null)
        {
            services.Configure<ListingPublishOptions>(configuration.GetSection(ListingPublishOptions.Section));
            services.Configure<ListingSpecOptions>(configuration.GetSection(ListingSpecOptions.Section));
        }
        else
        {
            services.AddOptions<ListingPublishOptions>();
            services.AddOptions<ListingSpecOptions>();
        }

        services.TryAddScoped<ListingPublishPlanner>();
        // Variações (MKT-06e): o produto da ficha (vendável ou pai de grade), a leitura das variações, a seção da ficha e a publicação em família de anúncios.
        services.TryAddScoped<ListingDraftProducts>();
        services.TryAddScoped<ListingVariationReader>();
        services.TryAddScoped<ListingVariationService>();
        services.TryAddScoped<ListingFamilyPublisher>();
        services.AddAuditableEntity<ListingDraftVariation>("marketplaces");
        services.AddAuditableEntity<VariationMemory>("marketplaces");
        services.TryAddScoped<ListingPublishAdopter>();
        services.TryAddScoped<ListingPublishNotices>();
        services.TryAddScoped<ListingPublishPreviewReader>();
        services.TryAddScoped<ListingPublishService>();
        services.TryAddScoped<ListingPublishTracker>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingPublishExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingCheckExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingModerationExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingFeesExecutor>());

        // MKT-06f: editar, pausar, reativar e encerrar o anúncio publicado (o conteúdo conhecido, o produto que mudou e a situação pedida pela fila).
        services.TryAddScoped<ListingProductFingerprints>();
        services.TryAddScoped<ListingContentBaseline>();
        services.TryAddScoped<ListingContentBaselineReader>();
        services.TryAddScoped<ListingContentWatcher>();
        services.TryAddScoped<ListingProductWatcher>();
        services.TryAddScoped<ListingEditService>();
        services.TryAddScoped<ListingStatusService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingUpdateExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingStatusExecutor>());
        services.AddAuditableEntity<ListingStatusRequest>("marketplaces");

        // MKT-06i: adotar anúncio importado (a leitura pela fila, a ficha criada do lido, o lote com tetos e retenção).
        if (configuration is not null)
        {
            services.Configure<ListingAdoptionOptions>(configuration.GetSection(ListingAdoptionOptions.Section));
        }
        else
        {
            services.AddOptions<ListingAdoptionOptions>();
        }

        services.TryAddScoped<ListingAdopter>();
        services.TryAddScoped<ListingAdoptionService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, ListingAdoptExecutor>());
        services.AddAuditableEntity<ListingAdoption>("marketplaces");
        services.AddAuditableEntity<ListingAdoptionBatch>("marketplaces");

        // MKT-06g: publicar em lote (tetos por envio e por dia, retenção para aprovar, job que cria as fichas e o resumo diário aos Proprietários).
        if (configuration is not null)
        {
            services.Configure<ListingBatchOptions>(configuration.GetSection(ListingBatchOptions.Section));
        }
        else
        {
            services.AddOptions<ListingBatchOptions>();
        }

        services.TryAddScoped<ListingPublishCaps>();
        services.TryAddScoped<ListingBatchService>();
        services.TryAddScoped<ListingBatchFiller>();
        services.TryAddScoped<ListingBatchDigest>();
        services.TryAddScoped<IListingBatchDispatcher, HangfireListingBatchDispatcher>();
        services.AddAuditableEntity<ListingBatch>("marketplaces");
        services.AddAuditableEntity<ListingBatchSend>("marketplaces");

        // Vínculos (MKT-00e2): sugestões, lote, vínculo à mão, planilha e o consumidor de ProductChanged (registrado no HostEvents). Sem fonte de venda na M1: a aba
        // "Sem vínculo" fica em ordem alfabética até a MKT-01c ou a M2 trocar a implementação.
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Links.ListingLinkOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Links.ListingLinkOptions.Section));
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Links.ListingLinkOptions>();
        }

        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.LinkCatalog>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.LinkSuggester>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.ListingLinkIntegrity>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.ListingLinkService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.LinkSheetService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Links.IListingSalesSource, BemAqui.Marketplaces.Application.Links.NoListingSales>();
        services.AddAuditableEntity<ListingLink>("marketplaces");
        // MKT-00j1: importar pedido do canal.
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.IChannelOrderImportCheckpoint, BemAqui.Marketplaces.Application.Orders.NoChannelOrderImportCheckpoint>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderImporter>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Orders.FetchOrderExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Orders.OrdersSweepExecutor>());
        // MKT-00l: tarifas do pedido e título contra o canal; "Onde lançar cada tarifa".
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderFeesService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderFeesQueries>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.ChannelFeeAccountService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Orders.FetchFeesExecutor>());
        // MKT-01i: releitura das ocorrências de um pedido (varredura de ocorrências e, quando o canal o oferecer, aviso de pós-venda).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Orders.FetchIncidentsExecutor>());
        // MKT-00p: a nota do pedido do canal (etapas, "Emitir todas", entrega ao canal) e o intermediador para o Fiscal (contrato dele, mão única).
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelInvoiceService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Fiscal.Contracts.ISaleIntermediaries, BemAqui.Marketplaces.Application.Orders.ChannelSaleIntermediaries>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Orders.SendInvoiceExecutor>());
        // MKT-00p3: o XML da nota emitida por fora (U-8). O anexo tem dado do comprador (S-7): entra só por "Enviar o XML da nota" (marketplaces.edit), nunca pela
        // rota genérica; não tem rota de leitura (só a fila lê, auditada) e sai com a eliminação do dado do comprador (MKT-00o).
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Orders.ExternalInvoiceOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Orders.ExternalInvoiceOptions.Section));
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Orders.ExternalInvoiceOptions>();
        }

        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelExternalInvoiceService>();
        services.AddAttachmentOwner(BemAqui.Marketplaces.Application.Orders.ChannelExternalInvoiceService.AttachmentOwner, new AttachmentOwnerRules("marketplaces", ["application/xml"],
            BemAqui.Fiscal.Contracts.IOutsideInvoiceReader.MaxBytes, OwnerExists: ChannelOrderExists, ReadAction: "view_buyer_data", WriteAction: "edit", CanAttach: ExternalInvoiceOnly,
            AuditReads: true, CheckedOnly: true));
        // MKT-00p2: a emissão sem clique por consentimento da conta (rotas, rodada e jobs; a chave da plataforma em Marketplaces:AutoInvoice).
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceOptions.Section));
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceOptions>();
        }

        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceRunner>();
        services.TryAddTransient<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceJob>();
        services.TryAddTransient<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceRecurringJob>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, BemAqui.Marketplaces.Application.Orders.MarketplacesPersonalDataProvider>());
        services.AddAuditableEntity<ChannelOrder>("marketplaces");
        // MKT-00j2: pendências e saídas, o acompanhamento (saldo que entra e prazo) e os parâmetros dos pedidos.
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderPendingService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderFollowUp>();
        services.AddAuditableEntity<ChannelOrderSettings>("marketplaces");
        // Revisão M3: a pendência guarda quem viu, quem fez e quando reabriu; a auditoria tem o antes e depois.
        services.AddAuditableEntity<ChannelOrderPending>("marketplaces");
        // MKT-00k1: cancelamento vindo do canal e as ocorrências (reclamação, devolução, mediação, estorno e cancelamento parcial).
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelOrderCancellation>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelIncidentRecorder>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.ChannelIncidentService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, BemAqui.Marketplaces.Application.Orders.MarketplacesAgendaSource>());
        services.AddAuditableEntity<ChannelOrderIncident>("marketplaces");
        // MKT-00o: dado do comprador por permissão, prazo de guarda e eliminação.
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.BuyerDataService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.IBuyerDataPurgeCheckpoint, BemAqui.Marketplaces.Application.Orders.NoBuyerDataPurgeCheckpoint>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Orders.BuyerDataPurger>();

        // MKT-00g1: estoque publicado (cálculo, chaves e prévia). Nada aqui chama o canal: o envio é da MKT-00g2.
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Stock.PublishedStockOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Stock.PublishedStockOptions.Section));
            // MKT-00g2 CA 8: o alvo do movimento à chamada também aceita a chave da história (Marketplaces:StockPublishTargetSeconds).
            if (int.TryParse(configuration["Marketplaces:StockPublishTargetSeconds"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var targetSeconds) && targetSeconds > 0)
            {
                services.PostConfigure<BemAqui.Marketplaces.Application.Stock.PublishedStockOptions>(o => o.TargetSeconds = targetSeconds);
            }
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Stock.PublishedStockOptions>();
        }

        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.PublishedStockCalculator>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.PublishedStockService>();
        // MKT-00g2: envio por evento, conferência e disjuntor. Os executores são os únicos que chamam o conector; o interesse responde ao Inventory pelo contrato.
        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.StockSignals>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.StockSendSupport>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.StockSendService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Stock.PublishStockExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Stock.StockSweepExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Inventory.Contracts.IStockAvailabilityInterest, BemAqui.Marketplaces.Application.Stock.MarketplacesStockInterest>());
        services.AddAuditableEntity<SafetyStockOverride>("marketplaces");
        // MKT-00h: preço publicado. Mesma fila, mesmo estado (published_states) e mesmos retidos do estoque; só os executores chamam o conector.
        services.TryAddScoped<BemAqui.Marketplaces.Application.Stock.PublishedStateStore>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Price.PublishedPriceCalculator>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Price.PriceSendSupport>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Price.PriceSignals>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Price.PublishedPriceService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Price.PublishPriceExecutor>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Price.PriceSweepExecutor>());

        services.AddAuditableEntity<ChannelFeeAccount>("marketplaces");
        // MKT-00n: Resultado do canal (só leitura) e o imposto estimado da conta; o consumidor do imposto da nota é registrado no Host.
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Results.ChannelResultOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Results.ChannelResultOptions.Section));
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Results.ChannelResultOptions>();
        }

        services.TryAddScoped<BemAqui.Marketplaces.Application.Results.ChannelResultService>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Results.ChannelEstimatedTaxService>();

        // MKT-00m1: repasses (importar pela fila ou por arquivo enviado por pessoa, conferir e mostrar). Só leitura no Financeiro; nada é baixado nem lançado aqui.
        if (configuration is not null)
        {
            services.Configure<BemAqui.Marketplaces.Application.Payouts.PayoutOptions>(configuration.GetSection(BemAqui.Marketplaces.Application.Payouts.PayoutOptions.Section));
        }
        else
        {
            services.AddOptions<BemAqui.Marketplaces.Application.Payouts.PayoutOptions>();
        }

        services.TryAddScoped<PayoutFileReader>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Payouts.ChannelPayoutImporter>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Payouts.ChannelPayoutUploads>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Payouts.ChannelPayoutQueries>();
        services.TryAddScoped<BemAqui.Marketplaces.Application.Payouts.ChannelPayoutConfirmation>(); // MKT-00m2
        services.TryAddScoped<BemAqui.Marketplaces.Application.Payouts.PayoutAttachmentPurger>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISyncExecutor, BemAqui.Marketplaces.Application.Payouts.ImportPayoutsExecutor>());
        services.AddAuditableEntity<PayoutImport>("marketplaces");
        // O relatório bruto tem dado do comprador (S-7): ler exige view_buyer_data e é auditado; só entra pela importação (a rota genérica de anexo recusa).
        services.AddAttachmentOwner(BemAqui.Marketplaces.Application.Payouts.ChannelPayoutUploads.AttachmentOwner, new AttachmentOwnerRules("marketplaces", ["text/csv"], 5L * 1024 * 1024,
            OwnerExists: PayoutImportExists, ReadAction: "view_buyer_data", WriteAction: "edit", CanAttach: PayoutImportOnly, AuditReads: true));
        return services;
    }

    private static async Task<bool> PayoutImportExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IMarketplacesDb>().PayoutImports.AnyAsync(i => i.Id == id, cancellationToken);

    private static async Task<bool> ChannelOrderExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IMarketplacesDb>().ChannelOrders.AnyAsync(o => o.Id == id, cancellationToken);

    private static Task<BemAqui.SharedKernel.Error?> ExternalInvoiceOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<BemAqui.SharedKernel.Error?>(BemAqui.SharedKernel.Error.Validation("attachment.system_only", "O XML da nota entra só por \"Enviar o XML da nota\" no pedido."));

    private static Task<BemAqui.SharedKernel.Error?> PayoutImportOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<BemAqui.SharedKernel.Error?>(BemAqui.SharedKernel.Error.Validation("attachment.system_only", "O relatório do canal entra só pela tela Repasses."));
}

/// <summary>Constrói o registro na subida: conector duplicado, código inválido ou módulo do canal inválido derrubam a aplicação com o motivo (CA 10).</summary>
internal sealed class ConnectorRegistryStartupCheck(ConnectorRegistry registry) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = registry.Connectors;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
