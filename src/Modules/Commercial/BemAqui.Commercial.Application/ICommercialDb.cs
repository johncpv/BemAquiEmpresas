using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Commercial.Application;

/// <summary>Dados do módulo Commercial (ADR 0006): os handlers do módulo só enxergam estas tabelas.</summary>
public interface ICommercialDb
{
    DbSet<Quote> Quotes { get; }

    DbSet<QuoteItem> QuoteItems { get; }

    DbSet<QuoteItemCost> QuoteItemCosts { get; }

    DbSet<QuoteMilestone> QuoteMilestones { get; }

    DbSet<QuoteDispatch> QuoteDispatches { get; }

    DbSet<CommercialParameter> CommercialParameters { get; }

    DbSet<Contract> Contracts { get; }

    DbSet<ContractMilestone> ContractMilestones { get; }

    /// <summary>Ligação do contrato externo com o aplicativo parceiro e os acordos comerciais dele (INT-07b).</summary>
    DbSet<ContractExternalRef> ContractExternalRefs { get; }

    DbSet<ContractExternalAgreement> ContractExternalAgreements { get; }

    DbSet<Project> Projects { get; }

    DbSet<ProjectItem> ProjectItems { get; }

    DbSet<ProjectBudget> ProjectBudgets { get; }

    /// <summary>Edições diretas do custo orçado (COM-09): só inclusão.</summary>
    DbSet<ProjectBudgetRevision> ProjectBudgetRevisions { get; }

    /// <summary>Aceites do cliente no projeto de serviço (EXE-01a): só inclusão; o desfazer marca a linha.</summary>
    DbSet<ProjectAcceptance> ProjectAcceptances { get; }

    /// <summary>Recusas do cliente no projeto de serviço (EXE-06): só inclusão.</summary>
    DbSet<ProjectRefusal> ProjectRefusals { get; }

    DbSet<ProjectCost> ProjectCosts { get; }

    /// <summary>Previsão de entrega do projeto (PLN-01b), escrita só pelo consumidor do <c>ProjectForecastChanged</c>.</summary>
    DbSet<ProjectForecast> ProjectForecasts { get; }

    DbSet<ContractAmendment> ContractAmendments { get; }

    DbSet<ContractAmendmentMilestone> ContractAmendmentMilestones { get; }

    DbSet<ContractAmendmentReduction> ContractAmendmentReductions { get; }

    /// <summary>Modelos de etapas do projeto de serviço (EXE-02), com as etapas e os itens de serviço vinculados.</summary>
    DbSet<StageTemplate> StageTemplates { get; }

    DbSet<StageTemplateStep> StageTemplateSteps { get; }

    DbSet<StageTemplateItem> StageTemplateItems { get; }

    /// <summary>Etapas do projeto de serviço e o checklist de cada uma (EXE-03a).</summary>
    DbSet<ProjectServiceStage> ProjectServiceStages { get; }

    DbSet<ProjectServiceStageCheck> ProjectServiceStageChecks { get; }

    /// <summary>Horas lançadas nas etapas do projeto de serviço (EXE-04a).</summary>
    DbSet<ProjectTimeEntry> ProjectTimeEntries { get; }
    /// <summary>Condições da assinatura no orçamento e assinaturas do contrato (REC-01a).</summary>
    DbSet<QuoteSubscription> QuoteSubscriptions { get; }

    DbSet<ContractSubscription> ContractSubscriptions { get; }

    /// <summary>Variação mensal dos índices (REC-01d) e propostas de reajuste anual, uma por aniversário.</summary>
    DbSet<IndexValue> IndexValues { get; }

    DbSet<SubscriptionAdjustment> SubscriptionAdjustments { get; }

    /// <summary>REC-01e: histórico da assinatura (troca de plano, suspensão, cancelamento, multa dispensada, encerramento).</summary>
    DbSet<SubscriptionChange> SubscriptionChanges { get; }

    /// <summary>REC-01f: projeção diária da receita recorrente (uma linha por dia).</summary>
    DbSet<MrrSnapshot> MrrSnapshots { get; }

    /// <summary>REC-01g: itens da assinatura (quantidade × preço) e o uso de cada competência.</summary>
    DbSet<SubscriptionItem> SubscriptionItems { get; }

    DbSet<SubscriptionUsage> SubscriptionUsages { get; }

    DbSet<SubscriptionUsageLine> SubscriptionUsageLines { get; }

    /// <summary>Cronômetros abertos, um por funcionário (EXE-04b).</summary>
    DbSet<ProjectTimer> ProjectTimers { get; }

    /// <summary>Histórico do custo dos lançamentos de horas, só inserção (EXE-04b).</summary>
    DbSet<TimeEntryCostHistory> TimeEntryCostHistory { get; }

    DatabaseFacade Database { get; }

    /// <summary>REC-01d: o job descarta a inclusão que perdeu a corrida no índice único e segue com as outras assinaturas.</summary>
    ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}
