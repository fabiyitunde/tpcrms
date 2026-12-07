using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// Exchange and e-WR verification and commodity valuation (CRMS-LR-008). Enums by name; money decimal(18,2); tonnes
// decimal(18,3); contractual dates DateOnly; audit times UTC. The database holds the guards: one record per receipt
// key, one live pledge per receipt, one live valuation per LR-007 allocation, one notice per (source, event id), one
// price per line and version; and the receipt's revision is its concurrency token (QCONS, EWR-019).

public class WarehouseReceiptVerificationConfiguration : IEntityTypeConfiguration<WarehouseReceiptVerification>
{
    public void Configure(EntityTypeBuilder<WarehouseReceiptVerification> builder)
    {
        builder.ToTable("WarehouseReceiptVerifications");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ReceiptKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ExchangeCode).IsRequired().HasMaxLength(20);
        builder.Property(x => x.ReceiptNumber).IsRequired().HasMaxLength(78);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.GmpBatchReference).HasMaxLength(100);
        builder.Property(x => x.OwnerPartyId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.OwnerName).IsRequired().HasMaxLength(300);
        builder.Property(x => x.Commodity).IsRequired().HasMaxLength(60);
        builder.Property(x => x.DeclaredGrade).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Grade).HasMaxLength(40);
        builder.Property(x => x.ExpectedWarehouseCode).HasMaxLength(60);
        builder.Property(x => x.WarehouseCode).HasMaxLength(60);
        builder.Property(x => x.DeclaredTonnes).HasPrecision(18, 3);
        builder.Property(x => x.DeliveredTonnes).HasPrecision(18, 3);
        builder.Property(x => x.AcceptedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.RejectedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.ValuedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.OffsetPricePerTonne).HasPrecision(18, 2);
        builder.Property(x => x.OffsetValueAtVerification).HasPrecision(18, 2);
        builder.Property(x => x.SalePricePerTonne).HasPrecision(18, 2);
        builder.Property(x => x.SaleValueAtVerification).HasPrecision(18, 2);
        builder.Property(x => x.VerificationFingerprint).HasMaxLength(64);
        builder.Property(x => x.RegistryStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.OwnershipStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EncumbranceStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Source).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.HoldReason).HasMaxLength(2000);
        builder.Property(x => x.VerificationReference).HasMaxLength(200);
        builder.Property(x => x.ExternalReference).HasMaxLength(200);
        builder.Property(x => x.EvidenceSha256).HasMaxLength(64);
        builder.Property(x => x.EvidenceReference).HasMaxLength(500);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.PendingAction).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.PendingByName).HasMaxLength(200);
        builder.Property(x => x.PendingFactsJson).HasMaxLength(4000);
        builder.Property(x => x.PendingEvidenceSha256).HasMaxLength(64);
        builder.Property(x => x.PendingEvidenceReference).HasMaxLength(500);
        builder.Property(x => x.PendingReason).HasMaxLength(2000);
        builder.Property(x => x.StatusBeforePending).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RegisteredByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => x.ReceiptKey).IsUnique();
        builder.HasIndex(x => new { x.OwnerPartyId, x.Status });
        builder.HasIndex(x => x.GmpBatchReference);

        builder.HasMany(x => x.History).WithOne().HasForeignKey(e => e.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.History).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_history");

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.AvailableTonnes);
        builder.Ignore(x => x.ExchangeRefused);
        builder.Ignore(x => x.PendingFacts);
    }
}

