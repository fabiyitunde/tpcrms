using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// CRMS-LR-017 portfolio reporting. Money is decimal(18,2), dates DateOnly, instants UTC, enums by name. The database holds what
// matters when two servers act at once: one snapshot per (as-of date, restatement version), one facility row per (facility, as-of
// date, restatement version) and per snapshot, one recovery row per (snapshot, facility, period), one open recovery case per
// facility, one active grant per person and programme, and each portal message once.

public class PortfolioReportingSnapshotConfiguration : IEntityTypeConfiguration<PortfolioReportingSnapshot>
{
    public void Configure(EntityTypeBuilder<PortfolioReportingSnapshot> b)
    {
        b.ToTable("PortfolioReportingSnapshots");
        b.HasKey(x => x.Id);
        b.Property(x => x.SnapshotReference).IsRequired().HasMaxLength(60);
        b.Property(x => x.RestatementReason).HasMaxLength(1000);
        b.Property(x => x.Trigger).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ReconciliationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProjectionSetHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.PolicyVersion).IsRequired().HasMaxLength(1000);
        b.Property(x => x.PolicyJson).IsRequired().HasColumnType("longtext");
        b.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.BuiltByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Error).HasMaxLength(2000);
        b.HasIndex(x => new { x.AsOfDate, x.RestatementVersion }).IsUnique();
        b.HasIndex(x => x.SnapshotReference).IsUnique();
        b.HasIndex(x => new { x.Status, x.AsOfDate });
        b.HasMany(x => x.Totals).WithOne().HasForeignKey(t => t.PortfolioSnapshotId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Totals).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Checks).WithOne().HasForeignKey(t => t.PortfolioSnapshotId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Checks).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

public class PortfolioSnapshotTotalConfiguration : IEntityTypeConfiguration<PortfolioSnapshotTotal>
{
    public void Configure(EntityTypeBuilder<PortfolioSnapshotTotal> b)
    {
        b.ToTable("PortfolioSnapshotTotals");
        b.HasKey(x => x.Id);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.ParJson).IsRequired().HasMaxLength(4000);
        foreach (var p in new[]
                 {
                     nameof(PortfolioSnapshotTotal.ApprovedLimit), nameof(PortfolioSnapshotTotal.DrawnPrincipal), nameof(PortfolioSnapshotTotal.UndrawnCommitment),
                     nameof(PortfolioSnapshotTotal.OutstandingPrincipal), nameof(PortfolioSnapshotTotal.InterestOutstanding),
                     nameof(PortfolioSnapshotTotal.ChargesOutstanding), nameof(PortfolioSnapshotTotal.TotalObligation), nameof(PortfolioSnapshotTotal.AmountDue),
                     nameof(PortfolioSnapshotTotal.AmountOverdue), nameof(PortfolioSnapshotTotal.ContingentUnassigned),
                     nameof(PortfolioSnapshotTotal.StaleOutstandingPrincipal), nameof(PortfolioSnapshotTotal.NetRecoveredInPeriod),
                     nameof(PortfolioSnapshotTotal.CashRecoveredInPeriod), nameof(PortfolioSnapshotTotal.DebitRecoveredInPeriod),
                     nameof(PortfolioSnapshotTotal.GrainRecoveredInPeriod), nameof(PortfolioSnapshotTotal.ReversedInPeriod),
                     nameof(PortfolioSnapshotTotal.WrittenOffInPeriod), nameof(PortfolioSnapshotTotal.PendingRecovery), nameof(PortfolioSnapshotTotal.UnappliedCash),
                 })
            b.Property(p).HasPrecision(18, 2);
        b.Ignore(x => x.Par);
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.Currency }).IsUnique();
    }
}

public class PortfolioSnapshotCheckConfiguration : IEntityTypeConfiguration<PortfolioSnapshotCheck>
{
    public void Configure(EntityTypeBuilder<PortfolioSnapshotCheck> b)
    {
        b.ToTable("PortfolioSnapshotChecks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).IsRequired().HasMaxLength(100);
        b.Property(x => x.Against).IsRequired().HasMaxLength(60);
        b.Property(x => x.Expected).IsRequired().HasMaxLength(200);
        b.Property(x => x.Actual).IsRequired().HasMaxLength(200);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Detail).IsRequired().HasMaxLength(1000);
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.Name }).IsUnique();
    }
}

