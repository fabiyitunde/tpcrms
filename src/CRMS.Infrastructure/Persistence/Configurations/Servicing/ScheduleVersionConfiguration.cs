using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// CRMS-LR-004 DB-REQ: schedule versions and amendment requests. Money is decimal(18,2) as core banking gives
// it; rates decimal(9,6). The database, not the page, holds the invariants that matter when two people or two
// servers act at once: a version number is unique per facility, a facility has at most one active version
// (ActiveFacilityKey is the facility id only while active, and MySQL allows many NULLs in a unique index),
// every row carries a concurrency token, and lines and steps hang off their parent by foreign key.

public class ScheduleVersionConfiguration : IEntityTypeConfiguration<ScheduleVersion>
{
    public void Configure(EntityTypeBuilder<ScheduleVersion> builder)
    {
        builder.ToTable("ScheduleVersions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Track).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Programme).HasMaxLength(50);
        builder.Property(x => x.ProductCode).HasMaxLength(50);
        builder.Property(x => x.BorrowerPartyName).IsRequired().HasMaxLength(300);
        builder.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Source).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.EngineVersion).IsRequired().HasMaxLength(60);
        builder.Property(x => x.TermsJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.Fingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.LinesFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.InvariantFailures).HasMaxLength(4000);
        builder.Property(x => x.HeldReason).HasMaxLength(4000);

        builder.Property(x => x.PrincipalBasis).HasPrecision(18, 2);
        builder.Property(x => x.TotalPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.TotalInterest).HasPrecision(18, 2);
        builder.Property(x => x.TotalFees).HasPrecision(18, 2);
        builder.Property(x => x.TotalPenalties).HasPrecision(18, 2);
        builder.Property(x => x.TotalDue).HasPrecision(18, 2);

        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.HasIndex(x => new { x.FacilityId, x.VersionNumber }).IsUnique();
        builder.HasIndex(x => x.ActiveFacilityKey).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.LinesFingerprint });
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.ScheduleVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ScheduleVersionLineConfiguration : IEntityTypeConfiguration<ScheduleVersionLine>
{
    public void Configure(EntityTypeBuilder<ScheduleVersionLine> builder)
    {
        builder.ToTable("ScheduleVersionLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OpeningPrincipal).HasPrecision(18, 2);
        builder.Property(x => x.PrincipalDue).HasPrecision(18, 2);
        builder.Property(x => x.InterestDue).HasPrecision(18, 2);
        builder.Property(x => x.FeesDue).HasPrecision(18, 2);
        builder.Property(x => x.PenaltiesDue).HasPrecision(18, 2);
        builder.Property(x => x.TotalDue).HasPrecision(18, 2);
        builder.Property(x => x.ClosingPrincipal).HasPrecision(18, 2);
        builder.HasIndex(x => new { x.ScheduleVersionId, x.Period }).IsUnique();
        builder.Ignore(x => x.Values);
    }
}

public class ScheduleAmendmentRequestConfiguration : IEntityTypeConfiguration<ScheduleAmendmentRequest>
{
    public void Configure(EntityTypeBuilder<ScheduleAmendmentRequest> builder)
    {
        builder.ToTable("ScheduleAmendmentRequests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.NewInterestRate).HasPrecision(9, 6);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.ApprovalReference).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.DecidedByName).HasMaxLength(200);
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);
        builder.Property(x => x.LastError).HasMaxLength(2000);
        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.ScheduleAmendmentRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.AwaitsReadBack);
        builder.Ignore(x => x.SendInFlightSince);
        builder.Ignore(x => x.CoreBankingComment);
    }
}

public class ScheduleAmendmentStepConfiguration : IEntityTypeConfiguration<ScheduleAmendmentStep>
{
    public void Configure(EntityTypeBuilder<ScheduleAmendmentStep> builder)
    {
        builder.ToTable("ScheduleAmendmentSteps");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.HasIndex(x => new { x.ScheduleAmendmentRequestId, x.Sequence }).IsUnique();
    }
}
