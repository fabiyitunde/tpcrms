using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// Reversals, cancellations and exception management (CRMS-LR-014). Enums by name; money decimal(18,2). The database holds the
// duplicate guards core banking does not give: one live correction per original transaction and revision (or per thing
// cancelled), and one request per requester's key.

public class FinancialCorrectionRequestConfiguration : IEntityTypeConfiguration<FinancialCorrectionRequest>
{
    public void Configure(EntityTypeBuilder<FinancialCorrectionRequest> builder)
    {
        builder.ToTable("FinancialCorrectionRequests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Classification).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.ReasonCode).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.BorrowerId).HasMaxLength(100);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.OriginalTransactionType).IsRequired().HasMaxLength(40);
        builder.Property(x => x.OriginalReference).IsRequired().HasMaxLength(120);
        builder.Property(x => x.OriginalAmount).HasPrecision(18, 2);
        builder.Property(x => x.AlreadyReversedAmount).HasPrecision(18, 2);
        builder.Property(x => x.PendingAmount).HasPrecision(18, 2);
        builder.Property(x => x.RequestedAmount).HasPrecision(18, 2);
        builder.Property(x => x.ReplacementAmount).HasPrecision(18, 2);
        builder.Property(x => x.SourceKind).IsRequired().HasMaxLength(40);
        builder.Property(x => x.SourceReference).HasMaxLength(120);
        builder.Property(x => x.EvidenceFingerprint).HasMaxLength(64);
        builder.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(120);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ApprovalReference).HasMaxLength(40);
        builder.Property(x => x.PostingReference).HasMaxLength(40);
        builder.Property(x => x.ConfirmedCbsReference).HasMaxLength(40);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.StatusReason).HasMaxLength(2000);
        builder.Property(x => x.ActiveSlotKey).HasMaxLength(80);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => x.IdempotencyKey).IsUnique();
        // REV-005, REV-007, CONC-COR: one live reversal per original and revision, one live cancellation per thing cancelled.
        // NULL once the request is turned down, withdrawn or fails, which MySQL allows many of.
        builder.HasIndex(x => x.ActiveSlotKey).IsUnique();
        // One correction per approval and per posting it raised.
        builder.HasIndex(x => x.ApprovalRequestId).IsUnique();
        builder.HasIndex(x => x.PostingInstructionId).IsUnique();
        builder.HasIndex(x => new { x.CbsLoanId, x.RootCbsTransactionId });
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasIndex(x => x.OriginalInstructionId);
        builder.HasIndex(x => x.Status);
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.AuditTrail).WithOne().HasForeignKey(a => a.CorrectionId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.AuditTrail).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_audit");

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsLive);
        builder.Ignore(x => x.IsPendingReversal);
        builder.Ignore(x => x.IsConfirmedReversal);
    }
}

public class FinancialCorrectionAuditConfiguration : IEntityTypeConfiguration<FinancialCorrectionAudit>
{
    public void Configure(EntityTypeBuilder<FinancialCorrectionAudit> builder)
    {
        builder.ToTable("FinancialCorrectionAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).IsRequired().HasMaxLength(40);
        builder.Property(x => x.PreviousValue).HasMaxLength(60);
        builder.Property(x => x.NewValue).HasMaxLength(60);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(2000);
        builder.HasIndex(x => new { x.CorrectionId, x.Sequence }).IsUnique();
    }
}
