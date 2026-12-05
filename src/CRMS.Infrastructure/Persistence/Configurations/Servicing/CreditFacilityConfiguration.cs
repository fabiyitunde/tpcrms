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

        builder.Property(x => x.CbsLoanAccountNumber).HasMaxLength(50);
        builder.Property(x => x.RepaymentAccountNumberMasked).HasMaxLength(30);
        builder.Property(x => x.RepaymentAccountRef).HasMaxLength(30);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.FacilityReference).IsUnique();
        builder.HasIndex(x => new { x.Track, x.SourceId, x.Cycle }).IsUnique();
        // MySQL allows any number of NULLs in a unique index, so facilities with no loan yet don't collide.
        builder.HasIndex(x => x.CbsLoanId).IsUnique();
        builder.HasIndex(x => x.Status);
        // The portal's servicing reads find a facility by its case reference (CRMS-LR-006).
        builder.HasIndex(x => new { x.Track, x.SourceReference });

        builder.HasMany(x => x.Attempts)
            .WithOne()
            .HasForeignKey(a => a.CreditFacilityId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);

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
