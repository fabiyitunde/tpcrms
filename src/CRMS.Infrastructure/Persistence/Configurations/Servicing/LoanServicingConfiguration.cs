using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// The CRMS's mirror of core banking for booked loans (CRMS-LR-005, LR-006, LR-010). Each table is its
// own aggregate with its own DbSet, never reached through another aggregate's collection, so none of
// them needs the Modified-to-Added flip in CRMSDbContext. The unique indexes are the duplicate guard:
// core banking ignores idempotency keys, so the CRMS's own constraints are what stop a transaction,
// a failed debit or a portal update being recorded twice when two reads race.

public class LoanFinancialEventConfiguration : IEntityTypeConfiguration<LoanFinancialEvent>
{
    public void Configure(EntityTypeBuilder<LoanFinancialEvent> builder)
    {
        builder.ToTable("LoanFinancialEvents");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SourceSystem).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EventType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Channel).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ConfirmationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CbsTypeCode).HasMaxLength(100);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.ExternalId).HasMaxLength(100);
        builder.Property(x => x.PaymentType).HasMaxLength(100);
        builder.Property(x => x.ReceiptNumber).HasMaxLength(100);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);

        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.PrincipalPortion).HasPrecision(18, 2);
        builder.Property(x => x.InterestPortion).HasPrecision(18, 2);
        builder.Property(x => x.FeePortion).HasPrecision(18, 2);
        builder.Property(x => x.PenaltyPortion).HasPrecision(18, 2);
        builder.Property(x => x.OverpaymentPortion).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingAfter).HasPrecision(18, 2);

        // One row per transaction and revision: the original is revision 0, a reversal or replay
        // adjustment the next number.
        builder.HasIndex(x => new { x.FacilityId, x.CbsTransactionId, x.Revision }).IsUnique();
        builder.HasIndex(x => x.FacilityId);

        builder.Ignore(x => x.Split);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class LoanBalanceProjectionConfiguration : IEntityTypeConfiguration<LoanBalanceProjection>
{
    public void Configure(EntityTypeBuilder<LoanBalanceProjection> builder)
    {
        builder.ToTable("LoanBalanceProjections");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ReconciliationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.UnavailableReason).HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.CbsStatus).HasMaxLength(100);

        builder.Property(x => x.ApprovedPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.DrawnPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingInterest).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingFees).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingPenalties).HasPrecision(18, 2);
        builder.Property(x => x.TotalOutstanding).HasPrecision(18, 2);
        builder.Property(x => x.DueNow).HasPrecision(18, 2);
        builder.Property(x => x.Overdue).HasPrecision(18, 2);
        builder.Property(x => x.OverpaidCredit).HasPrecision(18, 2);
        builder.Property(x => x.ConfirmedRepaymentsTotal).HasPrecision(18, 2);
        builder.Property(x => x.NextDueAmount).HasPrecision(18, 2);
        builder.Property(x => x.AccruedUnpostedInterest).HasPrecision(18, 2);
        builder.Property(x => x.PostedUnpaidInterest).HasPrecision(18, 2);
        builder.Property(x => x.ReversedRepaymentsTotal).HasPrecision(18, 2);
        builder.Property(x => x.ScheduleTermsJson).HasColumnType("longtext");
        builder.Property(x => x.ScheduleJson).HasColumnType("longtext");
        builder.Property(x => x.ScheduleHash).HasMaxLength(64);

        builder.HasIndex(x => new { x.FacilityId, x.ProjectionVersion }).IsUnique();

        builder.Ignore(x => x.IsAvailable);
        builder.Ignore(x => x.Figures);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ServicingDebitFailureConfiguration : IEntityTypeConfiguration<ServicingDebitFailure>
{
    public void Configure(EntityTypeBuilder<ServicingDebitFailure> builder)
    {
        builder.ToTable("ServicingDebitFailures");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.HistoryKey).IsRequired().HasMaxLength(120);
        builder.Property(x => x.AmountDue).HasPrecision(18, 2);
        builder.Property(x => x.FromAccountNumberMasked).HasMaxLength(30);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);

        builder.HasIndex(x => x.HistoryKey).IsUnique();
        builder.HasIndex(x => x.FacilityId);

        builder.Ignore(x => x.DomainEvents);
    }
}

public class ServicingReconciliationRunConfiguration : IEntityTypeConfiguration<ServicingReconciliationRun>
{
    public void Configure(EntityTypeBuilder<ServicingReconciliationRun> builder)
    {
        builder.ToTable("ServicingReconciliationRuns");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Trigger).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.InitiatedBy).HasMaxLength(200);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Error).HasMaxLength(2000);

        // One scheduled run per bank day; manual runs leave it null, and MySQL allows any number of nulls.
        builder.HasIndex(x => x.ScheduledFor).IsUnique();
        builder.HasIndex(x => x.StartedAt);

        builder.Ignore(x => x.DomainEvents);
    }
}

