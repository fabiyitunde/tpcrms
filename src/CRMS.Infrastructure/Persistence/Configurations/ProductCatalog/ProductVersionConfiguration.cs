using CRMS.Domain.Aggregates.ProductCatalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.ProductCatalog;

// Product versions and programme mappings (CRMS-LR-002). The unique indexes are the database's half of
// the rules: one number per version, one Active version per product (SEC-02), one open change per
// product (SEC-09), and one open difference per version and set of core banking terms. MySQL lets any
// number of rows hold NULL in a unique index, which is how the markers say "only one of these".

public class LoanProductVersionConfiguration : IEntityTypeConfiguration<LoanProductVersion>
{
    public void Configure(EntityTypeBuilder<LoanProductVersion> builder)
    {
        builder.ToTable("LoanProductVersions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProductCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.EligibleBorrowerTypes).IsRequired().HasMaxLength(500);
        builder.Property(x => x.RepaymentChannels).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.MinAmount).HasPrecision(18, 2);
        builder.Property(x => x.MaxAmount).HasPrecision(18, 2);
        foreach (var p in new[] { nameof(LoanProductVersion.InterestPolicy), nameof(LoanProductVersion.RepaymentPolicy),
                     nameof(LoanProductVersion.GracePolicy), nameof(LoanProductVersion.FeePolicy),
                     nameof(LoanProductVersion.CollateralPolicy), nameof(LoanProductVersion.DisbursementPolicy) })
            builder.Property(p).HasMaxLength(LoanProductVersion.MaxPolicyLength);
        builder.Property(x => x.ApprovalReference).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.CbsTermsJson).IsRequired().HasColumnType("text");
        builder.Property(x => x.CbsTermsFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(2000);
        builder.Property(x => x.PendingRetirementReason).HasMaxLength(2000);
        builder.Property(x => x.RetirementRequestedByName).HasMaxLength(200);
        builder.Property(x => x.RetiredByName).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => new { x.LoanProductId, x.VersionNumber }).IsUnique();
        builder.HasIndex(x => new { x.LoanProductId, x.ActiveMarker }).IsUnique();
        builder.HasIndex(x => new { x.LoanProductId, x.OpenMarker }).IsUnique();
        builder.HasIndex(x => new { x.LoanProductId, x.EffectiveFrom });

        builder.HasOne<LoanProduct>().WithMany().HasForeignKey(x => x.LoanProductId).OnDelete(DeleteBehavior.Restrict);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.BorrowerTypes);
        builder.Ignore(x => x.Channels);
        builder.Ignore(x => x.IsApproved);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.HasPendingRetirement);
        builder.Ignore(x => x.Terms);
        builder.Ignore(x => x.CoreBankingTerms);
    }
}

public class ProgrammeProductMappingConfiguration : IEntityTypeConfiguration<ProgrammeProductMapping>
{
    public void Configure(EntityTypeBuilder<ProgrammeProductMapping> builder)
    {
        builder.ToTable("ProgrammeProductMappings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ProductCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ApprovalReference).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(2000);
        builder.Property(x => x.PendingEndReason).HasMaxLength(2000);
        builder.Property(x => x.EndRequestedByName).HasMaxLength(200);
        builder.Property(x => x.EndedByName).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => new { x.ProgrammeCode, x.LoanProductId, x.OpenMarker }).IsUnique();
        builder.HasIndex(x => new { x.ProgrammeCode, x.LoanProductId, x.EffectiveFrom });

        builder.HasOne<LoanProduct>().WithMany().HasForeignKey(x => x.LoanProductId).OnDelete(DeleteBehavior.Restrict);

        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProductConfigurationChangeConfiguration : IEntityTypeConfiguration<ProductConfigurationChange>
{
    public void Configure(EntityTypeBuilder<ProductConfigurationChange> builder)
    {
        builder.ToTable("ProductConfigurationChanges");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProductCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.SubjectType).IsRequired().HasMaxLength(30);
        builder.Property(x => x.ProgrammeCode).HasMaxLength(50);
        builder.Property(x => x.Action).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Detail).HasMaxLength(ProductConfigurationChange.MaxDetailLength);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.HasIndex(x => new { x.LoanProductId, x.OccurredAt });
        builder.HasIndex(x => x.SubjectId);
    }
}

public class ProductTermsExceptionConfiguration : IEntityTypeConfiguration<ProductTermsException>
{
    public void Configure(EntityTypeBuilder<ProductTermsException> builder)
    {
        builder.ToTable("ProductTermsExceptions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProductCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ExpectedFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ActualFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ActualTermsJson).IsRequired().HasColumnType("text");
        builder.Property(x => x.Differences).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.DetectedDuring).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => new { x.LoanProductVersionId, x.ActualFingerprint, x.OpenMarker }).IsUnique();
        builder.HasIndex(x => new { x.LoanProductId, x.Status });

        builder.Ignore(x => x.DomainEvents);
    }
}
