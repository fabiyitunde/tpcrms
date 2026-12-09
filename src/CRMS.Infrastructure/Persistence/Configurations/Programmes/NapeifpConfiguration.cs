using CRMS.Domain.Aggregates.Programmes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Programmes;

// NAPEIFP's tables (CRMS-LR-019 slice B). Every enum by name; every amount decimal(18,2); the unique indexes are the duplicate guard: one
// unit of an asset type per serial number (NAP-004), one asset per virtual account (ADP-014), one subsidy per asset, one ledger row per
// subsidy and sequence, and one confirmed REA receipt per bank reference (NAP-SUBSIDY).

public class ProgrammeAssetConfiguration : IEntityTypeConfiguration<ProgrammeAsset>
{
    public void Configure(EntityTypeBuilder<ProgrammeAsset> builder)
    {
        builder.ToTable("ProgrammeAssets");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ApplicationReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.AssetType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.OtherDescription).HasMaxLength(200);
        builder.Property(x => x.SerialNumber).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Manufacturer).HasMaxLength(100);
        builder.Property(x => x.Model).HasMaxLength(100);
        builder.Property(x => x.GrossCost).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.DeploymentState).HasMaxLength(100);
        builder.Property(x => x.DeploymentLga).HasMaxLength(100);
        builder.Property(x => x.DeploymentLocation).HasMaxLength(300);
        builder.Property(x => x.GpsCoordinates).HasMaxLength(60);
        builder.Property(x => x.BeneficiarySourceId).HasMaxLength(100);
        builder.Property(x => x.LeaseStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.LeaseInstalment).HasPrecision(18, 2);
        builder.Property(x => x.VirtualAccountNumber).HasMaxLength(34);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.InstallationReference).HasMaxLength(100);
        builder.Property(x => x.InstallationEvidenceHash).HasMaxLength(128);
        builder.Property(x => x.InstallationNote).HasMaxLength(1000);
        builder.Property(x => x.InstallationRecordedBy).HasMaxLength(200);
        builder.Property(x => x.InstallationVerifiedBy).HasMaxLength(200);
        builder.Property(x => x.RecordedBy).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Version).IsConcurrencyToken();

        // NAP-004, ADP-010, ADP-011: one unit per type and serial in a programme, so a unit is never financed or subsidised twice.
        builder.HasIndex(x => new { x.ProgrammeCode, x.AssetType, x.SerialNumber }).IsUnique();
        // ADP-014: a virtual account belongs to one asset (nulls are many).
        builder.HasIndex(x => x.VirtualAccountNumber).IsUnique();
        builder.HasIndex(x => x.ApplicationId);
        builder.HasIndex(x => x.BeneficiaryParticipantId);
        builder.Ignore(x => x.Reference);
        builder.Ignore(x => x.InstallationVerified);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeSubsidyConfiguration : IEntityTypeConfiguration<ProgrammeSubsidy>
{
    public void Configure(EntityTypeBuilder<ProgrammeSubsidy> builder)
    {
        builder.ToTable("ProgrammeSubsidies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.AssetReference).IsRequired().HasMaxLength(120);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.GrossCost).HasPrecision(18, 2);
        builder.Property(x => x.MaxPercent).HasPrecision(5, 2);
        builder.Property(x => x.EntitlementPercent).HasPrecision(5, 2);
        builder.Property(x => x.EntitlementAmount).HasPrecision(18, 2);
        builder.Property(x => x.Conditions).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.ReaApprovalReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.EntitlementRecordedBy).IsRequired().HasMaxLength(200);
        builder.Property(x => x.EntitlementApprovedBy).HasMaxLength(200);
        builder.Property(x => x.KpiReference).HasMaxLength(100);
        builder.Property(x => x.KpiVerifiedBy).HasMaxLength(200);
        builder.Property(x => x.ClaimReference).HasMaxLength(100);
        builder.Property(x => x.ClaimedAmount).HasPrecision(18, 2);
        builder.Property(x => x.PendingReceiptAmount).HasPrecision(18, 2);
        builder.Property(x => x.PendingReceiptReference).HasMaxLength(100);
        builder.Property(x => x.ReceivedAmount).HasPrecision(18, 2);
        builder.Property(x => x.AppliedToPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.TreatmentPendingAmount).HasPrecision(18, 2);
        builder.Property(x => x.TreatmentApprovalReference).HasMaxLength(60);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.AssetId).IsUnique();
        builder.HasIndex(x => x.ApplicationId);
        builder.HasIndex(x => x.TreatmentApprovalRequestId);
        builder.Ignore(x => x.HeldSeparately);
        builder.Ignore(x => x.EntitlementApproved);
        builder.Ignore(x => x.KpiVerified);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeSubsidyEntryConfiguration : IEntityTypeConfiguration<ProgrammeSubsidyEntry>
{
    public void Configure(EntityTypeBuilder<ProgrammeSubsidyEntry> builder)
    {
        builder.ToTable("ProgrammeSubsidyEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EntryType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.EntitlementDelta).HasPrecision(18, 2);
        builder.Property(x => x.ClaimedDelta).HasPrecision(18, 2);
        builder.Property(x => x.ReceivedDelta).HasPrecision(18, 2);
        builder.Property(x => x.AppliedDelta).HasPrecision(18, 2);
        builder.Property(x => x.PendingDelta).HasPrecision(18, 2);
        builder.Property(x => x.Reference).HasMaxLength(100);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.ReceiptKey).HasMaxLength(160);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);

        builder.HasIndex(x => new { x.SubsidyId, x.Sequence }).IsUnique();
        // One REA payment, by its bank reference, confirmed once across the programme (nulls are many).
        builder.HasIndex(x => x.ReceiptKey).IsUnique();
    }
}

public class ProgrammeAssetBeneficiaryPeriodConfiguration : IEntityTypeConfiguration<ProgrammeAssetBeneficiaryPeriod>
{
    public void Configure(EntityTypeBuilder<ProgrammeAssetBeneficiaryPeriod> builder)
    {
        builder.ToTable("ProgrammeAssetBeneficiaryPeriods");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ParticipantSourceId).HasMaxLength(100);
        builder.Property(x => x.Change).IsRequired().HasMaxLength(30);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        builder.HasIndex(x => new { x.AssetId, x.EffectiveFrom });
    }
}
