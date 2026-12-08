using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// Historical FAC onboarding and opening-balance certification (CRMS-LR-015 H-TBL). Money decimal(18,2); enums by name. The
// races the issue names are held here: one onboarding per core banking loan and per case and cycle, one claim per source
// record, one pack per (source, pack id), one record per pack and id, one snapshot per version, one live certification per
// onboarding, and concurrency tokens on everything that changes (HIST-024, HIST-028, H-DUP).

public class HistoricalFacilityOnboardingConfiguration : IEntityTypeConfiguration<HistoricalFacilityOnboarding>
{
    public void Configure(EntityTypeBuilder<HistoricalFacilityOnboarding> b)
    {
        b.ToTable("HistoricalFacilityOnboardings");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        b.Property(x => x.SourceSystem).IsRequired().HasMaxLength(30);
        b.Property(x => x.Track).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CaseReference).HasMaxLength(100);
        b.Property(x => x.CaseKey).HasMaxLength(60);
        b.Property(x => x.FacId).HasMaxLength(100);
        b.Property(x => x.BorrowerPartyName).HasMaxLength(300);
        b.Property(x => x.Programme).HasMaxLength(100);
        b.Property(x => x.Season).HasMaxLength(100);
        b.Property(x => x.EopReference).HasMaxLength(100);
        b.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.FacilityReference).HasMaxLength(100);
        b.Property(x => x.Classification).IsRequired().HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.StatusReason).HasMaxLength(1000);
        b.Property(x => x.CertificationReference).HasMaxLength(60);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        b.Property(x => x.DiscoveredBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.HasLiability);
        b.Ignore(x => x.IsClosed);

        b.HasIndex(x => x.Reference).IsUnique();
        // A loan is onboarded once; a case and cycle is onboarded once (many rows may hold neither).
        b.HasIndex(x => x.CbsLoanId).IsUnique();
        b.HasIndex(x => x.CaseKey).IsUnique();
        b.HasIndex(x => new { x.FacId, x.Season, x.Programme });
        b.HasIndex(x => x.Status);
        b.HasIndex(x => x.FacilityId);
    }
}

public class HistoricalOnboardingAuditConfiguration : IEntityTypeConfiguration<HistoricalOnboardingAudit>
{
    public void Configure(EntityTypeBuilder<HistoricalOnboardingAudit> b)
    {
        b.ToTable("HistoricalOnboardingAudits");
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).IsRequired().HasMaxLength(60);
        b.Property(x => x.Detail).IsRequired().HasMaxLength(2000);
        b.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        b.Property(x => x.CorrelationId).HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.HasIndex(x => new { x.OnboardingId, x.Sequence }).IsUnique();
    }
}