public class WarehouseReceiptVerificationEventConfiguration : IEntityTypeConfiguration<WarehouseReceiptVerificationEvent>
{
    public void Configure(EntityTypeBuilder<WarehouseReceiptVerificationEvent> builder)
    {
        builder.ToTable("WarehouseReceiptVerificationEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ToStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Detail).HasMaxLength(2000);
        builder.Property(x => x.AcceptedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.ValuedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.EvidenceSha256).HasMaxLength(64);
        builder.HasIndex(x => new { x.ReceiptId, x.Sequence }).IsUnique();
    }
}

public class CommodityPriceVersionConfiguration : IEntityTypeConfiguration<CommodityPriceVersion>
{
    public void Configure(EntityTypeBuilder<CommodityPriceVersion> builder)
    {
        builder.ToTable("CommodityPriceVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Commodity).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Grade).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Route).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Unit).IsRequired().HasMaxLength(10);
        builder.Property(x => x.PricePerTonne).HasPrecision(18, 2);
        builder.Property(x => x.PriceSource).IsRequired().HasMaxLength(200);
        builder.Property(x => x.SourceReference).HasMaxLength(200);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(1000);
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasIndex(x => new { x.Programme, x.Commodity, x.Grade, x.Route, x.Version }).IsUnique();
        builder.Ignore(x => x.DomainEvents);
    }
}

public class CommodityValuationConfiguration : IEntityTypeConfiguration<CommodityValuation>
{
    public void Configure(EntityTypeBuilder<CommodityValuation> builder)
    {
        builder.ToTable("CommodityValuations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PortalAllocationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ReceiptKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.OwnerPartyId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Route).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.FacilityReference).HasMaxLength(100);
        builder.Property(x => x.Tonnes).HasPrecision(18, 3);
        builder.Property(x => x.Commodity).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Grade).IsRequired().HasMaxLength(40);
        builder.Property(x => x.PricePerTonne).HasPrecision(18, 2);
        builder.Property(x => x.PriceSource).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.GrossValue).HasPrecision(18, 2);
        builder.Property(x => x.AdjustmentsTotal).HasPrecision(18, 2);
        builder.Property(x => x.DeductionsTotal).HasPrecision(18, 2);
        builder.Property(x => x.NetValue).HasPrecision(18, 2);
        builder.Property(x => x.Fingerprint).HasMaxLength(64);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);
        builder.Property(x => x.ReleaseRequestedBy).HasMaxLength(200);
        builder.Property(x => x.ReleaseReason).HasMaxLength(1000);
        builder.Property(x => x.SettlementReference).HasMaxLength(120);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Revision).IsConcurrencyToken();

        // One live valuation per LR-007 allocation: the allocation id is held while the valuation is live and NULL once it
        // is rejected or released (MySQL lets many rows hold NULL in a unique index). The allocation is LR-007's
        // GrainAllocation; it is named by id only, so the two builds stay separate tables with no second allocation register.
        builder.HasIndex(x => x.LiveGrainAllocationId).IsUnique();
        builder.HasIndex(x => x.GrainAllocationId);
        builder.HasIndex(x => x.PortalAllocationId);
        builder.HasIndex(x => x.ReceiptId);
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasOne<WarehouseReceiptVerification>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CommodityPriceVersion>().WithMany().HasForeignKey(x => x.PriceVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Items).WithOne().HasForeignKey(l => l.ValuationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_items");
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.HoldsQuantity);
    }
}

public class CommodityValuationItemConfiguration : IEntityTypeConfiguration<CommodityValuationItem>
{
    public void Configure(EntityTypeBuilder<CommodityValuationItem> builder)
    {
        builder.ToTable("CommodityValuationItems");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Code).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
    }
}

public class WarehouseReceiptPledgeConfiguration : IEntityTypeConfiguration<WarehouseReceiptPledge>
{
    public void Configure(EntityTypeBuilder<WarehouseReceiptPledge> builder)
    {
        builder.ToTable("WarehouseReceiptPledges");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ReceiptKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.LiveReceiptKey).HasMaxLength(100);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.PledgedTonnes).HasPrecision(18, 3);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.ReleaseRequestedBy).HasMaxLength(200);
        builder.Property(x => x.ReleaseReason).HasMaxLength(1000);
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);
        builder.Property(x => x.Revision).IsConcurrencyToken();

        // One live pledge per receipt: the key is held while pending, active or being released, and NULL afterwards.
        builder.HasIndex(x => x.LiveReceiptKey).IsUnique();
        builder.HasIndex(x => x.ReceiptId);
        builder.HasIndex(x => x.FacilityId);
        builder.HasOne<WarehouseReceiptVerification>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsLive);
    }
}

public class ReceiptStatusNoticeConfiguration : IEntityTypeConfiguration<ReceiptStatusNotice>
{
    public void Configure(EntityTypeBuilder<ReceiptStatusNotice> builder)
    {
        builder.ToTable("ReceiptStatusNotices");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(40);
        builder.Property(x => x.EventId).IsRequired().HasMaxLength(120);
        builder.Property(x => x.ReceiptKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.RegistryStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EncumbranceStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PayloadSha256).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Detail).HasMaxLength(1000);
        builder.HasIndex(x => new { x.Source, x.EventId }).IsUnique();
        builder.HasIndex(x => x.ReceiptKey);
        builder.Ignore(x => x.DomainEvents);
    }
}
