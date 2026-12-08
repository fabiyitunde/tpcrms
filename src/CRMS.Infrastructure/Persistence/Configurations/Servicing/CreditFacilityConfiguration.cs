using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

/// <summary>
/// The unique indexes are what keep one facility per loan (CRMS-LR-003 FR-011). The code checks for an
/// existing facility first, but two officers booking at once both pass that check; the second insert
/// is then refused here instead of recording the loan twice.
/// </summary>
public class CreditFacilityConfiguration : IEntityTypeConfiguration<CreditFacility>
{
    public void Configure(EntityTypeBuilder<CreditFacility> builder)
    {
        builder.ToTable("CreditFacilities");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Track).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.BorrowerPartyName).IsRequired().HasMaxLength(300);
        builder.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        builder.Property(x => x.BorrowerType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Programme).HasMaxLength(100);
        builder.Property(x => x.Season).HasMaxLength(100);
        builder.Property(x => x.ProductCode).HasMaxLength(50);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);

        builder.Property(x => x.ApprovedAmount).HasPrecision(18, 2);
        builder.Property(x => x.FacilityLimit).HasPrecision(18, 2);
        builder.Property(x => x.BookedPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.DrawnPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.RequestedAmount).HasPrecision(18, 2);
        builder.Property(x => x.ApprovedEopAmount).HasPrecision(18, 2);

        builder.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        builder.Property(x => x.RepaymentAccountNumberMasked).HasMaxLength(30);
        builder.Property(x => x.RepaymentAccountRef).HasMaxLength(30);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Version).IsConcurrencyToken();
        // CRMS-LR-015: a historical loan's opening balance, under certification or certified. Null on a loan the CRMS booked.
        builder.Property(x => x.OpeningBalanceStatus).HasConversion<string>().HasMaxLength(30);

        builder.HasIndex(x => x.FacilityReference).IsUnique();
        builder.HasIndex(x => new { x.Track, x.SourceId, x.Cycle }).IsUnique();
        // MySQL allows any number of NULLs in a unique index, so facilities with no loan yet don't collide.
        builder.HasIndex(x => x.CbsLoanId).IsUnique();
        builder.HasIndex(x => x.Status);
        // The portal's servicing reads find a facility by its case reference (CRMS-LR-006).
        builder.HasIndex(x => new { x.Track, x.SourceReference });
        // The FAC dashboard lists a FAC's facilities by its party id (CRMS-LR-016 MOD-1, MOD-2).
        builder.HasIndex(x => new { x.Track, x.BorrowerPartyId });

        builder.HasMany(x => x.Attempts)
            .WithOne()
            .HasForeignKey(a => a.CreditFacilityId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(x => x.Drawdowns)
            .WithOne()
            .HasForeignKey(d => d.CreditFacilityId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Drawdowns).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.UndrawnAmount);
        builder.Ignore(x => x.CommittedDrawdowns);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsLive);
    }
}

public class FacilityBookingAttemptConfiguration : IEntityTypeConfiguration<FacilityBookingAttempt>
{
    public void Configure(EntityTypeBuilder<FacilityBookingAttempt> builder)
    {
        builder.ToTable("FacilityBookingAttempts");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.AttemptedBy).HasMaxLength(100);
        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        builder.Property(x => x.ErrorText).HasMaxLength(2000);
        builder.Property(x => x.ExposureMatchStatus).HasMaxLength(30);
        builder.Property(x => x.ExposureActiveDirectOutstanding).HasPrecision(18, 2);
        builder.Property(x => x.ExposureActiveContingent).HasPrecision(18, 2);
        builder.Property(x => x.ExposureError).HasMaxLength(500);

        builder.HasIndex(x => new { x.CreditFacilityId, x.AttemptNumber }).IsUnique();
    }
}

/// <summary>Each drawdown's core banking reference is unique, as core banking holds it (FR-011); and a core
/// banking transaction is counted against one drawdown only (BI-05).</summary>
public class FacilityDrawdownConfiguration : IEntityTypeConfiguration<FacilityDrawdown>
{
    public void Configure(EntityTypeBuilder<FacilityDrawdown> builder)
    {
        builder.ToTable("FacilityDrawdowns");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ExternalId).IsRequired().HasMaxLength(120);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.DisbursedAmount).HasPrecision(18, 2);
        builder.Property(x => x.UtilisationReference).HasMaxLength(100);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.DecidedByName).HasMaxLength(200);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.AwaitsCoreBanking);

        builder.HasIndex(x => x.ExternalId).IsUnique();
        builder.HasIndex(x => new { x.CreditFacilityId, x.Sequence }).IsUnique();
        // MySQL allows any number of NULLs: drawdowns not yet confirmed don't collide.
        builder.HasIndex(x => x.CbsTransactionId).IsUnique();
        builder.HasIndex(x => x.ApprovalRequestId);
    }
}

/// <summary>
/// One open booking request per facility (OpenSlot unique, NULL once closed), one request per idempotency key,
/// and one per booking instruction reference (FR-011, BI-04).
/// </summary>
public class FacilityBookingRequestConfiguration : IEntityTypeConfiguration<FacilityBookingRequest>
{
    public void Configure(EntityTypeBuilder<FacilityBookingRequest> builder)
    {
        builder.ToTable("FacilityBookingRequests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Track).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.BorrowerPartyName).IsRequired().HasMaxLength(300);
        builder.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        builder.Property(x => x.Programme).HasMaxLength(100);
        builder.Property(x => x.ProductCode).HasMaxLength(50);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.ApprovedAmount).HasPrecision(18, 2);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.InitialDrawdownAmount).HasPrecision(18, 2);
        builder.Property(x => x.DrawdownBasis).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ConditionsEvidenceJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.EvidenceSha256).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(150);
        builder.Property(x => x.InstructionReference).IsRequired().HasMaxLength(120);
        builder.Property(x => x.ApprovalReference).HasMaxLength(40);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.DecisionReason).HasMaxLength(1000);
        builder.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        builder.Property(x => x.LastOutcomeText).HasMaxLength(1000);
        builder.Property(x => x.InvestigationOwnerName).HasMaxLength(200);
        builder.Property(x => x.InvestigationReason).HasMaxLength(1000);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => x.IdempotencyKey).IsUnique();
        builder.HasIndex(x => x.OpenSlot).IsUnique();
        builder.HasIndex(x => x.FacilityId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.ApprovalRequestId);

        builder.HasMany(x => x.Events)
            .WithOne()
            .HasForeignKey(e => e.FacilityBookingRequestId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Events).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.MayBook);
    }
}

public class FacilityBookingRequestEventConfiguration : IEntityTypeConfiguration<FacilityBookingRequestEvent>
{
    public void Configure(EntityTypeBuilder<FacilityBookingRequestEvent> builder)
    {
        builder.ToTable("FacilityBookingRequestEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ToStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Detail).IsRequired().HasMaxLength(2000);
        builder.HasIndex(x => new { x.FacilityBookingRequestId, x.Sequence }).IsUnique();
    }
}
