using CRMS.Domain.Aggregates.Rhshf;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Rhshf;

/// <summary>Own aggregate, own table — see RhshfCreditPaper's own doc comment. One paper per cycle.</summary>
public class RhshfCreditPaperConfiguration : IEntityTypeConfiguration<RhshfCreditPaper>
{
    public void Configure(EntityTypeBuilder<RhshfCreditPaper> builder)
    {
        builder.ToTable("RhshfCreditPapers");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ContentJson).IsRequired().HasColumnType("longtext");
        // A second line of defence behind the domain's own revision check: two saves made from the
        // same revision cannot both reach the row.
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => new { x.RhshfCreditProfileId, x.CycleNumber }).IsUnique();
    }
}
