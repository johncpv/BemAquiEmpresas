using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>
/// Anotações dos passos de fora do checklist do Inter (ITG-03): uma por integração, passo e conta, com a "sem conta" (nula) também única
/// (<c>NULLS NOT DISTINCT</c>). A conta é do próprio tenant (FK restrita).
/// </summary>
internal sealed class IntegrationOutsideStepConfiguration : IEntityTypeConfiguration<IntegrationOutsideStep>
{
    public void Configure(EntityTypeBuilder<IntegrationOutsideStep> b)
    {
        b.ToTable("integration_outside_steps", FinanceSchema.Name);
        b.Property(e => e.IntegrationKey).HasMaxLength(40);
        b.Property(e => e.StepKey).HasMaxLength(40);
        b.HasIndex(e => new { e.IntegrationKey, e.StepKey, e.BankAccountId }).IsUnique().AreNullsDistinct(false)
            .HasDatabaseName("ix_integration_outside_steps_key_step_account");
        b.HasOne<BankAccount>().WithMany().HasForeignKey(e => e.BankAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
