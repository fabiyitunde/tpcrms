using CRMS.Domain.Aggregates.Certification;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Certification;

// Release certification (CRMS-LR-020): gates with their criteria, BOA signatories and history; imported test runs; the
// evidence register; and the shadow postings recorded while a posting switch is in shadow.

public class ReleaseGateConfiguration : IEntityTypeConfiguration<ReleaseGate>
{
    public void Configure(EntityTypeBuilder<ReleaseGate> b)
    {
        b.ToTable("ReleaseGates");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.Environment).IsRequired().HasMaxLength(50);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(150);
        b.Property(x => x.Title).IsRequired().HasMaxLength(200);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.SubmittedFingerprint).HasMaxLength(64);
        b.Property(x => x.SubmittedByName).HasMaxLength(200);
        b.Property(x => x.ApprovalReference).HasMaxLength(50);
        b.Property(x => x.SignedFingerprint).HasMaxLength(64);
        b.Property(x => x.SignedBy).HasMaxLength(1000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();

        // One gate per code, programme and environment: two people opening the same gate at once get one.
        b.HasIndex(x => new { x.Code, x.Programme, x.Environment }).IsUnique();
        b.HasIndex(x => x.Reference).IsUnique();

        b.HasMany(x => x.Criteria).WithOne().HasForeignKey(c => c.ReleaseGateId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Signatories).WithOne().HasForeignKey(c => c.ReleaseGateId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Events).WithOne().HasForeignKey(c => c.ReleaseGateId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Criteria).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Signatories).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Events).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.IsSigned);
    }
}

public class ReleaseGateCriterionConfiguration : IEntityTypeConfiguration<ReleaseGateCriterion>
{
    public void Configure(EntityTypeBuilder<ReleaseGateCriterion> b)
    {
        b.ToTable("ReleaseGateCriteria");
        b.HasKey(x => x.Id);
        b.Property(x => x.Key).IsRequired().HasMaxLength(20);
        b.Property(x => x.Text).IsRequired().HasMaxLength(1000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.EvidenceReferences).HasMaxLength(2000);
        b.Property(x => x.Note).HasMaxLength(2000);
        b.Property(x => x.AssessedByName).HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.HasIndex(x => new { x.ReleaseGateId, x.Key }).IsUnique();
    }
}

public class ReleaseGateSignatoryConfiguration : IEntityTypeConfiguration<ReleaseGateSignatory>
{
    public void Configure(EntityTypeBuilder<ReleaseGateSignatory> b)
    {
        b.ToTable("ReleaseGateSignatories");
        b.HasKey(x => x.Id);
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.SignatoryName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(300);
        b.Property(x => x.RecordedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.HasIndex(x => new { x.ReleaseGateId, x.Sequence }).IsUnique();
    }
}

public class ReleaseGateEventConfiguration : IEntityTypeConfiguration<ReleaseGateEvent>
{
    public void Configure(EntityTypeBuilder<ReleaseGateEvent> b)
    {
        b.ToTable("ReleaseGateEvents");
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).IsRequired().HasMaxLength(50);
        b.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Detail).IsRequired().HasMaxLength(4000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.HasIndex(x => new { x.ReleaseGateId, x.Sequence }).IsUnique();
    }
}

public class ReleaseTestRunConfiguration : IEntityTypeConfiguration<ReleaseTestRun>
{
    public void Configure(EntityTypeBuilder<ReleaseTestRun> b)
    {
        b.ToTable("ReleaseTestRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(50);
        b.Property(x => x.Suite).IsRequired().HasMaxLength(100);
        b.Property(x => x.Environment).IsRequired().HasMaxLength(50);
        b.Property(x => x.Commit).IsRequired().HasMaxLength(100);
        b.Property(x => x.MigrationVersion).HasMaxLength(150);
        b.Property(x => x.Command).HasMaxLength(4000);
        b.Property(x => x.ArtefactFileName).IsRequired().HasMaxLength(300);
        b.Property(x => x.ArtefactPath).IsRequired().HasMaxLength(500);
        b.Property(x => x.ArtefactSha256).IsRequired().HasMaxLength(64);
        b.Property(x => x.ImportedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ReviewedByName).HasMaxLength(200);
        b.Property(x => x.ReviewNote).HasMaxLength(2000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();
        // The same bundle imported twice is one run.
        b.HasIndex(x => x.ArtefactSha256).IsUnique();
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => new { x.Suite, x.ImportedAt });
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.Succeeded);
    }
}

