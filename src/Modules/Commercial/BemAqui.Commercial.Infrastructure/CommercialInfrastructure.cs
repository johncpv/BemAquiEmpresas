using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Commercial.Infrastructure;

public static class CommercialInfrastructure
{
    /// <summary>Orçamentos (COM-01a), contratos e projetos (COM-04a): serviços, parâmetros, uso dos cadastros, histórico e anexos.</summary>
    public static IServiceCollection AddCommercialInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<QuotePricingSource>();
        services.TryAddScoped<QuoteConfigurationGate>(); // CFG-03b: a trava de validação do memorial
        services.TryAddScoped<BemAqui.Configurator.Contracts.IQuoteItemOrigins, QuoteItemOrigins>();
        services.TryAddScoped<BemAqui.Configurator.Contracts.IProjectItemOrigins, ProjectItemOrigins>(); // CFG-03d
        services.TryAddScoped<QuoteSpecificationService>(); // CFG-03d: a especificação dos PDFs (viva ou a cópia do item)
        services.TryAddScoped<ConfigurationProjectLinker>(); // CFG-03d: refaz o vínculo pendente do memorial com o projeto
        services.TryAddScoped<ConfigurationValidatedConsumer>();
        services.TryAddScoped<ConfigurationRevisedConsumer>(); // CFG-04b: avisa o gerente do projeto
        services.TryAddScoped<ProjectSpecificationService>(); // CFG-04b: bloco "Especificação" do Projeto 360
        services.TryAddScoped<QuoteService>();
        services.TryAddScoped<QuoteTermsService>(); // COM-10a
        // CAD-07 (revisão de segurança B3): o Parties só apaga o logo trocado que nenhum documento aprovado congelou.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPartyLogoReferences, CommercialPartyLogoReferences>());
        // ATD-03b: pedido de orçamento pelo aplicativo, com o teto diário em Integrations:QuoteRequestDailyCap.
        services.TryAddScoped<QuoteRequestService>();
        services.AddOptions<QuoteRequestOptions>().BindConfiguration(QuoteRequestOptions.Section);
        // PLN-05: simulação de prazo do orçamento pelo motor do Production (IProductionSchedule), sem gravar.
        services.TryAddScoped<QuoteScheduleSimulationService>();
        // Resumo do funil para o painel do proprietário (DSH-01a, ADR 0028 §1).
        services.TryAddScoped<IQuoteFunnel, QuoteFunnelContract>();
        services.TryAddScoped<QuoteLookups>();
        services.TryAddScoped<QuoteExpiry>();
        // PDF e envio (COM-03): anexos do orçamento por revisão; o PDF gerado sai como anexo do sistema.
        services.TryAddScoped<BemAqui.BuildingBlocks.Pdf.IPdfRenderer, BemAqui.BuildingBlocks.Pdf.QuestPdfRenderer>();
        services.TryAddScoped<BemAqui.Commercial.Application.Documents.QuoteDocumentService>();
        services.TryAddScoped<BemAqui.Commercial.Application.Documents.ContractDocumentService>();
        // EXE-06: termo de aceite do projeto de serviço, só arquivo do sistema (ninguém envia arquivo para este dono).
        services.TryAddScoped<BemAqui.Commercial.Application.Documents.AcceptanceTermService>();
        services.AddAttachmentOwner(BemAqui.Commercial.Application.Documents.AcceptanceTermService.OwnerType, new AttachmentOwnerRules("projects", ["application/pdf"], 25 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<ICommercialDb>().Projects.AnyAsync(p => p.Id == id && p.ExecutionKind == ExecutionKind.Service, ct),
            ReadAction: "view", WriteAction: "approve",
            CanAttach: (_, _, _) => Task.FromResult<BemAqui.SharedKernel.Error?>(BemAqui.SharedKernel.Error.Conflict("attachment_owner_generated", "O termo de aceite é gerado pelo sistema. Use Termo de aceite no projeto."))));
        services.TryAddScoped<BemAqui.Commercial.Application.Exports.CommercialExportService>();
        services.AddAuditableEntity<QuoteDispatch>("quotes");
        // LGPD-01a: onde o titular aparece no Comercial (documentos e envios por e-mail).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, CommercialPersonalDataProvider>());
        services.AddAttachmentOwner(BemAqui.Commercial.Application.Documents.QuoteDocumentService.OwnerType, new AttachmentOwnerRules("quotes",
            ["application/pdf", "image/png", "image/jpeg", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/acad", "application/dxf"],
            25 * 1024 * 1024, OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<ICommercialDb>().Quotes.AnyAsync(q => q.Id == id, ct)));
        services.TryAddScoped<CommercialParametersService>();
        services.TryAddScoped<ICommercialParameters>(sp => sp.GetRequiredService<CommercialParametersService>());
        services.TryAddScoped<QuoteApprovalService>();
        services.TryAddScoped<ContractService>();
        services.TryAddScoped<PartnerContractService>(); // INT-07b
        services.TryAddScoped<SubscriptionUsageService>(); // REC-01g
        services.TryAddScoped<ContractResultService>();
        services.TryAddScoped<ProjectService>();
        // COM-09: edição direta do custo orçado, com motivo e trilha.
        services.TryAddScoped<ProjectBudgetService>();
        // Orçado × realizado e margem (DSH-02): um cálculo só para a aba Custos, o relatório e o painel do dono.
        services.TryAddScoped<ProjectMarginService>();
        services.TryAddScoped<IProjectMargins>(sp => sp.GetRequiredService<ProjectMarginService>());
        // EXP-05 CA 5: resumo do projeto em PDF, com os blocos de custo e financeiro pela permissão.
        services.TryAddScoped<BemAqui.Commercial.Application.Documents.ProjectSummaryDocumentService>();
        // EST-03 CA 11: recomposição do custo de material das saídas com projeto anteriores ao consumidor (D3).
        services.TryAddScoped<MaterialCostBackfill>();
        // EXE-01a: projeto de serviço (iniciar, entregar, aceite do cliente) e o ajuste automático do tipo dos projetos anteriores (CA 5).
        services.TryAddScoped<ProjectExecutionService>();
        services.TryAddScoped<ExecutionKindBackfill>();
        // EXE-02: modelos de etapas do projeto de serviço, o contrato para a EXE-03a/05b e o pacote do perfil Serviços.
        services.TryAddScoped<StageTemplateService>();
        services.TryAddScoped<IStageTemplates>(sp => sp.GetRequiredService<StageTemplateService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.IProfileSeedPackage, ProjectsServicesSeedPackage>());
        services.AddAuditableEntity<StageTemplate>("projects");
        services.AddAuditableEntity<StageTemplateStep>("projects");
        services.AddAuditableEntity<StageTemplateItem>("projects");
        // EXE-03a: etapas do projeto de serviço; a checagem de marcos por etapa passa sempre até a EXE-05a trocar a implementação.
        services.TryAddScoped<ProjectStageService>();
        services.TryAddScoped<IStageMilestoneGuard, ContractStageMilestoneGuard>();
        services.TryAddScoped<MilestoneStages>();
        services.AddAuditableEntity<ProjectServiceStage>("projects");
        services.AddAuditableEntity<ProjectServiceStageCheck>("projects");
        // EXE-04a: horas por etapa com o custo na razão; descrição mascarada e custo fora do diff da auditoria.
        services.TryAddScoped<ProjectTimeService>();
        // EXE-04b: cronômetro (parada manual e automática) e a fonte da Minha pauta das horas.
        services.TryAddScoped<ProjectTimeTimers>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, ProjectTimeAgendaSource>());
        services.AddAuditableEntity<ProjectTimeEntry>("projects");
        // REC-01a: plano de assinatura no orçamento e assinaturas do contrato; o módulo fica fora do menu até a primeira assinatura (IModuleSetupState).
        services.TryAddScoped<QuoteSubscriptionPlans>();
        services.TryAddScoped<ContractSubscriptionService>();
        services.TryAddScoped<SubscriptionMigrationService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Modules.IModuleSetupState, ContractSubscriptionService>());
        services.AddAuditableEntity<QuoteSubscription>("subscriptions");
        services.AddAuditableEntity<ContractSubscription>("subscriptions");
        // REC-01b: leitura pública para a cobrança do Finance e a ativação por data no job diário.
        services.TryAddScoped<BemAqui.Commercial.Contracts.ISubscriptionReader, SubscriptionReader>();
        services.TryAddScoped<SubscriptionStartService>();
        // REC-01d: reajuste anual. Índices pelo BCB (allowlist, tempo limite, sem log do HttpClient, cache), propostas, confirmação e a pauta.
        services.AddMemoryCache();
        services.AddHttpClient(BcbIndexProvider.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => BcbIndexProvider.CreateHandler())
            .RemoveAllLoggers();
        services.TryAddScoped<IIndexProvider, BcbIndexProvider>();
        services.TryAddScoped<IndexValueStore>();
        services.TryAddScoped<SubscriptionAdjustmentService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, SubscriptionsAgendaSource>());
        services.AddAuditableEntity<SubscriptionAdjustment>("subscriptions");
        // REC-01e: ciclo de vida da assinatura (suspensão, troca, cancelamento e multa, encerramento) e o histórico auditado.
        services.TryAddScoped<SubscriptionLifecycleService>();
        services.TryAddScoped<SubscriptionLifecycleDailyService>();
        services.TryAddScoped<ContractCompletionConsumer>();
        services.AddAuditableEntity<SubscriptionChange>("subscriptions");
        services.AddAuditableEntity<IndexValue>("subscriptions");
        // REC-01f: painel de receita recorrente (função única RecurringRevenue), a projeção diária e a leitura pública para o painel do proprietário e a EXE-07.
        services.TryAddScoped<RecurringRevenueLoader>();
        services.TryAddScoped<RecurringRevenueService>();
        services.AddOptions<RecurringRevenueCacheOptions>().BindConfiguration(RecurringRevenueCacheOptions.Section);
        services.TryAddScoped<MrrSnapshotService>();
        services.TryAddScoped<BemAqui.Commercial.Contracts.IRecurringRevenueReader, MrrSnapshotService>();
        services.TryAddScoped<AmendmentService>();
        services.TryAddScoped<AmendmentTermsHandler>(); // COM-10b
        // Minha pauta (DSH-04): aditivo aguardando aprovação (projects) e orçamentos vencendo (quotes).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, ProjectsAgendaSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, QuotesAgendaSource>());
        services.TryAddScoped<IProjects>(sp => sp.GetRequiredService<ProjectService>());
        services.TryAddScoped<IContracts>(sp => sp.GetRequiredService<ProjectService>());
        services.TryAddScoped<CommercialUsage>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPartyUsageProvider, CommercialUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IItemUsageProvider, CommercialUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkCenterUsageProvider, CommercialUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Engineering.Contracts.IRoutingTemplateUsageProvider, CommercialUsage>());
        services.AddAuditableEntity<Quote>("quotes");
        services.AddAuditableEntity<QuoteItem>("quotes");
        services.AddAuditableEntity<QuoteItemCost>("quotes", "view_cost");
        services.AddAuditableEntity<QuoteMilestone>("quotes");
        services.AddAuditableEntity<CommercialParameter>("settings");
        services.AddAuditableEntity<Contract>("projects");
        services.AddAuditableEntity<ContractMilestone>("projects");
        services.AddAuditableEntity<ContractExternalRef>("projects"); // INT-07b
        // INT-14a: o Finance liga as linhas do lote de liquidação ao contrato externo; AddScoped prevalece sobre o IPartnerContractDirectory.None do Finance.
        services.AddScoped<BemAqui.Commercial.Contracts.IPartnerContractDirectory, PartnerContractDirectory>();
        services.AddAuditableEntity<ContractExternalAgreement>("projects");
        services.AddAuditableEntity<Project>("projects");
        services.AddAuditableEntity<ProjectItem>("projects");
        services.AddAuditableEntity<ProjectAcceptance>("projects");
        services.AddAuditableEntity<ProjectRefusal>("projects");
        services.AddAuditableEntity<ProjectBudget>("projects", "view_cost");
        services.AddAuditableEntity<ProjectBudgetRevision>("projects", "view_cost");
        services.AddAuditableEntity<ContractAmendment>("projects");
        services.AddAuditableEntity<ContractAmendmentMilestone>("projects");
        services.AddAuditableEntity<ContractAmendmentReduction>("projects");

        // Contrato assinado (CA 15): só PDF até 25 MB; o anterior fica no histórico de anexos.
        services.AddAttachmentOwner(ContractService.AttachmentOwner, new AttachmentOwnerRules("projects", ["application/pdf"], 25 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<ICommercialDb>().Contracts.AnyAsync(c => c.Id == id, ct),
            ReadAction: "view", WriteAction: "edit"));

        // Documentos do projeto (COM-05 CA 11): tipos e tamanho da ADR 0019 §7.
        services.AddAttachmentOwner(ProjectService.AttachmentOwner, new AttachmentOwnerRules("projects", ["application/pdf", "image/png", "image/jpeg"], 25 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<ICommercialDb>().Projects.AnyAsync(p => p.Id == id, ct),
            ReadAction: "view", WriteAction: "edit"));

        // Termo de aceite do cliente (EXE-01a CA 13 e 25): PDF ou imagem até 25 MB; enviar exige a ação própria register_acceptance.
        services.AddAttachmentOwner(ProjectExecutionService.AcceptanceAttachmentOwner, new AttachmentOwnerRules("projects", ["application/pdf", "image/png", "image/jpeg"], 25 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<ICommercialDb>().Projects.AnyAsync(p => p.Id == id && p.ExecutionKind == ExecutionKind.Service, ct),
            ReadAction: "view", WriteAction: "register_acceptance"));
        return services;
    }
}
