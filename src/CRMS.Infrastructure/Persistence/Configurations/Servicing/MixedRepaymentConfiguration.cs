using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// Mixed cash and grain repayment (CRMS-LR-011). Every concurrency guard is the database's: the unique source per
// channel, the per-loan total's token and its check constraint, the unique excess case per source.

public class RepaymentReservationConfiguration : IEntityTypeConfiguration<RepaymentReservation>
{
    public void Configure(EntityTypeBuilder<RepaymentReservation> builder)
    {
        builder.ToTable("RepaymentReservations", t =>
            t.HasCheckConstraint("CK_RepaymentReservations_Amount", "`Amount` > 0 AND `RequestedAmount` >= `Amount`"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Channel).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceKey).IsRequired().HasMaxLength(120);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.RequestedAmount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PriorityRule).IsRequired().HasMaxLength(40);
        builder.Property(x => x.CapBasis).IsRequired().HasMaxLength(30);
        builder.Property(x => x.OutstandingAtReserve).HasPrecision(18, 2);
        builder.Property(x => x.ReservedBeforeAtReserve).HasPrecision(18, 2);
        builder.Property(x => x.CloseReason).HasMaxLength(300);
        builder.Property(x => x.BorrowerId).HasMaxLength(100);
        builder.Property(x => x.SourceReference).HasMaxLength(120);
        builder.Property(x => x.VerificationReference).HasMaxLength(200);
        builder.Property(x => x.GroupReference).HasMaxLength(60);
        builder.Property(x => x.CbsTransactionReference).HasMaxLength(40);
        builder.Property(x => x.PrincipalPortion).HasPrecision(18, 2);
        builder.Property(x => x.InterestPortion).HasPrecision(18, 2);
        builder.Property(x => x.FeePortion).HasPrecision(18, 2);
        builder.Property(x => x.PenaltyPortion).HasPrecision(18, 2);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One reservation per source: the same allocation or cash receipt can never reserve twice (MIX-R006).
        builder.HasIndex(x => new { x.Channel, x.SourceKey }).IsUnique();
        // One reservation per posting: one source, one posting (Stage E).
        builder.HasIndex(x => x.PostingInstructionId).IsUnique();
        // One reservation per bank credit (CRMS-LR-010): a collection-account statement line backs one reservation, by either path.
        builder.HasIndex(x => x.StatementLineId).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.IsActive);
        builder.Ignore(x => x.CutAmount);
    }
}

public class FacilityReservationLedgerConfiguration : IEntityTypeConfiguration<FacilityReservationLedger>
{
    public void Configure(EntityTypeBuilder<FacilityReservationLedger> builder)
    {
        // The cap, enforced by the database whatever wrote the row (MIX-R004, MIX-013).
        builder.ToTable("FacilityReservationLedgers", t =>
        {
            t.HasCheckConstraint("CK_FacilityReservationLedgers_NonNegative", "`ActiveTotal` >= 0 AND `ActiveCount` >= 0");
            t.HasCheckConstraint("CK_FacilityReservationLedgers_WithinCap", "`ActiveTotal` <= `CapAmount`");
        });
        builder.HasKey(x => x.FacilityId);
        builder.Property(x => x.FacilityId).ValueGeneratedNever();
        builder.Property(x => x.ActiveTotal).HasPrecision(18, 2);
        builder.Property(x => x.CapAmount).HasPrecision(18, 2);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ExcessValueCaseConfiguration : IEntityTypeConfiguration<ExcessValueCase>
{
    public void Configure(EntityTypeBuilder<ExcessValueCase> builder)
    {
        builder.ToTable("ExcessValueCases", t => t.HasCheckConstraint("CK_ExcessValueCases_Amount", "`Amount` > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Reference).IsRequired().HasMaxLength(30);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ExcessType).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.DedupKey).IsRequired().HasMaxLength(160);
        builder.Property(x => x.SourceChannel).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceKey).HasMaxLength(120);
        builder.Property(x => x.SourceTransactionReference).HasMaxLength(200);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Treatment).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PolicyReference).HasMaxLength(60);
        builder.Property(x => x.ProposedBy).HasMaxLength(200);
        builder.Property(x => x.ResolutionNote).HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One case per source (a cut reservation, or one overpayment of the loan): found again, never raised twice.
        builder.HasIndex(x => x.DedupKey).IsUnique();
        builder.HasIndex(x => x.Reference).IsUnique();
        // One refund posting per case, one case per approval.
        builder.HasIndex(x => x.PostingInstructionId).IsUnique();
        builder.HasIndex(x => x.ApprovalRequestId).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.IsOpen);
    }
}

public class MixedRepaymentAuditConfiguration : IEntityTypeConfiguration<MixedRepaymentAudit>
{
    public void Configure(EntityTypeBuilder<MixedRepaymentAudit> builder)
    {
        builder.ToTable("MixedRepaymentAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EntityType).IsRequired().HasMaxLength(30);
        builder.Property(x => x.Action).IsRequired().HasMaxLength(40);
        builder.Property(x => x.OldValue).HasMaxLength(60);
        builder.Property(x => x.NewValue).HasMaxLength(60);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(2000);
        builder.HasIndex(x => new { x.FacilityId, x.At });
        builder.HasIndex(x => x.EntityId);
    }
}