public class HistoricalFinancialSnapshotConfiguration : IEntityTypeConfiguration<HistoricalFinancialSnapshot>
{
    public void Configure(EntityTypeBuilder<HistoricalFinancialSnapshot> b)
    {
        b.ToTable("HistoricalFinancialSnapshots");
        b.HasKey(x => x.Id);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        foreach (var p in new[]
                 {
                     nameof(HistoricalFinancialSnapshot.ApprovedLimit), nameof(HistoricalFinancialSnapshot.DrawnPrincipal),
                     nameof(HistoricalFinancialSnapshot.PrincipalRepaid), nameof(HistoricalFinancialSnapshot.AuthorisedAdjustments),
                     nameof(HistoricalFinancialSnapshot.PrincipalOutstanding), nameof(HistoricalFinancialSnapshot.PostedInterestOutstanding),
                     nameof(HistoricalFinancialSnapshot.AccruedInterest), nameof(HistoricalFinancialSnapshot.ChargesOutstanding),
                     nameof(HistoricalFinancialSnapshot.OtherAuthorised), nameof(HistoricalFinancialSnapshot.OpeningTotal),
                     nameof(HistoricalFinancialSnapshot.Due), nameof(HistoricalFinancialSnapshot.Overdue),
                     nameof(HistoricalFinancialSnapshot.UnappliedCash), nameof(HistoricalFinancialSnapshot.ConfirmedRepayments),
                     nameof(HistoricalFinancialSnapshot.CashRepaid), nameof(HistoricalFinancialSnapshot.GrainRepaid),
                     nameof(HistoricalFinancialSnapshot.ConfirmedReversals), nameof(HistoricalFinancialSnapshot.InterestPaid),
                     nameof(HistoricalFinancialSnapshot.ChargesPaid), nameof(HistoricalFinancialSnapshot.SupplierFinancingTotal),
                     nameof(HistoricalFinancialSnapshot.CbsPrincipalAtCutover), nameof(HistoricalFinancialSnapshot.CbsInterestPaidAtCutover),
                     nameof(HistoricalFinancialSnapshot.CbsChargesPaidAtCutover), nameof(HistoricalFinancialSnapshot.CbsDisbursedAtCutover),
                 })
            b.Property(p).HasPrecision(18, 2);
        b.Property(x => x.ReconciliationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PackHash).HasMaxLength(64);
        b.Property(x => x.SnapshotHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.CorrelationId).HasMaxLength(100);
        b.Property(x => x.TakenBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.Figures);
        b.HasIndex(x => new { x.OnboardingId, x.SnapshotVersion }).IsUnique();
        b.HasIndex(x => x.SnapshotHash);

        // Written with the snapshot, never changed, never deleted with it.
        b.HasMany(x => x.Attributions).WithOne().HasForeignKey(a => a.SnapshotId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Attributions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class HistoricalSourceAttributionConfiguration : IEntityTypeConfiguration<HistoricalSourceAttribution>
{
    public void Configure(EntityTypeBuilder<HistoricalSourceAttribution> b)
    {
        b.ToTable("HistoricalSourceAttributions");
        b.HasKey(x => x.Id);
        b.Property(x => x.SourceSystem).IsRequired().HasMaxLength(30);
        b.Property(x => x.SourceRecordId).IsRequired().HasMaxLength(100);
        b.Property(x => x.SourceType).IsRequired().HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.FinancialComponent).IsRequired().HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.AttributionStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.ReconciliationReference).HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        // A record is attributed once per snapshot.
        b.HasIndex(x => new { x.SnapshotId, x.SourceSystem, x.SourceRecordId }).IsUnique();
        b.HasIndex(x => x.OnboardingId);
    }
}

public class HistoricalSourceClaimConfiguration : IEntityTypeConfiguration<HistoricalSourceClaim>
{
    public void Configure(EntityTypeBuilder<HistoricalSourceClaim> b)
    {
        b.ToTable("HistoricalSourceClaims");
        b.HasKey(x => x.Id);
        b.Property(x => x.SourceSystem).IsRequired().HasMaxLength(30);
        b.Property(x => x.SourceRecordId).IsRequired().HasMaxLength(100);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        // H-DUP: unique (source system, source record id). The same supplier payment, tranche or core banking transaction is
        // counted for one facility only.
        b.HasIndex(x => new { x.SourceSystem, x.SourceRecordId }).IsUnique();
        b.HasIndex(x => x.OnboardingId);
    }
}

public class OpeningBalanceCertificationConfiguration : IEntityTypeConfiguration<OpeningBalanceCertification>
{
    public void Configure(EntityTypeBuilder<OpeningBalanceCertification> b)
    {
        b.ToTable("OpeningBalanceCertifications");
        b.HasKey(x => x.Id);
        b.Property(x => x.OnboardingReference).IsRequired().HasMaxLength(40);
        b.Property(x => x.SnapshotHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(60);
        b.Property(x => x.LiveKey).HasMaxLength(40);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        b.Property(x => x.BorrowerId).HasMaxLength(100);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        foreach (var p in new[]
                 {
                     nameof(OpeningBalanceCertification.OpeningPrincipal), nameof(OpeningBalanceCertification.PostedInterest),
                     nameof(OpeningBalanceCertification.AccruedInterest), nameof(OpeningBalanceCertification.Charges),
                     nameof(OpeningBalanceCertification.OpeningTotal), nameof(OpeningBalanceCertification.Due),
                     nameof(OpeningBalanceCertification.Overdue), nameof(OpeningBalanceCertification.UnappliedCash),
                 })
            b.Property(p).HasPrecision(18, 2);
        b.Property(x => x.ReconciliationReference).IsRequired().HasMaxLength(60);
        b.Property(x => x.ApprovalReference).IsRequired().HasMaxLength(40);
        b.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.IcApprovalReference).HasMaxLength(40);
        b.Property(x => x.FcApprovalReference).HasMaxLength(40);
        b.Property(x => x.EndReason).HasMaxLength(1000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.IsLive);

        b.HasIndex(x => x.Reference).IsUnique();
        // One live (pending, certified or activated) certification per onboarding: two cannot run, or be activated, at once.
        b.HasIndex(x => x.LiveKey).IsUnique();
        b.HasIndex(x => new { x.OnboardingId, x.CertificationVersion }).IsUnique();
        b.HasIndex(x => x.ApprovalRequestId).IsUnique();
    }
}

public class HistoricalEvidencePackConfiguration : IEntityTypeConfiguration<HistoricalEvidencePack>
{
    public void Configure(EntityTypeBuilder<HistoricalEvidencePack> b)
    {
        b.ToTable("HistoricalEvidencePacks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Source).IsRequired().HasMaxLength(30);
        b.Property(x => x.PackId).IsRequired().HasMaxLength(100);
        b.Property(x => x.FacId).IsRequired().HasMaxLength(100);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(100);
        b.Property(x => x.Season).IsRequired().HasMaxLength(100);
        b.Property(x => x.PackHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.BodySha256).IsRequired().HasMaxLength(64);
        b.Property(x => x.FileStoragePath).HasMaxLength(500);
        b.Property(x => x.ReceivedVia).IsRequired().HasMaxLength(20);
        b.Property(x => x.ReceivedBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Ignore(x => x.DomainEvents);
        // The portal's id for the pack is used once: the same pack again is a duplicate, never a second pack.
        b.HasIndex(x => new { x.Source, x.PackId }).IsUnique();
        b.HasIndex(x => new { x.FacId, x.Season, x.Programme });

        b.HasMany(x => x.Records).WithOne().HasForeignKey(r => r.PackId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Records).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class HistoricalEvidenceRecordConfiguration : IEntityTypeConfiguration<HistoricalEvidenceRecord>
{
    public void Configure(EntityTypeBuilder<HistoricalEvidenceRecord> b)
    {
        b.ToTable("HistoricalEvidenceRecords");
        b.HasKey(x => x.Id);
        b.Property(x => x.Source).IsRequired().HasMaxLength(30);
        b.Property(x => x.SourceRecordId).IsRequired().HasMaxLength(100);
        b.Property(x => x.RecordType).IsRequired().HasMaxLength(30);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.CbsReference).HasMaxLength(100);
        b.Property(x => x.Maker).HasMaxLength(200);
        b.Property(x => x.Checker).HasMaxLength(200);
        b.Property(x => x.EvidenceHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.Classification).HasMaxLength(20);
        b.Property(x => x.FacId).HasMaxLength(100);
        b.Property(x => x.Programme).HasMaxLength(100);
        b.Property(x => x.Season).HasMaxLength(100);
        b.Property(x => x.EopReference).HasMaxLength(100);
        b.Property(x => x.CreditCaseReference).HasMaxLength(100);
        b.Property(x => x.Purpose).HasMaxLength(100);
        b.Property(x => x.FileStoragePath).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.HasIndex(x => new { x.PackId, x.SourceRecordId }).IsUnique();
        b.HasIndex(x => new { x.Source, x.SourceRecordId });
    }
}
