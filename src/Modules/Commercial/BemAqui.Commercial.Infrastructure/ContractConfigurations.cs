using BemAqui.BuildingBlocks.Terms;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Commercial.Infrastructure;

internal sealed class ContractConfiguration : IEntityTypeConfiguration<Contract>
{
    public void Configure(EntityTypeBuilder<Contract> b)
    {
        b.ToTable("contracts", CommercialSchema.Name);
        b.Property(e => e.Number).HasMaxLength(20);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.TotalValue).HasPrecision(18, 2);
        b.Property(e => e.Snapshot).HasColumnType("jsonb");
        b.Property(e => e.Terms).HasColumnType("jsonb"); // COM-10a: cláusulas congeladas
        b.Property(e => e.CancelReason).HasMaxLength(500);
        b.Property(e => e.ExternalOrigin).HasMaxLength(120);
        b.HasOne<Quote>().WithMany().HasForeignKey(e => e.QuoteId).OnDelete(DeleteBehavior.Restrict);

        // Uma aprovação por orçamento (COM-04a CA 9): a concorrente para no índice, se passar do xmin.
        b.HasIndex(e => e.QuoteId).IsUnique().HasDatabaseName("ix_contracts_quote_id"); // nulo no contrato externo (INT-07b): índice único aceita vários nulos
        b.HasIndex(e => e.Number).IsUnique();
        b.HasIndex(e => e.PartyId);
    }
}

internal sealed class ContractMilestoneConfiguration : IEntityTypeConfiguration<ContractMilestone>
{
    public void Configure(EntityTypeBuilder<ContractMilestone> b)
    {
        b.ToTable("contract_milestones", CommercialSchema.Name, t => t.HasCheckConstraint("ck_contract_milestones_trigger_stage_code", MilestoneStageCheck.Sql));
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.Description).HasMaxLength(120);
        b.Property(e => e.Percent).HasPrecision(7, 4);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Trigger).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ContractId);
    }
}

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("projects", CommercialSchema.Name);
        b.Property(e => e.Number).HasMaxLength(20);
        b.Property(e => e.Name).HasMaxLength(200);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(12);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.Number).IsUnique();
        b.HasIndex(e => e.ContractId);
        b.HasIndex(e => e.PartyId);
        // EXE-01a CA 1: tipo e origem com padrão no banco (projetos anteriores à migration ficam Fabrication + Default até o ajuste automático).
        b.Property(e => e.ExecutionKind).HasConversion<string>().HasMaxLength(12).HasDefaultValue(ExecutionKind.Fabrication).HasSentinel(ExecutionKind.Fabrication);
        b.Property(e => e.ExecutionKindSource).HasConversion<string>().HasMaxLength(12).HasDefaultValue(ExecutionKindSource.Default).HasSentinel(ExecutionKindSource.Default);
        b.HasIndex(e => e.ExecutionKindSource).HasFilter("execution_kind_source = 'Default'").HasDatabaseName("ix_projects_execution_kind_source_default");
        // EXE-03a CA 1: o modelo de etapas copiado (o contador "Usado em {n} projetos" da EXE-02 lê por aqui).
        b.Property(e => e.StageTemplateName).HasMaxLength(BemAqui.Commercial.Application.StageTemplateRules.MaxName);
        b.HasIndex(e => e.StageTemplateId).HasFilter("stage_template_id IS NOT NULL");
    }
}

/// <summary>
/// Aceite do cliente (EXE-01a): único por (projeto, versão) e um só vigente por projeto (índice parcial). Só inclusão; o desfazer marca a linha.
/// </summary>
internal sealed class ProjectAcceptanceConfiguration : IEntityTypeConfiguration<ProjectAcceptance>
{
    public const string ActiveIndex = "ix_project_acceptances_project_id_active";

    public void Configure(EntityTypeBuilder<ProjectAcceptance> b)
    {
        b.ToTable("project_acceptances", CommercialSchema.Name);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.AcceptedByName).HasMaxLength(ProjectAcceptance.NameMaxLength);
        b.Property(e => e.AcceptedByRole).HasMaxLength(ProjectAcceptance.RoleMaxLength);
        b.Property(e => e.BackdateReason).HasMaxLength(ProjectAcceptance.ReasonMaxLength);
        b.Property(e => e.RevertReason).HasMaxLength(ProjectAcceptance.ReasonMaxLength);
        b.Ignore(e => e.IsActive);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProjectId, e.Version }).IsUnique();
        b.HasIndex(e => e.ProjectId).IsUnique().HasFilter("reverted_at IS NULL").HasDatabaseName(ActiveIndex);
    }
}

