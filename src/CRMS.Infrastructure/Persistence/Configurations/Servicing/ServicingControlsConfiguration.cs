using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

public class FinancialSwitchConfiguration : IEntityTypeConfiguration<FinancialSwitch>
{
    public void Configure(EntityTypeBuilder<FinancialSwitch> builder)
    {
        builder.ToTable("FinancialSwitches");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.Environment).HasMaxLength(50);
        builder.Property(x => x.ProgrammeScope).HasMaxLength(500);
        builder.Property(x => x.ProductScope).HasMaxLength(500);
        builder.Property(x => x.ApprovalReference).HasMaxLength(200);
        builder.Property(x => x.DeactivationProcedure).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.ActivatedByName).HasMaxLength(200);
        builder.Property(x => x.DeactivatedByName).HasMaxLength(200);

        builder.Property(x => x.PendingEnvironment).HasMaxLength(50);
        builder.Property(x => x.PendingProgrammeScope).HasMaxLength(500);
        builder.Property(x => x.PendingProductScope).HasMaxLength(500);
        builder.Property(x => x.PendingApprovalReference).HasMaxLength(200);
        builder.Property(x => x.PendingReason).HasMaxLength(2000);
        builder.Property(x => x.PendingRequestedByName).HasMaxLength(200);

        // Activation phase, pilot scope and limits (CRMS-LR-020 §11); null on every switch before phases existed.
        builder.Property(x => x.Phase).HasConversion<string>().HasMaxLength(30);
        // Scope lists are longtext, not varchar: this table already declares ~10,600 utf8mb4 varchar
        // characters, and four more long varchars would push its worst-case row past MySQL's
        // 65,535-byte limit (error 1118). TEXT is stored off-row and counts only its pointer.
        builder.Property(x => x.BranchScope).HasColumnType("longtext");
        builder.Property(x => x.FacilityScope).HasColumnType("longtext");
        builder.Property(x => x.MaxAmountPerPosting).HasPrecision(18, 2);
        builder.Property(x => x.PendingPhase).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.PendingBranchScope).HasColumnType("longtext");
        builder.Property(x => x.PendingFacilityScope).HasColumnType("longtext");
        builder.Property(x => x.PendingMaxAmountPerPosting).HasPrecision(18, 2);
        builder.Ignore(x => x.EffectivePhase);
        builder.Ignore(x => x.HasPilotLimits);

        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.Property(x => x.ModifiedBy).HasMaxLength(100);

        // Two decisions on the same request both read revision N; only the save that still finds N lands.
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => x.Name).IsUnique();

        // History is never deleted with its switch.
        builder.HasMany(x => x.Changes)
            .WithOne()
            .HasForeignKey(c => c.FinancialSwitchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.HasPendingChange);
        builder.Ignore(x => x.ProgrammeScopeList);
        builder.Ignore(x => x.ProductScopeList);
    }
}

public class FinancialSwitchChangeConfiguration : IEntityTypeConfiguration<FinancialSwitchChange>
{
    public void Configure(EntityTypeBuilder<FinancialSwitchChange> builder)
    {
        builder.ToTable("FinancialSwitchChanges");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SwitchName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Action).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Environment).HasMaxLength(50);
        builder.Property(x => x.ProgrammeScope).HasMaxLength(500);
        builder.Property(x => x.ProductScope).HasMaxLength(500);
        builder.Property(x => x.ApprovalReference).HasMaxLength(200);
        builder.Property(x => x.Reason).HasMaxLength(4000);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Phase).HasConversion<string>().HasMaxLength(30);
        // Longtext like the switch's own scope columns, so this row also stays clear of the row limit.
        builder.Property(x => x.BranchScope).HasColumnType("longtext");
        builder.Property(x => x.FacilityScope).HasColumnType("longtext");
        builder.Property(x => x.MaxAmountPerPosting).HasPrecision(18, 2);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.HasIndex(x => new { x.FinancialSwitchId, x.OccurredAt });
    }
}

public class ServicingPolicyVersionConfiguration : IEntityTypeConfiguration<ServicingPolicyVersion>
{
    public void Configure(EntityTypeBuilder<ServicingPolicyVersion> builder)
    {
        builder.ToTable("ServicingPolicyVersions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Key).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ValueJson).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Reason).HasMaxLength(2000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(2000);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.Property(x => x.Revision).IsConcurrencyToken();

        // One number per version of a setting: two makers drafting at once cannot both take v3.
        builder.HasIndex(x => new { x.Key, x.Version }).IsUnique();
        builder.HasIndex(x => new { x.Key, x.Status });

        builder.Ignore(x => x.DomainEvents);
    }
}