public class ReleaseEvidenceRecordConfiguration : IEntityTypeConfiguration<ReleaseEvidenceRecord>
{
    public void Configure(EntityTypeBuilder<ReleaseEvidenceRecord> b)
    {
        b.ToTable("ReleaseEvidenceRecords");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(50);
        b.Property(x => x.Issue).IsRequired().HasMaxLength(20);
        b.Property(x => x.RequirementId).IsRequired().HasMaxLength(50);
        b.Property(x => x.TestId).IsRequired().HasMaxLength(400);
        b.Property(x => x.Suite).HasMaxLength(100);
        b.Property(x => x.Environment).IsRequired().HasMaxLength(50);
        b.Property(x => x.Commit).IsRequired().HasMaxLength(100);
        b.Property(x => x.MigrationVersion).HasMaxLength(150);
        b.Property(x => x.Expected).IsRequired().HasMaxLength(2000);
        b.Property(x => x.Actual).IsRequired().HasMaxLength(2000);
        b.Property(x => x.Difference).HasMaxLength(1000);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EvidenceReference).IsRequired().HasMaxLength(500);
        b.Property(x => x.ArtefactPath).HasMaxLength(500);
        b.Property(x => x.ArtefactSha256).IsRequired().HasMaxLength(64);
        b.Property(x => x.RecordedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ReviewedByName).HasMaxLength(200);
        b.Property(x => x.ReviewNote).HasMaxLength(2000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => x.Reference).IsUnique();
        // One line per run, requirement and test: a run imported again adds nothing.
        b.HasIndex(x => new { x.TestRunId, x.Issue, x.RequirementId, x.TestId }).IsUnique();
        b.HasIndex(x => new { x.Issue, x.RequirementId });
        b.Ignore(x => x.DomainEvents);
    }
}

public class ShadowPostingRecordConfiguration : IEntityTypeConfiguration<ShadowPostingRecord>
{
    public void Configure(EntityTypeBuilder<ShadowPostingRecord> b)
    {
        b.ToTable("ShadowPostingRecords");
        b.HasKey(x => x.Id);
        b.Property(x => x.SourceSystem).IsRequired().HasMaxLength(30);
        b.Property(x => x.SourceTransactionId).IsRequired().HasMaxLength(150);
        b.Property(x => x.TransactionType).IsRequired().HasMaxLength(50);
        b.Property(x => x.TypeCode).IsRequired().HasMaxLength(20);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        b.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        b.Property(x => x.ProductCode).HasMaxLength(50);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.CbsAmount).HasPrecision(18, 2);
        b.Property(x => x.Difference).HasPrecision(18, 2);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.ShadowSwitches).IsRequired().HasMaxLength(500);
        b.Property(x => x.Environment).IsRequired().HasMaxLength(50);
        b.Property(x => x.RecordedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ComparisonNote).HasMaxLength(1000);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        b.Property(x => x.Revision).IsConcurrencyToken();
        // What the CRMS would have posted, once per source transaction and type.
        b.HasIndex(x => new { x.SourceSystem, x.SourceTransactionId, x.TransactionType }).IsUnique();
        b.HasIndex(x => new { x.Status, x.RecordedAt });
        b.HasIndex(x => x.FacilityId);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.IsFinal);
    }
}

public class PilotDailySlotConfiguration : IEntityTypeConfiguration<PilotDailySlot>
{
    public void Configure(EntityTypeBuilder<PilotDailySlot> b)
    {
        b.ToTable("PilotDailySlots");
        b.HasKey(x => x.Id);
        b.Property(x => x.SwitchName).IsRequired().HasMaxLength(100);
        b.Property(x => x.SourceKey).IsRequired().HasMaxLength(200);
        b.Property(x => x.CreatedBy).HasMaxLength(200);
        b.Property(x => x.ModifiedBy).HasMaxLength(200);
        // Each number of the day's limit is taken once, so concurrent raises cannot exceed it; one posting holds one slot.
        b.HasIndex(x => new { x.SwitchName, x.Day, x.Slot }).IsUnique();
        b.HasIndex(x => new { x.SwitchName, x.Day, x.SourceKey }).IsUnique();
    }
}
