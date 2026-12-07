using CRMS.Domain.Aggregates.Cash;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Servicing;

// Cash repayment and bank reconciliation (CRMS-LR-010). Enums by name; money decimal(18,2); contractual dates DateOnly;
// audit times UTC. The database holds the duplicate guards: one live row per collection account, one import per file
// fingerprint, one statement line per bank identity (bank, account, line reference, value date, amount), one notice
// per portal id; and concurrency tokens on everything two people or two workers can touch at once.

public class CashCollectionAccountConfiguration : IEntityTypeConfiguration<CashCollectionAccount>
{
    public void Configure(EntityTypeBuilder<CashCollectionAccount> b)
    {
        b.ToTable("CashCollectionAccounts");
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.BankCode).IsRequired().HasMaxLength(20);
        b.Property(x => x.AccountNumber).IsRequired().HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.AccountName).IsRequired().HasMaxLength(200);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.Programme).HasMaxLength(60);
        b.Property(x => x.ParentAccountNumber).HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.FacilityReference).HasMaxLength(80);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LiveKey).HasMaxLength(60);
        b.Property(x => x.Description).IsRequired().HasMaxLength(500);
        b.Property(x => x.RequestedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.DecidedByName).HasMaxLength(200);
        b.Property(x => x.DecisionNote).HasMaxLength(500);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        // NULL for rejected and retired rows; MySQL allows many NULLs in a unique index.
        b.HasIndex(x => x.LiveKey).IsUnique();
        b.HasIndex(x => new { x.Kind, x.AccountNumber, x.Status });
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashStatementImportConfiguration : IEntityTypeConfiguration<CashStatementImport>
{
    public void Configure(EntityTypeBuilder<CashStatementImport> b)
    {
        b.ToTable("CashStatementImports");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        b.Property(x => x.BankCode).IsRequired().HasMaxLength(20);
        b.Property(x => x.AccountNumber).IsRequired().HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.Format).IsRequired().HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.FileName).IsRequired().HasMaxLength(255);
        b.Property(x => x.FileSha256).IsRequired().HasMaxLength(64);
        b.Property(x => x.StoragePath).HasMaxLength(500);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.StatementNumber).HasMaxLength(40);
        b.Property(x => x.OpeningBalance).HasPrecision(18, 2);
        b.Property(x => x.ClosingBalance).HasPrecision(18, 2);
        b.Property(x => x.CreditsTotal).HasPrecision(18, 2);
        b.Property(x => x.DebitsTotal).HasPrecision(18, 2);
        b.Property(x => x.ImportedByName).IsRequired().HasMaxLength(200);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => x.FileSha256).IsUnique();
        b.HasIndex(x => new { x.CollectionAccountId, x.ImportedAt });
        b.HasOne<CashCollectionAccount>().WithMany().HasForeignKey(x => x.CollectionAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashStatementLineConfiguration : IEntityTypeConfiguration<CashStatementLine>
{
    public void Configure(EntityTypeBuilder<CashStatementLine> b)
    {
        b.ToTable("CashStatementLines");
        b.HasKey(x => x.Id);
        b.Property(x => x.BankCode).IsRequired().HasMaxLength(20);
        b.Property(x => x.AccountNumber).IsRequired().HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.LineReference).IsRequired().HasMaxLength(64);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Direction).IsRequired().HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.PayerAccountNumber).HasMaxLength(34);
        b.Property(x => x.PayerName).HasMaxLength(200);
        b.Property(x => x.PayerBankCode).HasMaxLength(20);
        b.Property(x => x.VirtualAccountNumber).HasMaxLength(34);
        b.Property(x => x.PaymentReference).HasMaxLength(100);
        b.Property(x => x.Narration).HasMaxLength(500);
        b.Property(x => x.ReturnOfReference).HasMaxLength(64);
        b.Property(x => x.Channel).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.StatusBeforeReturn).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.FacilityReference).HasMaxLength(80);
        b.Property(x => x.MatchMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.MatchDetail).HasMaxLength(300);
        b.Property(x => x.MatchedByName).HasMaxLength(200);
        b.Property(x => x.AppliedAmount).HasPrecision(18, 2);
        b.Property(x => x.UnappliedAmount).HasPrecision(18, 2);
        b.Property(x => x.ApprovalReference).HasMaxLength(40);
        b.Property(x => x.PostingReference).HasMaxLength(64);
        b.Property(x => x.ReconciliationState).IsRequired().HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.ReconciliationDetail).HasMaxLength(1000);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Ignore(x => x.IdentityKey);
        b.Ignore(x => x.IsCredit);
        b.Ignore(x => x.PayerAccountMasked);
        b.Ignore(x => x.AllocationAddsUp);
        b.Ignore(x => x.IsMatchedAndUnreserved);

        // CS-IDEM, CT-07: the same bank line, read from any file, is one row.
        b.HasIndex(x => new { x.BankCode, x.AccountNumber, x.LineReference, x.ValueDate, x.Amount }).IsUnique();
        // One receipt per posting instruction and per approval (MySQL allows many NULLs).
        b.HasIndex(x => x.PostingInstructionId).IsUnique();
        b.HasIndex(x => x.ApprovalRequestId).IsUnique();
        // One bank credit backs one repayment reservation (CRMS-LR-010 with LR-011), whichever path reserved it.
        b.HasIndex(x => x.ReservationId).IsUnique();
        b.HasIndex(x => new { x.Status, x.ReceivedAt });
        b.HasIndex(x => new { x.FacilityId, x.Status });
        b.HasIndex(x => x.ImportId);
        b.HasOne<CashStatementImport>().WithMany().HasForeignKey(x => x.ImportId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashSuspenseItemConfiguration : IEntityTypeConfiguration<CashSuspenseItem>
{
    public void Configure(EntityTypeBuilder<CashSuspenseItem> b)
    {
        b.ToTable("CashSuspenseItems");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reference).IsRequired().HasMaxLength(40);
        b.Property(x => x.BankCode).IsRequired().HasMaxLength(20);
        b.Property(x => x.CollectionAccountNumber).IsRequired().HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.BankReference).IsRequired().HasMaxLength(64);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.Reason).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ReasonDetail).IsRequired().HasMaxLength(500);
        b.Property(x => x.Owner).IsRequired().HasMaxLength(100);
        b.Property(x => x.FacilityReference).HasMaxLength(80);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.AllocatedAmount).HasPrecision(18, 2);
        b.Property(x => x.ReleasedAmount).HasPrecision(18, 2);
        b.Property(x => x.PendingAmount).HasPrecision(18, 2);
        b.Property(x => x.PendingApprovalReference).HasMaxLength(40);
        b.Property(x => x.PendingFacilityReference).HasMaxLength(80);
        b.Property(x => x.PendingSourceId).HasMaxLength(120);
        b.Property(x => x.ReleaseRequestedBy).HasMaxLength(200);
        b.Property(x => x.ReleaseNote).HasMaxLength(1000);
        b.Property(x => x.ResolutionReference).HasMaxLength(100);
        b.Property(x => x.ResolutionDecision).HasMaxLength(1000);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Ignore(x => x.Remaining);
        b.Ignore(x => x.NeedsIdentification);
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => x.PendingApprovalRequestId).IsUnique();
        b.HasIndex(x => new { x.Status, x.ReceivedAt });
        b.HasIndex(x => x.LineId);
        b.HasMany(x => x.Actions).WithOne().HasForeignKey(a => a.SuspenseItemId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Actions).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_actions");
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashSuspenseActionConfiguration : IEntityTypeConfiguration<CashSuspenseAction>
{
    public void Configure(EntityTypeBuilder<CashSuspenseAction> b)
    {
        b.ToTable("CashSuspenseActions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).IsRequired().HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        b.Property(x => x.Note).HasMaxLength(1000);
        b.HasIndex(x => new { x.SuspenseItemId, x.Sequence }).IsUnique();
    }
}

public class CashPaymentNoticeConfiguration : IEntityTypeConfiguration<CashPaymentNotice>
{
    public void Configure(EntityTypeBuilder<CashPaymentNotice> b)
    {
        b.ToTable("CashPaymentNotices");
        b.HasKey(x => x.Id);
        b.Property(x => x.PortalNoticeId).IsRequired().HasMaxLength(64);
        b.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.CaseReference).IsRequired().HasMaxLength(80);
        b.Property(x => x.FacId).IsRequired().HasMaxLength(100);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        b.Property(x => x.BankReference).HasMaxLength(64);
        b.Property(x => x.PayerAccountNumber).HasMaxLength(34);
        b.Property(x => x.Channel).HasMaxLength(40);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        // Idempotent on the portal's own id.
        b.HasIndex(x => x.PortalNoticeId).IsUnique();
        b.HasIndex(x => new { x.FacilityId, x.Status });
        b.HasIndex(x => x.BankReference);
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashAuditEntryConfiguration : IEntityTypeConfiguration<CashAuditEntry>
{
    public void Configure(EntityTypeBuilder<CashAuditEntry> b)
    {
        b.ToTable("CashAuditEntries");
        b.HasKey(x => x.Id);
        b.Property(x => x.EntityType).IsRequired().HasMaxLength(40);
        b.Property(x => x.Action).IsRequired().HasMaxLength(60);
        b.Property(x => x.OldValue).HasMaxLength(1000);
        b.Property(x => x.NewValue).HasMaxLength(1000);
        b.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(64);
        b.HasIndex(x => new { x.EntityId, x.At });
        b.Ignore(x => x.DomainEvents);
    }
}

public class CashReconciliationRunConfiguration : IEntityTypeConfiguration<CashReconciliationRun>
{
    public void Configure(EntityTypeBuilder<CashReconciliationRun> b)
    {
        b.ToTable("CashReconciliationRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.AccountNumber).HasMaxLength(CashCollectionAccount.MaxAccountLength);
        b.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.TotalBankCredits).HasPrecision(18, 2);
        b.Property(x => x.TotalLoanPostings).HasPrecision(18, 2);
        b.Property(x => x.TotalUnapplied).HasPrecision(18, 2);
        b.Property(x => x.Difference).HasPrecision(18, 2);
        b.Property(x => x.StartedBy).IsRequired().HasMaxLength(200);
        b.Property(x => x.Error).HasMaxLength(2000);
        b.HasIndex(x => x.StartedAt);
        b.Ignore(x => x.DomainEvents);
    }
}