/// <summary>Recusa do cliente (EXE-06): só inclusão, numerada por projeto (único por projeto e número).</summary>
internal sealed class ProjectRefusalConfiguration : IEntityTypeConfiguration<ProjectRefusal>
{
    public void Configure(EntityTypeBuilder<ProjectRefusal> b)
    {
        b.ToTable("project_refusals", CommercialSchema.Name);
        b.Property(e => e.Reason).HasMaxLength(ProjectRefusal.ReasonMaxLength).IsRequired();
        b.Property(e => e.ReturnStageCode).HasMaxLength(1).IsFixedLength().IsRequired();
        b.Property(e => e.ReturnStageName).HasMaxLength(StageTemplateRules.MaxStepName).IsRequired();
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProjectId, e.Sequence }).IsUnique();
    }
}

/// <summary>
/// Previsão de entrega do projeto (PLN-01b CA 7, ADR 0029): uma linha por projeto (<c>project_id</c> é a chave), fora da auditoria; o motivo é
/// código (até 32). A linha de <c>projects</c> não é tocada.
/// </summary>
internal sealed class ProjectForecastConfiguration : IEntityTypeConfiguration<ProjectForecast>
{
    public void Configure(EntityTypeBuilder<ProjectForecast> b)
    {
        b.ToTable("project_forecasts", CommercialSchema.Name);
        b.HasKey(e => e.ProjectId);
        b.Property(e => e.ProjectId).ValueGeneratedNever();
        b.Property(e => e.Reason).HasMaxLength(32);
        b.HasOne<Project>().WithOne().HasForeignKey<ProjectForecast>(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProjectItemConfiguration : IEntityTypeConfiguration<ProjectItem>
{
    public void Configure(EntityTypeBuilder<ProjectItem> b)
    {
        b.ToTable("project_items", CommercialSchema.Name);
        b.Property(e => e.Description).HasMaxLength(300);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<QuoteItem>().WithMany().HasForeignKey(e => e.QuoteItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ProjectId);
        b.HasIndex(e => e.QuoteItemId);
        b.HasIndex(e => e.RoutingTemplateId);
        b.HasIndex(e => e.ItemId);
        // CFG-03d: o memorial vendido do item (colunas anuláveis; o vínculo pendente é o que tem raiz e não tem data de vínculo).
        b.Property(e => e.ConfigurationLinkAttempts).HasDefaultValue(0);
        b.Property(e => e.ConfigurationLinkRefusal).HasMaxLength(80);
        b.HasIndex(e => e.ConfigurationRootId).HasFilter("configuration_root_id IS NOT NULL AND configuration_linked_at IS NULL").HasDatabaseName("ix_project_items_configuration_pending");
    }
}

internal sealed class ProjectBudgetConfiguration : IEntityTypeConfiguration<ProjectBudget>
{
    public void Configure(EntityTypeBuilder<ProjectBudget> b)
    {
        b.ToTable("project_budget", CommercialSchema.Name);
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.BudgetedAmount).HasPrecision(18, 2);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProjectId, e.CostType }).IsUnique();
    }
}

/// <summary>Edições diretas do custo orçado (COM-09): consulta pelo projeto, da mais recente à mais antiga.</summary>
internal sealed class ProjectBudgetRevisionConfiguration : IEntityTypeConfiguration<ProjectBudgetRevision>
{
    public void Configure(EntityTypeBuilder<ProjectBudgetRevision> b)
    {
        b.ToTable("project_budget_revisions", CommercialSchema.Name);
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.PreviousAmount).HasPrecision(18, 2);
        b.Property(e => e.NewAmount).HasPrecision(18, 2);
        b.Property(e => e.Reason).HasMaxLength(ProjectBudgetRevision.ReasonMaxLength);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProjectId, e.ChangedAt });
    }
}

