using CRMS.Domain.Aggregates.Rhshf;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Rhshf;

public class RhshfLoanRecommendationConfiguration : IEntityTypeConfiguration<RhshfLoanRecommendation>
{
    public void Configure(EntityTypeBuilder<RhshfLoanRecommendation> builder)
    {
        builder.ToTable("RhshfLoanRecommendations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RhshfCreditProfileId).IsRequired();
        builder.Property(x => x.OriginalLoanAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.RecommendedLoanAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Rationale).HasMaxLength(RhshfLoanRecommendation.MaxRationaleLength);
        builder.Property(x => x.AdjustmentsJson).HasColumnType("longtext");
        builder.Property(x => x.BreakdownJson).HasColumnType("longtext");
        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.Property(x => x.ModifiedBy).HasMaxLength(100);

        builder.HasIndex(x => new { x.RhshfCreditProfileId, x.CycleNumber, x.Version }).IsUnique();
    }
}
