using CRMS.Domain.Aggregates.CreditBureau;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.CreditBureau;

public class BureauReportConfiguration : IEntityTypeConfiguration<BureauReport>
{
    public void Configure(EntityTypeBuilder<BureauReport> builder)
    {
        builder.ToTable("BureauReports");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Provider)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.SubjectType)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.HasIndex(x => x.Status);

        builder.Property(x => x.BVN)
            .HasMaxLength(11);

        builder.HasIndex(x => x.BVN);

        builder.Property(x => x.RegistryId)
            .HasMaxLength(50);

        builder.Property(x => x.TaxId)
            .HasMaxLength(50);

        builder.Property(x => x.SubjectName)
            .HasMaxLength(200)
            .IsRequired();

        // Widened from 10 on 2026-12-02: a bureau's rating ("MEDIUM RISK") and the UNAVAILABLE marker
        // are longer than 10.
        builder.Property(x => x.ScoreGrade)
            .HasMaxLength(50);

        // The consolidated SmartComply call (one call, every bureau)
        builder.Property(x => x.Product)
            .HasConversion<string>()
            .HasMaxLength(30);
        builder.Property(x => x.SmartComplyReportId).HasMaxLength(100);
        builder.HasIndex(x => x.SmartComplyReportId);
        builder.Property(x => x.ReportStatus).HasMaxLength(20);
        builder.Property(x => x.Warnings).HasMaxLength(2000);
        builder.Property(x => x.ErrorCode).HasMaxLength(60);
        builder.Property(x => x.CalledFromHost).HasMaxLength(100);
        builder.Property(x => x.RequestId).HasMaxLength(100);
        builder.Ignore(x => x.BureauEnquiryDate);

        builder.Property(x => x.RawResponseJson)
            .HasColumnType("LONGTEXT");

        builder.Property(x => x.PdfReportBase64)
            .HasColumnType("LONGTEXT");

        builder.Property(x => x.TotalOutstandingBalance)
            .HasPrecision(18, 2);

        builder.Property(x => x.TotalCreditLimit)
            .HasPrecision(18, 2);

        builder.Property(x => x.RequestReference)
            .HasMaxLength(50);

        builder.HasIndex(x => x.RequestReference);

        builder.Property(x => x.ErrorMessage)
            .HasMaxLength(BureauReport.MaxErrorMessageLength);

        // Fraud check fields (SmartComply integration)
        builder.Property(x => x.FraudRecommendation)
            .HasMaxLength(1000);

        builder.Property(x => x.FraudCheckRawJson)
            .HasColumnType("LONGTEXT");

        // TotalOverdue needs precision like other monetary fields
        builder.Property(x => x.TotalOverdue)
            .HasPrecision(18, 2);

        builder.Property(x => x.PartyType)
            .HasMaxLength(50);

        builder.HasIndex(x => x.PartyId);
        builder.HasIndex(x => x.LoanApplicationId);
        builder.HasIndex(x => x.NampApplicationId);
        builder.HasIndex(x => x.RhshfCreditProfileId);
        builder.HasIndex(x => x.RequestedByUserId);

        builder.HasMany(x => x.Accounts)
            .WithOne()
            .HasForeignKey(x => x.BureauReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.ScoreFactors)
            .WithOne()
            .HasForeignKey(x => x.BureauReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Sections)
            .WithOne()
            .HasForeignKey(x => x.BureauReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.IsScoreMissing);
        builder.Ignore(x => x.HasNoBureauScore);
    }
}

public class BureauReportSectionConfiguration : IEntityTypeConfiguration<BureauReportSection>
{
    public void Configure(EntityTypeBuilder<BureauReportSection> builder)
    {
        builder.ToTable("BureauReportSections");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.BureauReportId);

        builder.Property(x => x.Bureau).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.BureauName).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Detail).HasMaxLength(20);
        builder.Property(x => x.Currency).HasMaxLength(3);
        builder.Property(x => x.Rating).HasMaxLength(20);
        builder.Property(x => x.ScoreModel).HasMaxLength(50);
        builder.Property(x => x.ScoreRating).HasMaxLength(50);
        builder.Property(x => x.ScoreReasons).HasMaxLength(1000);
        builder.Property(x => x.HighestDelinquencyRating).HasMaxLength(20);
        builder.Property(x => x.RawJson).HasColumnType("LONGTEXT").IsRequired();

        foreach (var money in new[] { nameof(BureauReportSection.Borrowed), nameof(BureauReportSection.Outstanding),
                     nameof(BureauReportSection.Overdue), nameof(BureauReportSection.HighestLoan), nameof(BureauReportSection.MonthlyInstalment),
                     nameof(BureauReportSection.JudgementAmount), nameof(BureauReportSection.DishonouredAmount) })
            builder.Property<decimal?>(money).HasPrecision(18, 2);

        builder.Ignore(x => x.Answered);
    }
}

public class BureauAccountConfiguration : IEntityTypeConfiguration<BureauAccount>
{
    public void Configure(EntityTypeBuilder<BureauAccount> builder)
    {
        builder.ToTable("BureauAccounts");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.AccountNumber)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(x => x.CreditorName)
            .HasMaxLength(200);

        builder.Property(x => x.AccountType)
            .HasMaxLength(50);

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(x => x.DelinquencyLevel)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(x => x.CreditLimit)
            .HasPrecision(18, 2);

        builder.Property(x => x.Balance)
            .HasPrecision(18, 2);

        builder.Property(x => x.MinimumPayment)
            .HasPrecision(18, 2);

        builder.Property(x => x.LastPaymentAmount)
            .HasPrecision(18, 2);

        builder.Property(x => x.PaymentProfile)
            .HasMaxLength(100);

        builder.Property(x => x.LegalStatus)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(x => x.Currency)
            .HasMaxLength(3);

        // Rows from a consolidated SmartComply call remember the bureau section they came from.
        builder.Property(x => x.Bureau)
            .HasConversion<string>()
            .HasMaxLength(30);
        builder.HasIndex(x => x.BureauReportSectionId);
    }
}

public class BureauScoreFactorConfiguration : IEntityTypeConfiguration<BureauScoreFactor>
{
    public void Configure(EntityTypeBuilder<BureauScoreFactor> builder)
    {
        builder.ToTable("BureauScoreFactors");

        builder.HasKey(x => x.Id);

        // Widened from 20 on 2026-12-02: SmartComply factor names such as
        // "length_of_credit_history" are longer.
        builder.Property(x => x.FactorCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(x => x.FactorDescription)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(x => x.Impact)
            .HasMaxLength(50)
            .IsRequired();
    }
}
