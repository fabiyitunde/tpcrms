using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// The posting orchestrator (CRMS-LR-013). Enums by name; money decimal(18,2); the database holds the duplicate
// guards core banking does not give: one instruction per key, per source transaction and per approval, and one
// reversal per core banking transaction.

public class FinancialPostingInstructionConfiguration : IEntityTypeConfiguration<FinancialPostingInstruction>
{
    public void Configure(EntityTypeBuilder<FinancialPostingInstruction> builder)
    {
        builder.ToTable("FinancialPostingInstructions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.TransactionType).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Component).HasConversion<string>().HasMaxLength(10);
        builder.Property(x => x.GroupReference).HasMaxLength(120);
        builder.Property(x => x.SourceSystem).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.SourceTransactionId).IsRequired().HasMaxLength(120);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.BorrowerId).HasMaxLength(100);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Narrative).HasMaxLength(500);
        builder.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(FinancialPostingInstruction.MaxKeyLength);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ApprovalStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.GlStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ReconciliationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ExternalTransactionReference).HasMaxLength(40);
        builder.Property(x => x.GlJournalReference).HasMaxLength(40);
        builder.Property(x => x.StatusReason).HasMaxLength(2000);
        builder.Property(x => x.CreatedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => x.IdempotencyKey).IsUnique();
        builder.HasIndex(x => new { x.SourceSystem, x.SourceTransactionId, x.TransactionType }).IsUnique();
        // MySQL lets many rows hold NULL in a unique index: the consumed postings carry no approval.
        builder.HasIndex(x => x.ApprovalRequestId).IsUnique();
        builder.HasIndex(x => new { x.FacilityId, x.Status });
        builder.HasIndex(x => new { x.Status, x.ReconciliationStatus });
        builder.HasIndex(x => new { x.CbsLoanId, x.ReversesCbsTransactionId });
        // CRMS-LR-014: a partial reversal's amount left on the loan, and the one-live-reversal-per-transaction slot (unique; NULL
        // once refused or stopped, and on every other type, which MySQL allows many of).
        builder.Property(x => x.ReplacementAmount).HasPrecision(18, 2);
        builder.Property(x => x.StandingAmount).HasPrecision(18, 2);
        builder.Property(x => x.ReversalSlot).HasMaxLength(60);
        builder.HasIndex(x => x.ReversalSlot).IsUnique();
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Attempts).WithOne().HasForeignKey(a => a.InstructionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Confirmations).WithOne().HasForeignKey(c => c.InstructionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.AuditTrail).WithOne().HasForeignKey(a => a.InstructionId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.Confirmations).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(x => x.AuditTrail).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_audit");

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.Rule);
        builder.Ignore(x => x.IsAwaitingReadBack);
        builder.Ignore(x => x.IsInFlight);
        builder.Ignore(x => x.IsOutstandingClaim);
        builder.Ignore(x => x.ReplacementCbsTransactionId);
    }
}

public class FinancialPostingAttemptConfiguration : IEntityTypeConfiguration<FinancialPostingAttempt>
{
    public void Configure(EntityTypeBuilder<FinancialPostingAttempt> builder)
    {
        builder.ToTable("FinancialPostingAttempts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.RequestCorrelationId).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Operation).IsRequired().HasMaxLength(40);
        builder.Property(x => x.RequestBody).HasMaxLength(4000);
        builder.Property(x => x.IdempotencyKeySent).HasMaxLength(FinancialPostingInstruction.MaxKeyLength);
        builder.Property(x => x.ResponseBody).HasMaxLength(4000);
        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ExternalReference).HasMaxLength(40);
        builder.Property(x => x.Error).HasMaxLength(2000);
        builder.HasIndex(x => new { x.InstructionId, x.AttemptNumber }).IsUnique();
    }
}

public class FinancialPostingConfirmationConfiguration : IEntityTypeConfiguration<FinancialPostingConfirmation>
{
    public void Configure(EntityTypeBuilder<FinancialPostingConfirmation> builder)
    {
        builder.ToTable("FinancialPostingConfirmations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CbsReference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ConfirmedAmount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.ConfirmationStatus).IsRequired().HasMaxLength(20);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(60);
        builder.HasIndex(x => new { x.InstructionId, x.CbsReference, x.ConfirmationStatus }).IsUnique();
    }
}

public class FinancialPostingAuditConfiguration : IEntityTypeConfiguration<FinancialPostingAudit>
{
    public void Configure(EntityTypeBuilder<FinancialPostingAudit> builder)
    {
        builder.ToTable("FinancialPostingAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Action).IsRequired().HasMaxLength(40);
        builder.Property(x => x.OldValue).HasMaxLength(60);
        builder.Property(x => x.NewValue).HasMaxLength(60);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Note).HasMaxLength(2000);
        builder.HasIndex(x => new { x.InstructionId, x.Sequence }).IsUnique();
    }
}

public class GlPostingReconciliationConfiguration : IEntityTypeConfiguration<GlPostingReconciliation>
{
    public void Configure(EntityTypeBuilder<GlPostingReconciliation> builder)
    {
        builder.ToTable("GlPostingReconciliations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(10);
        builder.Property(x => x.GlJournalReference).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ExpectedAmount).HasPrecision(18, 2);
        builder.Property(x => x.ExpectedDebit).HasPrecision(18, 2);
        builder.Property(x => x.ExpectedCredit).HasPrecision(18, 2);
        builder.Property(x => x.ActualDebit).HasPrecision(18, 2);
        builder.Property(x => x.ActualCredit).HasPrecision(18, 2);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Detail).HasMaxLength(1000);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.CbsLoanId, x.CbsTransactionId, x.Kind }).IsUnique();
        builder.HasIndex(x => x.FacilityId);
        builder.HasIndex(x => x.InstructionId);
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsMatched);
    }
}

public class PostingAccountMappingConfiguration : IEntityTypeConfiguration<PostingAccountMapping>
{
    public void Configure(EntityTypeBuilder<PostingAccountMapping> builder)
    {
        builder.ToTable("PostingAccountMappings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TransactionType).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Programme).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.CreditGlAccountIds).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.DecidedByName).HasMaxLength(200);
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.HasIndex(x => new { x.TransactionType, x.Programme, x.Version }).IsUnique();
        builder.HasIndex(x => new { x.TransactionType, x.Programme, x.Status });
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.CreditAccounts);
    }
}

public class PostingFacilityLockConfiguration : IEntityTypeConfiguration<PostingFacilityLock>
{
    public void Configure(EntityTypeBuilder<PostingFacilityLock> builder)
    {
        builder.ToTable("PostingFacilityLocks");
        builder.HasKey(x => x.FacilityId);
        builder.Property(x => x.FacilityId).ValueGeneratedNever();
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasOne<CreditFacility>().WithMany().HasForeignKey(x => x.FacilityId).OnDelete(DeleteBehavior.Restrict);
    }
}
