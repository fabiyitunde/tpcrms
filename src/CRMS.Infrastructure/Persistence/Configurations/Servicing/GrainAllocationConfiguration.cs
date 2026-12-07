using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// GMP batch classification and settlement exclusivity (CRMS-LR-007). Enums by name; money decimal(18,2); tonnes
// decimal(18,3). The duplicate guards are the database's: one allocation per portal id, one message per revision, one
// register row per economic quantity and per batch, one reservation per source, and concurrency tokens on every row
// two requests could change at once.

public class GrainAllocationConfiguration : IEntityTypeConfiguration<GrainAllocation>
{
    public void Configure(EntityTypeBuilder<GrainAllocation> builder)
    {
        builder.ToTable("GrainAllocations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.PortalAllocationId).IsRequired().HasMaxLength(GrainAllocation.MaxPortalIdLength);
        builder.Property(x => x.Route).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.HoldReason).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RefusalCode).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.StatusReason).HasMaxLength(1000);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.FacId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.CaseReference).HasMaxLength(100);
        builder.Property(x => x.FacilityReference).HasMaxLength(100);
        builder.Property(x => x.BatchReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.EconomicQuantityKey).IsRequired().HasMaxLength(GrainQuantityLedger.MaxKeyLength);
        builder.Property(x => x.ExchangeOperator).HasMaxLength(40);
        builder.Property(x => x.WarehouseReceiptNumber).HasMaxLength(80);
        builder.Property(x => x.Commodity).HasMaxLength(60);
        builder.Property(x => x.Season).HasMaxLength(40);
        builder.Property(x => x.QcReference).HasMaxLength(80);
        builder.Property(x => x.AcceptedQuantityMt).HasPrecision(18, 3);
        builder.Property(x => x.RequestedQuantityMt).HasPrecision(18, 3);
        builder.Property(x => x.AppliedQuantityMt).HasPrecision(18, 3);
        builder.Property(x => x.HeldQuantityMt).HasPrecision(18, 3);
        builder.Property(x => x.ValuePerMt).HasPrecision(18, 2);
        builder.Property(x => x.GrossValue).HasPrecision(18, 2);
        builder.Property(x => x.Deductions).HasPrecision(18, 2);
        builder.Property(x => x.NetValue).HasPrecision(18, 2);
        builder.Property(x => x.AppliedAmount).HasPrecision(18, 2);
        builder.Property(x => x.HeldAmount).HasPrecision(18, 2);
        builder.Property(x => x.OutstandingAtCheck).HasPrecision(18, 2);
        builder.Property(x => x.ReservedBeforeAtCheck).HasPrecision(18, 2);
        builder.Property(x => x.MaximumAmountAtCheck).HasPrecision(18, 2);
        builder.Property(x => x.ConfirmedAmount).HasPrecision(18, 2);
        builder.Property(x => x.CapBasis).HasMaxLength(30);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.PriceReference).HasMaxLength(80);
        builder.Property(x => x.ValuationVersion).HasMaxLength(40);
        builder.Property(x => x.PortalMakerId).HasMaxLength(100);
        builder.Property(x => x.PortalMakerName).HasMaxLength(200);
        builder.Property(x => x.PortalCheckerId).HasMaxLength(100);
        builder.Property(x => x.PortalCheckerName).HasMaxLength(200);
        builder.Property(x => x.SettlementStatus).HasMaxLength(20);
        builder.Property(x => x.SettlementReference).HasMaxLength(80);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.ApprovalReference).HasMaxLength(40);
        builder.Property(x => x.PostingReference).HasMaxLength(40);
        builder.Property(x => x.CbsTransactionReference).HasMaxLength(40);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.PortalAllocationId).IsUnique();
        builder.HasIndex(x => x.Reference).IsUnique();
        // One allocation per approval and per posting: an approval or a posting can never settle two allocations.
        builder.HasIndex(x => x.ApprovalRequestId).IsUnique();
        builder.HasIndex(x => x.PostingInstructionId).IsUnique();
        builder.HasIndex(x => x.EconomicQuantityKey);
        builder.HasIndex(x => x.BatchReference);
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasIndex(x => new { x.Status, x.LastChangedAt });

        builder.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.GrainAllocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.AuditTrail).WithOne().HasForeignKey(a => a.GrainAllocationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Messages).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_messages");
        builder.Navigation(x => x.AuditTrail).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_audit");

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.Facts);
        builder.Ignore(x => x.HasPosting);
        builder.Ignore(x => x.IsCancellable);
        builder.Ignore(x => x.IsReevaluable);
        builder.Ignore(x => x.IsFinal);
    }
}