public class FacilityRiskSnapshotConfiguration : IEntityTypeConfiguration<FacilityRiskSnapshot>
{
    public void Configure(EntityTypeBuilder<FacilityRiskSnapshot> b)
    {
        b.ToTable("FacilityRiskSnapshots");
        b.HasKey(x => x.Id);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.Track).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.ProductCode).HasMaxLength(50);
        b.Property(x => x.Season).HasMaxLength(50);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.Lga).HasMaxLength(100);
        b.Property(x => x.Region).HasMaxLength(200);
        b.Property(x => x.BranchName).HasMaxLength(200);
        b.Property(x => x.Commodity).HasMaxLength(200);
        b.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        b.Property(x => x.BorrowerName).IsRequired().HasMaxLength(300);
        b.Property(x => x.BorrowerType).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.LegalBorrowerBasis).IsRequired().HasMaxLength(60);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.FacilityStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ExposureStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.OpeningStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ArrearsBucket).HasMaxLength(20);
        b.Property(x => x.RiskClassification).HasMaxLength(60);
        b.Property(x => x.SourceReconciliationStatus).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowHash).IsRequired().HasMaxLength(64);
        foreach (var p in new[]
                 {
                     nameof(FacilityRiskSnapshot.ApprovedLimit), nameof(FacilityRiskSnapshot.DrawnPrincipal), nameof(FacilityRiskSnapshot.UndrawnCommitment),
                     nameof(FacilityRiskSnapshot.OutstandingPrincipal), nameof(FacilityRiskSnapshot.InterestOutstanding),
                     nameof(FacilityRiskSnapshot.ChargesOutstanding), nameof(FacilityRiskSnapshot.TotalObligation), nameof(FacilityRiskSnapshot.AmountDue),
                     nameof(FacilityRiskSnapshot.AmountOverdue), nameof(FacilityRiskSnapshot.ContingentUnassigned), nameof(FacilityRiskSnapshot.NextDueAmount),
                     nameof(FacilityRiskSnapshot.RecordedDrawnPrincipal),
                 })
            b.Property(p).HasPrecision(18, 2);
        b.Ignore(x => x.InTotals);
        b.Ignore(x => x.ParEligible);

        // One row per facility per as-of date and restatement, and per snapshot.
        b.HasIndex(x => new { x.FacilityId, x.AsOfDate, x.RestatementVersion }).IsUnique();
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.FacilityId }).IsUnique();
        // The dashboard's filters, each led by the snapshot (§17).
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.Programme, x.Currency });
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.ArrearsBucket });
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.State });
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.Season });
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.BranchId });
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.OutstandingPrincipal });
        b.HasOne<PortfolioReportingSnapshot>().WithMany().HasForeignKey(x => x.PortfolioSnapshotId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PortfolioRecoverySnapshotConfiguration : IEntityTypeConfiguration<PortfolioRecoverySnapshot>
{
    public void Configure(EntityTypeBuilder<PortfolioRecoverySnapshot> b)
    {
        b.ToTable("PortfolioRecoverySnapshots");
        b.HasKey(x => x.Id);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.ProductCode).HasMaxLength(50);
        b.Property(x => x.Season).HasMaxLength(50);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.BranchName).HasMaxLength(200);
        b.Property(x => x.Commodity).HasMaxLength(200);
        b.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        b.Property(x => x.BorrowerName).IsRequired().HasMaxLength(300);
        b.Property(x => x.RecoveryOfficerName).HasMaxLength(200);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.ReportingPeriod).IsRequired().HasMaxLength(7);
        foreach (var p in new[]
                 {
                     nameof(PortfolioRecoverySnapshot.CashRecovered), nameof(PortfolioRecoverySnapshot.DebitRecovered), nameof(PortfolioRecoverySnapshot.GrainRecovered),
                     nameof(PortfolioRecoverySnapshot.UnattributedRecovered), nameof(PortfolioRecoverySnapshot.MixedComponentRecovered),
                     nameof(PortfolioRecoverySnapshot.ReversedRecoveries), nameof(PortfolioRecoverySnapshot.NetRecovered), nameof(PortfolioRecoverySnapshot.WrittenOff),
                     nameof(PortfolioRecoverySnapshot.PrincipalRecovered), nameof(PortfolioRecoverySnapshot.InterestRecovered),
                     nameof(PortfolioRecoverySnapshot.ChargesRecovered), nameof(PortfolioRecoverySnapshot.LifetimeNetRecovered),
                     nameof(PortfolioRecoverySnapshot.PendingAmount), nameof(PortfolioRecoverySnapshot.UnappliedAmount),
                     nameof(PortfolioRecoverySnapshot.DueInPeriod), nameof(PortfolioRecoverySnapshot.PaidAgainstDueInPeriod),
                 })
            b.Property(p).HasPrecision(18, 2);
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.FacilityId, x.ReportingPeriod }).IsUnique();
        b.HasIndex(x => new { x.PortfolioSnapshotId, x.Programme, x.Currency });
        b.HasIndex(x => new { x.FacilityId, x.ReportingPeriod });
        b.HasOne<PortfolioReportingSnapshot>().WithMany().HasForeignKey(x => x.PortfolioSnapshotId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class RecoveryCaseConfiguration : IEntityTypeConfiguration<RecoveryCase>
{
    public void Configure(EntityTypeBuilder<RecoveryCase> b)
    {
        b.ToTable("RecoveryCases");
        b.HasKey(x => x.Id);
        b.Property(x => x.CaseReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.BorrowerId).HasMaxLength(100);
        b.Property(x => x.BorrowerName).IsRequired().HasMaxLength(300);
        b.Property(x => x.CaseStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RecoveryPriority).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.AssignedOfficer).HasMaxLength(200);
        b.Property(x => x.OpenedBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.NextAction).HasMaxLength(500);
        b.Property(x => x.EscalationReason).HasMaxLength(1000);
        b.Property(x => x.ClosureReference).HasMaxLength(200);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => x.CaseReference).IsUnique();
        b.HasIndex(x => x.OpenFacilityKey).IsUnique();
        b.HasIndex(x => new { x.CaseStatus, x.Programme });
        b.HasIndex(x => x.AssignedOfficerUserId);
        b.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Actions).WithOne().HasForeignKey(a => a.RecoveryCaseId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Actions).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

