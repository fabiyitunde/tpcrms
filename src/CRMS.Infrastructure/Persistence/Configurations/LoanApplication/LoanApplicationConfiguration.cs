using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using LA = CRMS.Domain.Aggregates.LoanApplication;

namespace CRMS.Infrastructure.Persistence.Configurations.LoanApplication;

public class LoanApplicationConfiguration : IEntityTypeConfiguration<LA.LoanApplication>
{
    public void Configure(EntityTypeBuilder<LA.LoanApplication> builder)
    {
        builder.ToTable("LoanApplications");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.ApplicationNumber)
            .HasMaxLength(50)
            .IsRequired();

        builder.HasIndex(x => x.ApplicationNumber)
            .IsUnique();

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.HasIndex(x => x.Status);

        builder.Property(x => x.ProductCode)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.AccountNumber)
            .HasMaxLength(20)
            .IsRequired();

        builder.HasIndex(x => x.AccountNumber);

        builder.Property(x => x.CustomerId)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(x => x.CustomerName)
            .HasMaxLength(200)
            .IsRequired();

        builder.OwnsOne(x => x.RequestedAmount, money =>
        {
            money.Property(m => m.Amount)
                .HasColumnName("RequestedAmount")
                .HasPrecision(18, 2)
                .IsRequired();

            money.Property(m => m.Currency)
                .HasColumnName("RequestedCurrency")
                .HasMaxLength(3)
                .IsRequired();
        });

        builder.Property(x => x.InterestRatePerAnnum)
            .HasPrecision(5, 2);

        builder.Property(x => x.InterestRateType)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(x => x.Purpose)
            .HasMaxLength(500);

        builder.Property(x => x.RegistrationNumber)
            .HasMaxLength(50);

        builder.Property(x => x.IncorporationDate)
            .IsRequired(false);

        builder.Property(x => x.IndustrySector)
            .HasMaxLength(100)
            .IsRequired(false);

        // CAC company profile (same shape as NampApplication)
        builder.Property(x => x.CacStatus).HasMaxLength(100);
        builder.Property(x => x.CacEntityType).HasMaxLength(100);
        builder.Property(x => x.CacRegistrationDate).HasMaxLength(50);
        builder.Property(x => x.CacNatureOfBusiness).HasMaxLength(500);
        builder.Property(x => x.CacShareCapital).HasColumnType("decimal(18,2)");
        builder.Property(x => x.CacCompanyId);
        builder.Property(x => x.CacAddress).HasMaxLength(500);
        builder.Property(x => x.CacCity).HasMaxLength(100);
        builder.Property(x => x.CacState).HasMaxLength(100);
        builder.Property(x => x.CacRawJson).HasColumnType("longtext");

        builder.OwnsOne(x => x.ApprovedAmount, money =>
        {
            money.Property(m => m.Amount)
                .HasColumnName("ApprovedAmount")
                .HasPrecision(18, 2);

            money.Property(m => m.Currency)
                .HasColumnName("ApprovedCurrency")
                .HasMaxLength(3);
        });

        builder.Navigation(x => x.ApprovedAmount).IsRequired(false);

        builder.Property(x => x.ApprovedInterestRate)
            .HasPrecision(5, 2);

        builder.Property(x => x.CoreBankingLoanId)
            .HasMaxLength(50);

        builder.Property(x => x.FineractLoanId)
            .IsRequired(false);

        builder.Property(x => x.DisbursementMemoStoragePath)
            .HasMaxLength(500)
            .IsRequired(false);

        builder.HasIndex(x => x.InitiatedByUserId);
        builder.HasIndex(x => x.BranchId);

        builder.HasMany(x => x.Documents)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Parties)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Comments)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.StatusHistory)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.ChecklistItems)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        // Offer lifecycle audit fields
        builder.Property(x => x.OfferIssuedAt).IsRequired(false);
        builder.Property(x => x.OfferIssuedByUserId).IsRequired(false);
        builder.Property(x => x.OfferAcceptedAt).IsRequired(false);
        builder.Property(x => x.OfferAcceptedByUserId).IsRequired(false);
        builder.Property(x => x.CustomerSignedAt).IsRequired(false);
        builder.Property(x => x.AcceptanceMethod)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired(false);
        builder.Property(x => x.KfsAcknowledged)
            .HasDefaultValue(false)
            .IsRequired();

        // Concurrency token disabled for MySQL compatibility
        // RowVersion stored as BLOB, must have default value to avoid DBNull issues
        // ValueGeneratedNever() prevents EF from treating this as a DB-generated value,
        // which would cause Pomelo to issue a post-INSERT SELECT that returns 0 rows on GUID-PK entities.
        builder.Property(x => x.RowVersion)
            .HasColumnType("BLOB")
            .HasDefaultValue(new byte[] { 0 })
            .IsRequired(false)
            .ValueGeneratedNever();

        builder.HasMany(x => x.OverrideRecords)
            .WithOne()
            .HasForeignKey(x => x.LoanApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        // Parallel credit + legal review fields (streamlined corporate flow)
        builder.Property(x => x.LegalReviewCompletedAt).IsRequired(false);
        builder.Property(x => x.LegalReviewNote).HasMaxLength(1000).IsRequired(false);
        builder.Property(x => x.CreditReviewNote).HasMaxLength(1000).IsRequired(false);

        // Credit Appraisal fields
        builder.Property(x => x.CreditAppraisalDscr).HasPrecision(10, 4).IsRequired(false);
        builder.Property(x => x.CreditAppraisalLeverage).HasPrecision(10, 4).IsRequired(false);
        builder.Property(x => x.CreditAppraisalCurrentRatio).HasPrecision(10, 4).IsRequired(false);
        builder.Property(x => x.CreditAppraisalLtv).HasPrecision(10, 4).IsRequired(false);
        builder.Property(x => x.CreditAppraisalCapacityRating).HasMaxLength(30).IsRequired(false);
        builder.Property(x => x.CreditAppraisalRecommendation).HasMaxLength(30).IsRequired(false);
        builder.Property(x => x.CreditAppraisalNotes).HasMaxLength(2000).IsRequired(false);
        builder.Property(x => x.CreditAppraisalMemoPath).HasMaxLength(500).IsRequired(false);
        builder.Property(x => x.CreditAppraisalMemoFileName).HasMaxLength(255).IsRequired(false);
        builder.Property(x => x.CreditAppraisalSavedAt).IsRequired(false);
        builder.Property(x => x.CreditAppraisalSavedByUserId).IsRequired(false);

        builder.Ignore(x => x.DomainEvents);
    }
}

