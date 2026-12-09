using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

/// <summary>
/// The canonical borrower cross-reference (CRMS-LR-018 §5, §16 "missing unique constraints", INT-006). The two unique indexes
/// are the rule: a participant maps to one core banking client in its source system, and a client to one participant. Two
/// bookings racing to link differently both pass the code's check; the second insert is refused here.
/// </summary>
public class BorrowerPartyLinkConfiguration : IEntityTypeConfiguration<BorrowerPartyLink>
{
    public void Configure(EntityTypeBuilder<BorrowerPartyLink> builder)
    {
        builder.ToTable("BorrowerPartyLinks");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SourceSystem).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ExternalPartyId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.LegalBorrowerType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Programme).HasMaxLength(100);
        builder.Property(x => x.FirstFacilityReference).IsRequired().HasMaxLength(100);

        builder.HasIndex(x => new { x.SourceSystem, x.ExternalPartyId }).IsUnique();
        builder.HasIndex(x => new { x.SourceSystem, x.CbsClientId }).IsUnique();
        builder.HasIndex(x => x.CbsClientId);
        builder.HasIndex(x => x.FirstFacilityId);
    }
}