public class RecoveryCaseActionConfiguration : IEntityTypeConfiguration<RecoveryCaseAction>
{
    public void Configure(EntityTypeBuilder<RecoveryCaseAction> b)
    {
        b.ToTable("RecoveryCaseActions");
        b.HasKey(x => x.Id);
        b.Property(x => x.ActionType).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Note).IsRequired().HasMaxLength(2000);
        b.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        b.HasIndex(x => new { x.RecoveryCaseId, x.Sequence }).IsUnique();
    }
}

public class PortfolioReportingAuditConfiguration : IEntityTypeConfiguration<PortfolioReportingAudit>
{
    public void Configure(EntityTypeBuilder<PortfolioReportingAudit> b)
    {
        b.ToTable("PortfolioReportingAudits");
        b.HasKey(x => x.Id);
        b.Property(x => x.ReportReference).IsRequired().HasMaxLength(100);
        b.Property(x => x.Action).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        b.Property(x => x.Filters).HasMaxLength(4000);
        b.Property(x => x.SnapshotReference).HasMaxLength(60);
        b.Property(x => x.Outcome).IsRequired().HasMaxLength(40);
        b.Property(x => x.Detail).HasMaxLength(2000);
        b.Property(x => x.FileSha256).HasMaxLength(64);
        b.HasIndex(x => x.Timestamp);
        b.HasIndex(x => new { x.ReportReference, x.Timestamp });
        b.HasIndex(x => new { x.ActorUserId, x.Timestamp });
    }
}

public class PortfolioFacilityAttributeConfiguration : IEntityTypeConfiguration<PortfolioFacilityAttribute>
{
    public void Configure(EntityTypeBuilder<PortfolioFacilityAttribute> b)
    {
        b.ToTable("PortfolioFacilityAttributes");
        b.HasKey(x => x.Id);
        b.Property(x => x.Source).IsRequired().HasMaxLength(30);
        b.Property(x => x.MessageId).IsRequired().HasMaxLength(100);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.FacId).HasMaxLength(100);
        b.Property(x => x.Programme).HasMaxLength(50);
        b.Property(x => x.Season).HasMaxLength(50);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.Lga).HasMaxLength(100);
        b.Property(x => x.Crops).HasMaxLength(1000);
        b.Property(x => x.EopIds).HasMaxLength(4000);
        b.Property(x => x.ApprovedEopValue).HasPrecision(18, 2);
        b.Property(x => x.AssignedEopValue).HasPrecision(18, 2);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.BodySha256).IsRequired().HasMaxLength(64);
        b.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Ignore(x => x.UnassignedEopValue);
        // Idempotent on the portal's own message id.
        b.HasIndex(x => new { x.Source, x.MessageId }).IsUnique();
        b.HasIndex(x => new { x.FacilityId, x.Outcome, x.Sequence });
    }
}

public class PortfolioExportConfiguration : IEntityTypeConfiguration<PortfolioExport>
{
    public void Configure(EntityTypeBuilder<PortfolioExport> b)
    {
        b.ToTable("PortfolioExports");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        b.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Format).IsRequired().HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.SnapshotReference).IsRequired().HasMaxLength(60);
        b.Property(x => x.FiltersJson).IsRequired().HasMaxLength(4000);
        b.Property(x => x.RequestedBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.FileName).HasMaxLength(200);
        b.Property(x => x.ContentType).HasMaxLength(100);
        b.Property(x => x.Content).HasColumnType("longblob");
        b.Property(x => x.Sha256).HasMaxLength(64);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => new { x.Status, x.RequestedAt });
        b.HasIndex(x => new { x.RequestedByUserId, x.RequestedAt });
        b.Ignore(x => x.DomainEvents);
    }
}

public class PortfolioAccessGrantConfiguration : IEntityTypeConfiguration<PortfolioAccessGrant>
{
    public void Configure(EntityTypeBuilder<PortfolioAccessGrant> b)
    {
        b.ToTable("PortfolioAccessGrants");
        b.HasKey(x => x.Id);
        b.Property(x => x.UserName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.Reason).IsRequired().HasMaxLength(500);
        b.Property(x => x.GrantedBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.RevokedBy).HasMaxLength(200);
        b.Property(x => x.ActiveKey).HasMaxLength(100);
        b.HasIndex(x => x.ActiveKey).IsUnique();
        b.HasIndex(x => x.UserId);
        b.Ignore(x => x.DomainEvents);
    }
}