public class ApprovalOverrideRecordConfiguration : IEntityTypeConfiguration<LA.ApprovalOverrideRecord>
{
    public void Configure(EntityTypeBuilder<LA.ApprovalOverrideRecord> builder)
    {
        builder.ToTable("ApprovalOverrideRecords");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Stage)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(x => x.ActorName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.NoteText)
            .HasMaxLength(2000)
            .IsRequired();

        builder.Property(x => x.ResolvedByName)
            .HasMaxLength(200);

        builder.HasIndex(x => x.LoanApplicationId);
    }
}

public class LoanApplicationDocumentConfiguration : IEntityTypeConfiguration<LA.LoanApplicationDocument>
{
    public void Configure(EntityTypeBuilder<LA.LoanApplicationDocument> builder)
    {
        builder.ToTable("LoanApplicationDocuments");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Category)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.FileName)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.FilePath)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.ContentType)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.Description)
            .HasMaxLength(500);

        builder.Property(x => x.RejectionReason)
            .HasMaxLength(500);
    }
}

public class LoanApplicationPartyConfiguration : IEntityTypeConfiguration<LA.LoanApplicationParty>
{
    public void Configure(EntityTypeBuilder<LA.LoanApplicationParty> builder)
    {
        builder.ToTable("LoanApplicationParties");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.PartyType)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.FullName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.BVN)
            .HasMaxLength(11);
        // The party-exposure lookup (CRMSQA#4) finds directors and signatories by BVN.
        builder.HasIndex(x => x.BVN);

        builder.Property(x => x.Email)
            .HasMaxLength(200);

        builder.Property(x => x.PhoneNumber)
            .HasMaxLength(20);

        builder.Property(x => x.Designation)
            .HasMaxLength(100);

        builder.Property(x => x.ShareholdingPercent)
            .HasPrecision(5, 2);

        builder.Property(x => x.Address)
            .HasMaxLength(500);
    }
}

public class LoanApplicationCommentConfiguration : IEntityTypeConfiguration<LA.LoanApplicationComment>
{
    public void Configure(EntityTypeBuilder<LA.LoanApplicationComment> builder)
    {
        builder.ToTable("LoanApplicationComments");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Content)
            .HasMaxLength(2000)
            .IsRequired();

        builder.Property(x => x.Category)
            .HasMaxLength(50);
    }
}

public class LoanApplicationStatusHistoryConfiguration : IEntityTypeConfiguration<LA.LoanApplicationStatusHistory>
{
    public void Configure(EntityTypeBuilder<LA.LoanApplicationStatusHistory> builder)
    {
        builder.ToTable("LoanApplicationStatusHistory");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Comment)
            .HasMaxLength(500);

        builder.HasIndex(x => new { x.LoanApplicationId, x.ChangedAt });
    }
}
