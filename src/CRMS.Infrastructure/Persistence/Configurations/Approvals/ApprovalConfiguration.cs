using CRMS.Domain.Aggregates.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Approvals;

public class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> builder)
    {
        builder.ToTable("ApprovalRequests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ActionType).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(50);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.BorrowerId).HasMaxLength(100);
        builder.Property(x => x.BorrowerName).HasMaxLength(300);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.SourceTransactionId).HasMaxLength(200);
        builder.Property(x => x.OriginalTransactionReference).HasMaxLength(200);
        builder.Property(x => x.SubjectReference).HasMaxLength(200);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.CurrentStage).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.RequiredStagesCsv).IsRequired().HasMaxLength(200);
        builder.Property(x => x.EscalationThreshold).HasPrecision(18, 2);
        builder.Property(x => x.ExecutionClaimKey).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);

        // Two decisions on the same state both read revision N; only the first save lands (MC-018, MC-030).
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => x.Reference).IsUnique();
        // The same originating request raised twice gives one row (MC-019).
        builder.HasIndex(x => x.IdempotencyKey).IsUnique();
        // One approval executes once.
        builder.HasIndex(x => x.ExecutionClaimKey).IsUnique();
        builder.HasIndex(x => new { x.Status, x.CurrentStage });
        builder.HasIndex(x => x.RequestedByUserId);
        builder.HasIndex(x => x.FacilityId);

        // Nothing appended to a request is ever deleted with it.
        builder.HasMany(x => x.Versions).WithOne().HasForeignKey(v => v.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Decisions).WithOne().HasForeignKey(d => d.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Evidence).WithOne().HasForeignKey(e => e.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Events).WithOne().HasForeignKey(e => e.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Decisions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Evidence).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Events).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.RequiredStages);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.IsAwaitingDecision);
        builder.Ignore(x => x.CanChange);
    }
}

public class ApprovalRequestVersionConfiguration : IEntityTypeConfiguration<ApprovalRequestVersion>
{
    public void Configure(EntityTypeBuilder<ApprovalRequestVersion> builder)
    {
        builder.ToTable("ApprovalRequestVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.BorrowerId).HasMaxLength(100);
        builder.Property(x => x.RequiredStagesCsv).IsRequired().HasMaxLength(200);
        builder.Property(x => x.EscalationThreshold).HasPrecision(18, 2);
        builder.Property(x => x.EvidenceFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.EvidenceIdsCsv).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.FirstAffectedStage).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.CreatedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        // A version number is sealed once.
        builder.HasIndex(x => new { x.ApprovalRequestId, x.Version }).IsUnique();
        builder.Ignore(x => x.RequiredStages);
    }
}

public class ApprovalDecisionConfiguration : IEntityTypeConfiguration<ApprovalDecision>
{
    public void Configure(EntityTypeBuilder<ApprovalDecision> builder)
    {
        builder.ToTable("ApprovalDecisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Stage).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.DeciderName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RoleUsed).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Comment).HasMaxLength(2000);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.EvidenceFingerprint).IsRequired().HasMaxLength(64);
        builder.Property(x => x.EvidenceHashes).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        // One decision per stage per version: two checkers racing on the same stage cannot both be
        // written even if the request row's revision check were bypassed (MC-030).
        builder.HasIndex(x => new { x.ApprovalRequestId, x.RequestVersion, x.Stage }).IsUnique();
        builder.HasIndex(x => x.DeciderUserId);
        builder.Ignore(x => x.IsPositive);
    }
}

public class ApprovalEvidenceConfiguration : IEntityTypeConfiguration<ApprovalEvidence>
{
    public void Configure(EntityTypeBuilder<ApprovalEvidence> builder)
    {
        builder.ToTable("ApprovalEvidence");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EvidenceType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.FileName).IsRequired().HasMaxLength(300);
        builder.Property(x => x.ContentType).IsRequired().HasMaxLength(150);
        builder.Property(x => x.StoragePath).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.Sha256).IsRequired().HasMaxLength(64);
        builder.Property(x => x.UploadedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        builder.HasIndex(x => x.ApprovalRequestId);
        // A file is replaced at most once.
        builder.HasIndex(x => x.SupersedesEvidenceId).IsUnique();
    }
}

public class ApprovalRequestEventConfiguration : IEntityTypeConfiguration<ApprovalRequestEvent>
{
    public void Configure(EntityTypeBuilder<ApprovalRequestEvent> builder)
    {
        builder.ToTable("ApprovalRequestEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EventType).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Stage).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.ActorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Detail).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        builder.HasIndex(x => new { x.ApprovalRequestId, x.Sequence }).IsUnique();
    }
}

public class ApprovalMatrixVersionConfiguration : IEntityTypeConfiguration<ApprovalMatrixVersion>
{
    public void Configure(EntityTypeBuilder<ApprovalMatrixVersion> builder)
    {
        builder.ToTable("ApprovalMatrixVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RulesJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.Reason).HasMaxLength(2000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(2000);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasIndex(x => x.Version).IsUnique();
        builder.HasIndex(x => x.Status);
        builder.Ignore(x => x.Rules);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ApprovalDelegationConfiguration : IEntityTypeConfiguration<ApprovalDelegation>
{
    public void Configure(EntityTypeBuilder<ApprovalDelegation> builder)
    {
        builder.ToTable("ApprovalDelegations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DelegatorName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.DelegateName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Role).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ProgrammeScope).HasMaxLength(500);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(2000);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ApprovedByName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(2000);
        builder.Property(x => x.RevokedByName).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.ModifiedBy).HasMaxLength(200);
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasIndex(x => new { x.DelegateUserId, x.Status });
        builder.Ignore(x => x.DomainEvents);
    }
}