public class ServicingReconciliationExceptionConfiguration : IEntityTypeConfiguration<ServicingReconciliationException>
{
    public void Configure(EntityTypeBuilder<ServicingReconciliationException> builder)
    {
        builder.ToTable("ServicingReconciliationExceptions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ExceptionType).IsRequired().HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.Severity).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Expected).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Actual).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Detail).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.Owner).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ResolvedBy).HasMaxLength(200);
        builder.Property(x => x.ResolutionNote).HasMaxLength(2000);
        builder.Property(x => x.ResolutionRequestedBy).HasMaxLength(200);

        // Two people deciding the same proposal, or a decision racing the nightly read: only the save
        // that still finds the revision it read lands.
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.Property(x => x.SubjectKey).HasMaxLength(120);

        builder.HasIndex(x => new { x.FacilityId, x.ExceptionType, x.Status });
        // Not unique: rows from before the key was kept have none, and a resolved debit's row stays.
        builder.HasIndex(x => new { x.FacilityId, x.ExceptionType, x.SubjectKey });
        builder.HasIndex(x => x.Status);

        // The resolution history is never deleted with its exception.
        builder.HasMany(x => x.ResolutionSteps)
            .WithOne()
            .HasForeignKey(s => s.ExceptionId)
            .OnDelete(DeleteBehavior.Restrict);

        // The one exception register (CRMS-LR-014 §12, §13). All additive and nullable, except the stage, which the migration
        // adds with the default 'Open' so existing rows read as open.
        builder.Property(x => x.Reference).HasMaxLength(40);
        builder.Property(x => x.CategoryOverride).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Stage).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.AssignedToName).HasMaxLength(200);
        builder.Property(x => x.FinancialExposure).HasPrecision(18, 2);
        builder.Property(x => x.SourceTransactionId).HasMaxLength(120);
        builder.Property(x => x.ResolutionAction).HasMaxLength(500);
        builder.Property(x => x.ApprovalReference).HasMaxLength(40);
        builder.Property(x => x.ClosedBy).HasMaxLength(200);
        builder.Property(x => x.ClosureNote).HasMaxLength(2000);
        // MySQL lets many rows hold NULL in a unique index: rows from before LR-014 have none.
        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => new { x.Stage, x.Status });
        builder.HasIndex(x => x.AssignedToUserId);
        builder.HasIndex(x => x.CorrectionRequestId);

        // Evidence is never deleted with, or apart from, its exception.
        builder.HasMany(x => x.Evidence)
            .WithOne()
            .HasForeignKey(e => e.ExceptionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Evidence).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_evidence");

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.HasPendingResolution);
        builder.Ignore(x => x.DisplayReference);
        builder.Ignore(x => x.Category);
        builder.Ignore(x => x.IsMaterial);
    }
}

/// <summary>A file kept with an exception (CRMS-LR-014 XEVID): fingerprinted, never changed or removed.</summary>
public class FinancialExceptionEvidenceConfiguration : IEntityTypeConfiguration<FinancialExceptionEvidence>
{
    public void Configure(EntityTypeBuilder<FinancialExceptionEvidence> builder)
    {
        builder.ToTable("FinancialExceptionEvidence");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EvidenceType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.FileName).IsRequired().HasMaxLength(260);
        builder.Property(x => x.ContentType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.StoragePath).IsRequired().HasMaxLength(500);
        builder.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.UploadedBy).IsRequired().HasMaxLength(200);
        // The same file twice on one exception is refused by the database as well as by the register.
        builder.HasIndex(x => new { x.ExceptionId, x.ContentHash }).IsUnique();
    }
}

public class ServicingExceptionResolutionStepConfiguration : IEntityTypeConfiguration<ServicingExceptionResolutionStep>
{
    public void Configure(EntityTypeBuilder<ServicingExceptionResolutionStep> builder)
    {
        builder.ToTable("ServicingExceptionResolutionSteps");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Action).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Note).HasMaxLength(2000);
        builder.Property(x => x.Expected).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Actual).IsRequired().HasMaxLength(500);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.HasIndex(x => new { x.ExceptionId, x.OccurredAt });
    }
}

public class ServicingPortalEventConfiguration : IEntityTypeConfiguration<ServicingPortalEvent>
{
    public void Configure(EntityTypeBuilder<ServicingPortalEvent> builder)
    {
        builder.ToTable("ServicingPortalEvents");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Family).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EventType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.DedupKey).IsRequired().HasMaxLength(150);
        builder.Property(x => x.EventId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.PayloadJson).IsRequired().HasColumnType("longtext");

        builder.HasIndex(x => x.DedupKey).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Family, x.FamilyVersion }).IsUnique();
        builder.HasIndex(x => x.EventId);

        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProjectionRebuildRequestConfiguration : IEntityTypeConfiguration<ProjectionRebuildRequest>
{
    public void Configure(EntityTypeBuilder<ProjectionRebuildRequest> builder)
    {
        builder.ToTable("ServicingProjectionRebuilds");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ProposedFiguresJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.ProposedFiguresHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Differences).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.DecidedByName).HasMaxLength(200);
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);

        builder.HasIndex(x => new { x.FacilityId, x.RequestedAt });
        builder.HasIndex(x => x.Status);

        builder.Ignore(x => x.DomainEvents);
    }
}