/// <summary>Razão de diferenças (ADR 0025 §2, PRD-04 CA 7): único por <c>(source, source_id, seq)</c>; consulta por projeto e natureza.</summary>
internal sealed class ProjectCostConfiguration : IEntityTypeConfiguration<ProjectCost>
{
    public void Configure(EntityTypeBuilder<ProjectCost> b)
    {
        b.ToTable("project_costs", CommercialSchema.Name);
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.InvoiceAmount).HasPrecision(18, 2);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.Source, e.SourceId, e.Seq }).IsUnique();
        b.HasIndex(e => new { e.ProjectId, e.CostType });
        b.HasIndex(e => e.SourceId);
        // Marca de recomposição do relatório de margem (DSH-02 CA 6 e 18): só as linhas recompostas, poucas, sem varrer a razão inteira.
        b.HasIndex(e => e.ProjectId).HasFilter("is_backfill").HasDatabaseName("ix_project_costs_project_id_backfill");
    }
}

internal sealed class ContractAmendmentConfiguration : IEntityTypeConfiguration<ContractAmendment>
{
    public void Configure(EntityTypeBuilder<ContractAmendment> b)
    {
        b.HasTermsColumns(); // COM-10b: termos e condições
        b.ToTable("contract_amendments", CommercialSchema.Name);
        b.Property(e => e.Description).HasMaxLength(500);
        b.Property(e => e.ValueDelta).HasPrecision(18, 2);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.BudgetDeltas).HasColumnType("jsonb");
        b.Property(e => e.RejectionComment).HasMaxLength(500);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ContractId, e.Number }).IsUnique();
    }
}

internal sealed class ContractAmendmentMilestoneConfiguration : IEntityTypeConfiguration<ContractAmendmentMilestone>
{
    public void Configure(EntityTypeBuilder<ContractAmendmentMilestone> b)
    {
        b.ToTable("contract_amendment_milestones", CommercialSchema.Name, t => t.HasCheckConstraint("ck_contract_amendment_milestones_trigger_stage_code", MilestoneStageCheck.Sql));
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.Description).HasMaxLength(120);
        b.Property(e => e.Percent).HasPrecision(7, 4);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Trigger).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);
        b.HasOne<ContractAmendment>().WithMany().HasForeignKey(e => e.AmendmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.AmendmentId);
    }
}

internal sealed class ContractAmendmentReductionConfiguration : IEntityTypeConfiguration<ContractAmendmentReduction>
{
    public void Configure(EntityTypeBuilder<ContractAmendmentReduction> b)
    {
        b.ToTable("contract_amendment_reductions", CommercialSchema.Name);
        b.Property(e => e.NewAmount).HasPrecision(18, 2);
        b.HasOne<ContractAmendment>().WithMany().HasForeignKey(e => e.AmendmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AmendmentId, e.ReceivableId }).IsUnique();
    }
}

/// <summary>Ligação <c>externalId</c> ↔ contrato externo (INT-07b): única por aplicativo e <c>externalId</c>; um contrato ligado por cliente pagador e aplicativo é regra do serviço.</summary>
internal sealed class ContractExternalRefConfiguration : IEntityTypeConfiguration<ContractExternalRef>
{
    public const string AppExternalIndex = "ix_contract_external_refs_app_external";

    public void Configure(EntityTypeBuilder<ContractExternalRef> b)
    {
        b.ToTable("contract_external_refs", CommercialSchema.Name);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.ExternalId).HasMaxLength(ContractExternalRef.MaxExternalIdLength);
        b.Property(e => e.Category).HasMaxLength(ContractExternalRef.MaxCategoryLength);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AppId, e.ExternalId }).IsUnique().HasDatabaseName(AppExternalIndex);
        b.HasIndex(e => e.ContractId).IsUnique();
        // Um contrato por cliente pagador e aplicativo (CA 0).
        b.HasIndex(e => new { e.AppId, e.PartyId }).IsUnique().HasDatabaseName("ix_contract_external_refs_app_party");
    }
}

/// <summary>Acordos comerciais do contrato externo (INT-07b CA 0): só inclusão, numerados por ligação; um só vigente (sem <c>superseded_at</c>).</summary>
internal sealed class ContractExternalAgreementConfiguration : IEntityTypeConfiguration<ContractExternalAgreement>
{
    public void Configure(EntityTypeBuilder<ContractExternalAgreement> b)
    {
        b.ToTable("contract_external_agreements", CommercialSchema.Name);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Reference).HasMaxLength(ContractExternalAgreement.MaxReferenceLength);
        b.HasOne<ContractExternalRef>().WithMany().HasForeignKey(e => e.RefId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.RefId, e.Sequence }).IsUnique();
        b.HasIndex(e => e.RefId).IsUnique().HasFilter("superseded_at IS NULL").HasDatabaseName("ix_contract_external_agreements_ref_id_current");
    }
}
