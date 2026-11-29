using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Commercial.Infrastructure;

/// <summary>
/// Horas lançadas nas etapas do projeto de serviço (EXE-04a): consulta por projeto e etapa, e pela soma do dia do funcionário (24 h, CA 4), só nos
/// lançamentos vigentes (não excluídos).
/// </summary>
internal sealed class ProjectTimeEntryConfiguration : IEntityTypeConfiguration<ProjectTimeEntry>
{
    public void Configure(EntityTypeBuilder<ProjectTimeEntry> b)
    {
        b.ToTable("project_time_entries", CommercialSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_project_time_entries_minutes", $"minutes BETWEEN {ProjectTimeRules.MinMinutes} AND {ProjectTimeRules.MaxMinutes}");
            t.HasCheckConstraint("ck_project_time_entries_origin", "origin IN ('Manual', 'Timer')");
        });
        b.Property(e => e.Description).HasMaxLength(ProjectTimeRules.MaxDescription);
        b.Property(e => e.HourlyCostSnapshot).HasPrecision(18, 6);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Reason).HasMaxLength(ProjectTimeRules.MaxReason);
        b.Property(e => e.CorrectionReason).HasMaxLength(ProjectTimeRules.MaxReason);
        b.Property(e => e.DeletionReason).HasMaxLength(ProjectTimeRules.MaxReason);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProjectServiceStage>().WithMany().HasForeignKey(e => e.StageId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProjectId, e.StageId });
        b.HasIndex(e => new { e.EmployeeId, e.WorkDate }).HasFilter("deleted_at IS NULL");
    }
}

/// <summary>Cronômetro aberto (EXE-04b CA 1): um por funcionário (índice único); consulta por projeto para a parada automática (CA 3).</summary>
internal sealed class ProjectTimerConfiguration : IEntityTypeConfiguration<ProjectTimer>
{
    public void Configure(EntityTypeBuilder<ProjectTimer> b)
    {
        b.ToTable("project_timers", CommercialSchema.Name);
        b.HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProjectServiceStage>().WithMany().HasForeignKey(e => e.StageId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.EmployeeId).IsUnique();
        b.HasIndex(e => e.ProjectId);
    }
}

/// <summary>Histórico do custo do lançamento (EXE-04b CA 7): só inserção, uma linha por versão da razão (índice único).</summary>
internal sealed class TimeEntryCostHistoryConfiguration : IEntityTypeConfiguration<TimeEntryCostHistory>
{
    public void Configure(EntityTypeBuilder<TimeEntryCostHistory> b)
    {
        b.ToTable("time_entry_cost_history", CommercialSchema.Name);
        b.Property(e => e.PreviousHourlyCost).HasPrecision(18, 6);
        b.Property(e => e.HourlyCost).HasPrecision(18, 6);
        b.Property(e => e.PreviousAmount).HasPrecision(18, 2);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Reason).HasConversion<string>().HasMaxLength(32);
        b.HasOne<ProjectTimeEntry>().WithMany().HasForeignKey(e => e.TimeEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.TimeEntryId, e.Seq }).IsUnique();
    }
}