public class GrainAllocationMessageConfiguration : IEntityTypeConfiguration<GrainAllocationMessage>
{
    public void Configure(EntityTypeBuilder<GrainAllocationMessage> builder)
    {
        builder.ToTable("GrainAllocationMessages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Route).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.PayloadHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.PayloadJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.AnswerJson).HasMaxLength(8000);
        // The same revision of an allocation is one message, whoever sends it and however often (GMP-014, GMP-023).
        builder.HasIndex(x => new { x.GrainAllocationId, x.Revision }).IsUnique();
    }
}

public class GrainAllocationAuditConfiguration : IEntityTypeConfiguration<GrainAllocationAudit>
{
    public void Configure(EntityTypeBuilder<GrainAllocationAudit> builder)
    {
        builder.ToTable("GrainAllocationAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).IsRequired().HasMaxLength(60);
        builder.Property(x => x.OldValue).HasMaxLength(200);
        builder.Property(x => x.NewValue).HasMaxLength(200);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.HasIndex(x => new { x.GrainAllocationId, x.Sequence }).IsUnique();
    }
}

public class GrainQuantityLedgerConfiguration : IEntityTypeConfiguration<GrainQuantityLedger>
{
    public void Configure(EntityTypeBuilder<GrainQuantityLedger> builder)
    {
        builder.ToTable("GrainQuantityLedgers", t =>
        {
            // The quantity invariant in the database itself, not only in code (EX-009, QTY).
            t.HasCheckConstraint("CK_GrainQuantityLedgers_NonNegative", "`CashMt` >= 0 AND `OffsetMt` >= 0 AND `HeldMt` >= 0");
            t.HasCheckConstraint("CK_GrainQuantityLedgers_WithinAccepted", "`CashMt` + `OffsetMt` + `HeldMt` <= `AcceptedMt`");
        });
        builder.HasKey(x => x.EconomicQuantityKey);
        builder.Property(x => x.EconomicQuantityKey).HasMaxLength(GrainQuantityLedger.MaxKeyLength).ValueGeneratedNever();
        builder.Property(x => x.BatchReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.ExchangeOperator).HasMaxLength(40);
        builder.Property(x => x.WarehouseReceiptNumber).HasMaxLength(80);
        builder.Property(x => x.FacId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Commodity).HasMaxLength(60);
        builder.Property(x => x.Season).HasMaxLength(40);
        builder.Property(x => x.AcceptedMt).HasPrecision(18, 3);
        builder.Property(x => x.CashMt).HasPrecision(18, 3);
        builder.Property(x => x.OffsetMt).HasPrecision(18, 3);
        builder.Property(x => x.HeldMt).HasPrecision(18, 3);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One batch, one receipt; one receipt, one batch (the key is the receipt when there is one) (EX-002).
        builder.HasIndex(x => x.BatchReference).IsUnique();
        builder.Ignore(x => x.ClaimedMt);
        builder.Ignore(x => x.UnallocatedMt);
    }
}

public class RepaymentReservationConfiguration : IEntityTypeConfiguration<RepaymentReservation>
{
    public void Configure(EntityTypeBuilder<RepaymentReservation> builder)
    {
        builder.ToTable("RepaymentReservations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Channel).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceKey).IsRequired().HasMaxLength(120);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PriorityRule).IsRequired().HasMaxLength(40);
        builder.Property(x => x.CapBasis).IsRequired().HasMaxLength(30);
        builder.Property(x => x.OutstandingAtReserve).HasPrecision(18, 2);
        builder.Property(x => x.ReservedBeforeAtReserve).HasPrecision(18, 2);
        builder.Property(x => x.CloseReason).HasMaxLength(300);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // One reservation per source: the same allocation or cash receipt can never reserve twice.
        builder.HasIndex(x => new { x.Channel, x.SourceKey }).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.IsActive);
    }
}

public class FacilityReservationLedgerConfiguration : IEntityTypeConfiguration<FacilityReservationLedger>
{
    public void Configure(EntityTypeBuilder<FacilityReservationLedger> builder)
    {
        builder.ToTable("FacilityReservationLedgers", t =>
            t.HasCheckConstraint("CK_FacilityReservationLedgers_NonNegative", "`ActiveTotal` >= 0 AND `ActiveCount` >= 0"));
        builder.HasKey(x => x.FacilityId);
        builder.Property(x => x.FacilityId).ValueGeneratedNever();
        builder.Property(x => x.ActiveTotal).HasPrecision(18, 2);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
    }
}
