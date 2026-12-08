using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

/// <summary>FAC statements and schedule documents (CRMS-LR-016 §13 FacStatementGenerationAudit).</summary>
public class FacStatementConfiguration : IEntityTypeConfiguration<FacStatement>
{
    public void Configure(EntityTypeBuilder<FacStatement> b)
    {
        b.ToTable("FacStatements");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        b.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.CaseReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.BorrowerPartyId).HasMaxLength(100);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.WithheldCode).HasMaxLength(40);
        b.Property(x => x.WithheldReason).HasMaxLength(1000);
        b.Property(x => x.ReconciliationStatus).IsRequired().HasMaxLength(20);
        b.Property(x => x.ScheduleFingerprint).HasMaxLength(64);
        b.Property(x => x.OpeningTotal).HasPrecision(18, 2);
        b.Property(x => x.ClosingTotal).HasPrecision(18, 2);
        b.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.Audience).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PortalRequestId).HasMaxLength(64);
        b.Property(x => x.RequestedById).IsRequired().HasMaxLength(100);
        b.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        b.HasIndex(x => x.Reference).IsUnique();
        // Idempotent on the portal's own request id; MySQL allows any number of NULLs (staff requests).
        b.HasIndex(x => x.PortalRequestId).IsUnique();
        b.HasIndex(x => new { x.FacilityId, x.GeneratedAt });
        b.Ignore(x => x.DomainEvents);
    }
}

/// <summary>Every access to a FAC document, allowed or refused (CRMS-LR-016 §10, FAC-030). Append-only.</summary>
public class FacDocumentAccessConfiguration : IEntityTypeConfiguration<FacDocumentAccess>
{
    public void Configure(EntityTypeBuilder<FacDocumentAccess> b)
    {
        b.ToTable("FacDocumentAccessLog");
        b.HasKey(x => x.Id);
        b.Property(x => x.Audience).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ActorId).IsRequired().HasMaxLength(100);
        b.Property(x => x.ActorName).HasMaxLength(200);
        b.Property(x => x.FacId).HasMaxLength(100);
        b.Property(x => x.CaseReference).HasMaxLength(80);
        b.Property(x => x.StatementReference).HasMaxLength(40);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Format).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Action).IsRequired().HasMaxLength(20);
        b.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.HasIndex(x => new { x.FacilityId, x.At });
        b.HasIndex(x => x.StatementId);
        b.HasIndex(x => new { x.FacId, x.At });
        b.Ignore(x => x.DomainEvents);
    }
}
