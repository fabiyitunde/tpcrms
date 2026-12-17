using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Rhshf;

public class RhshfCreditProfileConfiguration : IEntityTypeConfiguration<RhshfCreditProfile>
{
    public void Configure(EntityTypeBuilder<RhshfCreditProfile> builder)
    {
        builder.ToTable("RhshfCreditProfiles");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reference).IsRequired().HasMaxLength(50);
        builder.HasIndex(x => x.Reference).IsUnique();

        builder.Property(x => x.SubmissionId).IsRequired();
        builder.HasIndex(x => x.SubmissionId).IsUnique();
        // The party-exposure lookup (CRMSQA#4) finds a FAC by its BOA account.
        builder.HasIndex(x => x.BoaAccountNumber);

        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ProgrammeName).HasMaxLength(200);
        builder.Property(x => x.SessionCode).IsRequired().HasMaxLength(100);
        builder.Property(x => x.SessionName).HasMaxLength(200);
        // By name, like every other enum. Existing rows start as Unknown and the startup back-fill
        // reads them from their session code.
        builder.Property(x => x.Season).IsRequired().HasConversion<string>().HasMaxLength(20)
            .HasDefaultValue(RhshfSeason.Unknown).HasSentinel(RhshfSeason.Unknown);

        builder.Property(x => x.FacId).IsRequired();
        builder.Property(x => x.CompanyName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RcNumber).IsRequired().HasMaxLength(50);
        // Optional — the portal does not capture a TIN. See RhshfCreditProfile.Tin.
        builder.Property(x => x.Tin).HasMaxLength(50);
        builder.Property(x => x.BoaAccountNumber).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ContactEmail).HasMaxLength(200);
        builder.Property(x => x.ContactPhone).HasMaxLength(30);
        builder.Property(x => x.State).HasMaxLength(100);
        builder.Property(x => x.Lga).HasMaxLength(100);

        builder.Property(x => x.TotalEopValue).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(10);

        // Itemised financing totals as the portal sent them. Nullable: cases submitted before the
        // portal sent a breakdown have none, and the offer letter falls back to the crop-level lines.
        builder.Property(x => x.FinancingInputsTotal).HasColumnType("decimal(18,2)");
        builder.Property(x => x.FinancingPackagingExcessTotal).HasColumnType("decimal(18,2)");
        builder.Property(x => x.FinancingChargesTotal).HasColumnType("decimal(18,2)");
        builder.Property(x => x.ApprovedEopTotal).HasColumnType("decimal(18,2)");
        builder.Property(x => x.FinancedLoanAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.ExcludedFromLoan).HasColumnType("decimal(18,2)");
        builder.Property(x => x.PortalFinancedFarmerCountBasis).HasMaxLength(50);
        builder.Ignore(x => x.HasItemisedFinancing);
        builder.Ignore(x => x.UnitemisedRemainder);

        // The InsuranceCharge / WorkingCapitalCharge / TechnologyServicesFee columns from the
        // previous round are deliberately left unmapped: the portal's contract landed as a charges
        // array carrying label and rate wording too, which those three flat columns cannot hold. The
        // columns stay in the database because migrations here are additive-only, and EF simply does
        // not know about them — nothing reads or writes them.

        builder.HasMany(x => x.FinancingLines)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.FinancingCharges)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.FinancingEops)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Amendments)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(x => x.CurrentCycleAmendment);
        builder.Ignore(x => x.IsBooked);
        builder.Ignore(x => x.FinancedFarmerCount);

        builder.Property(x => x.CallbackUrl).IsRequired().HasMaxLength(500);
        builder.Property(x => x.CertifiedByAdmin).HasMaxLength(200);

        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.CurrentStage).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.DecisionOutcome).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.RecommendedLoanAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.ApprovedAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.DecidedBy).HasMaxLength(200);

        builder.Property(x => x.RawSubmissionPayload).HasColumnType("longtext");

        builder.Property(x => x.BureauCheckOutcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.BureauTotalOutstanding).HasColumnType("decimal(18,2)");
        builder.Property(x => x.BureauTotalOverdue).HasColumnType("decimal(18,2)");
        builder.Property(x => x.BureauRawJson).HasColumnType("longtext");

        builder.Property(x => x.BranchResolutionNote).HasMaxLength(500);
        builder.Property(x => x.InternalStage).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.DecisionNotes).HasColumnType("longtext");
        builder.Property(x => x.DecisionReasonCode).HasMaxLength(50);

        // CAC company profile (Phase B)
        builder.Property(x => x.CacStatus).HasMaxLength(100);
        builder.Property(x => x.CacEntityType).HasMaxLength(100);
        builder.Property(x => x.CacRegistrationDate).HasMaxLength(50);
        builder.Property(x => x.CacNatureOfBusiness).HasMaxLength(500);
        builder.Property(x => x.CacShareCapital).HasColumnType("decimal(18,2)");
        builder.Property(x => x.CacAddress).HasMaxLength(500);
        builder.Property(x => x.CacCity).HasMaxLength(100);
        builder.Property(x => x.CacState).HasMaxLength(100);
        builder.Property(x => x.CacRawJson).HasColumnType("longtext");

        builder.HasMany(x => x.EopLines)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.IssuedTokens)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.SupportingDocuments)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Appraisals)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.RiskReviews)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Ratifications)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Disbursements)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.PreDeploymentChecklist)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Directors)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.ManagementStaff)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.FarmPlans)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.StageConfirmations)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.FinancialAppraisals)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.StatusHistory)
            .WithOne()
            .HasForeignKey(x => x.RhshfCreditProfileId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class RhshfRatificationConfiguration : IEntityTypeConfiguration<RhshfRatification>
{
    public void Configure(EntityTypeBuilder<RhshfRatification> builder)
    {
        builder.ToTable("RhshfRatifications");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ApprovedAmount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Notes).HasColumnType("longtext");
    }
}

public class RhshfDisbursementConfiguration : IEntityTypeConfiguration<RhshfDisbursement>
{
    public void Configure(EntityTypeBuilder<RhshfDisbursement> builder)
    {
        builder.ToTable("RhshfDisbursements");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FineractLoanAccountNumber).HasMaxLength(50);
        builder.Property(x => x.DisbursedAmount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.SupplierAccountNumber).HasMaxLength(50);
        builder.Property(x => x.SupplierName).HasMaxLength(200);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.FailureReason).HasColumnType("longtext");
        // Additive and nullable: rows booked before CRMSQA#9 have no core banking date.
        builder.Property(x => x.CoreBankingDisbursedOn).HasColumnType("date");

        // One booked loan per case per review cycle, held by the database (CRMSQA#7). Two officers
        // pressing Book together each get the same loan back from core banking, which refuses a second
        // loan on the same reference, and without this each would record it and the portal would hear
        // of it twice. Failed attempts are kept as history and may repeat, so the key is the cycle of
        // a booked row only: null on every other row, and MySQL lets any number of nulls share a
        // unique index. Computed by the database, so rows booked before this existed are covered too.
        builder.Property<int?>(BookedCycleNumberColumn)
            .HasComputedColumnSql("CASE WHEN `Status` = 'Booked' THEN `CycleNumber` END", stored: true);
        builder.HasIndex(nameof(RhshfDisbursement.RhshfCreditProfileId), BookedCycleNumberColumn)
            .IsUnique()
            .HasDatabaseName("IX_RhshfDisbursements_Profile_BookedCycle");
        // The composite index above also covers the foreign key, so EF would otherwise drop the FK's own
        // index. Migrations stay additive: keep it.
        builder.HasIndex(x => x.RhshfCreditProfileId)
            .HasDatabaseName("IX_RhshfDisbursements_RhshfCreditProfileId");
    }

    public const string BookedCycleNumberColumn = "BookedCycleNumber";
}

public class RhshfAppraisalConfiguration : IEntityTypeConfiguration<RhshfAppraisal>
{
    public void Configure(EntityTypeBuilder<RhshfAppraisal> builder)
    {
        builder.ToTable("RhshfAppraisals");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Notes).HasColumnType("longtext");
    }
}

public class RhshfRiskReviewConfiguration : IEntityTypeConfiguration<RhshfRiskReview>
{
    public void Configure(EntityTypeBuilder<RhshfRiskReview> builder)
    {
        builder.ToTable("RhshfRiskReviews");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Outcome).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Notes).HasColumnType("longtext");
    }
}

public class RhshfSupportingDocumentConfiguration : IEntityTypeConfiguration<RhshfSupportingDocument>
{
    public void Configure(EntityTypeBuilder<RhshfSupportingDocument> builder)
    {
        builder.ToTable("RhshfSupportingDocuments");
        builder.HasKey(x => x.Id);

        // Stored by name, like every other enum in this schema — an int here would make the
        // column meaningless the moment a category is inserted into the middle of the enum.
        builder.Property(x => x.Category).IsRequired().HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.FileName).IsRequired().HasMaxLength(255);
        builder.Property(x => x.ContentType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.StoragePath).IsRequired().HasMaxLength(500);


        // Carried-over provenance — null on an ordinary upload. No FK to the source document: the
        // source case must stay deletable without taking this copy's history with it, and the
        // reference is kept alongside the id precisely so the trail survives.
        builder.Property(x => x.ReusedFromReference).HasMaxLength(50);
        builder.Ignore(x => x.IsReused);

        // Per-person documents. No FK: removing a person removes their documents in the aggregate,
        // and the column must not stop a director row from being replaced on a CAC refresh.
        builder.HasIndex(x => x.DirectorId);
        builder.HasIndex(x => x.ManagementStaffId);
        builder.Ignore(x => x.IsPersonal);

        // Audited accounts: the financial years the file covers.
        builder.Property(x => x.CoversYears).HasMaxLength(100);
        builder.Ignore(x => x.Years);
        builder.Ignore(x => x.HasYears);
        builder.Ignore(x => x.YearsText);

        // Existing rows are given 'Pending' by the migration, so documents uploaded before verification
        // existed are checked like any new one.
        builder.Property(x => x.VerificationStatus).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.RejectionReason).HasMaxLength(1000);
    }
}

public class RhshfIssuedTokenConfiguration : IEntityTypeConfiguration<RhshfIssuedToken>
{
    public void Configure(EntityTypeBuilder<RhshfIssuedToken> builder)
    {
        builder.ToTable("RhshfIssuedTokens");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Jti).IsRequired().HasMaxLength(64);
        builder.HasIndex(x => x.Jti).IsUnique();
    }
}

public class RhshfEopLineConfiguration : IEntityTypeConfiguration<RhshfEopLine>
{
    public void Configure(EntityTypeBuilder<RhshfEopLine> builder)
    {
        builder.ToTable("RhshfEopLines");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Commodity).IsRequired().HasMaxLength(100);
        builder.Property(x => x.QuantityKg).HasColumnType("decimal(18,3)");
        builder.Property(x => x.UnitPricePerKg).HasColumnType("decimal(18,2)");
        builder.Property(x => x.LineValue).HasColumnType("decimal(18,2)");

        // Sent per line by the portal as of the merged offer letter; null on everything submitted
        // before that, which is why all three are nullable rather than defaulted.
        builder.Property(x => x.Supplier).HasMaxLength(200);
        builder.Property(x => x.Product).HasMaxLength(200);
        builder.Property(x => x.UnitOfMeasurement).HasMaxLength(30);
        builder.Ignore(x => x.QuantityDisplay);
        builder.Ignore(x => x.ItemDescription);
    }
}

public class RhshfFinancingLineConfiguration : IEntityTypeConfiguration<RhshfFinancingLine>
{
    public void Configure(EntityTypeBuilder<RhshfFinancingLine> builder)
    {
        builder.ToTable("RhshfFinancingLines");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Crop).HasMaxLength(100);
        builder.Property(x => x.Item).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Category).HasMaxLength(100);
        builder.Property(x => x.SpecificInput).HasMaxLength(200);
        builder.Property(x => x.Supplier).HasMaxLength(200);
        builder.Property(x => x.Unit).HasMaxLength(50);
        builder.Property(x => x.Basis).HasMaxLength(20);

        // 3 dp on quantity, 2 on money — the portal states amounts to the kobo and they are stored
        // exactly as sent, never recomputed from quantity and price.
        builder.Property(x => x.QuantityPerFarmer).HasColumnType("decimal(18,3)");
        builder.Property(x => x.UnitPrice).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.PackagingExcess).IsRequired().HasColumnType("decimal(18,2)");

        // Pack, price-version and provider detail (CRMSQA#3 items 1 and 2) — optional, descriptive.
        builder.Property(x => x.BaseUnit).HasMaxLength(200);
        builder.Property(x => x.PackSize).HasColumnType("decimal(18,3)");
        builder.Property(x => x.PackUnit).HasMaxLength(200);
        builder.Property(x => x.PackCount).HasColumnType("decimal(18,3)");
        builder.Property(x => x.PricePerPack).HasColumnType("decimal(18,2)");
        builder.Property(x => x.ProcurementQuantity).HasColumnType("decimal(18,3)");
        builder.Property(x => x.PackagingExcessQuantity).HasColumnType("decimal(18,3)");
        builder.Property(x => x.PriceVersionId).HasMaxLength(200);
        builder.Property(x => x.SupplierProductId).HasMaxLength(200);
        builder.Property(x => x.ProviderId).HasMaxLength(200);
        builder.Property(x => x.ProviderName).HasMaxLength(200);
        builder.Property(x => x.ProviderServiceType).HasMaxLength(200);
        builder.Property(x => x.ProviderRate).HasColumnType("decimal(18,2)");
        builder.Property(x => x.ProviderRateBasis).HasMaxLength(200);
        builder.Property(x => x.ProviderRateVersion).HasMaxLength(200);
        builder.Property(x => x.ProviderBillableQuantity).HasColumnType("decimal(18,3)");
        builder.Property(x => x.ProviderAssignmentId).HasMaxLength(200);

        // Read-only detail kept for staff to see, also optional.
        builder.Property(x => x.SupplierCatalogueReference).HasMaxLength(200);
        builder.Property(x => x.ProviderStatus).HasMaxLength(200);
        builder.Property(x => x.ServiceInputReference).HasMaxLength(200);
        builder.Property(x => x.ProviderRegistrationReference).HasMaxLength(200);
        builder.Property(x => x.ProviderRateId).HasMaxLength(200);
        builder.Property(x => x.ProviderAssignmentStatus).HasMaxLength(200);
        builder.Ignore(x => x.LacksReadOnlyDetail);

        builder.Ignore(x => x.Description);
        builder.Ignore(x => x.QuantityDisplay);
        builder.Ignore(x => x.ResponsibleParty);

        builder.HasIndex(x => x.RhshfCreditProfileId);
        // Finds the case already holding an EOP, so a second live case for it is refused (CRMSQA#3).
        builder.HasIndex(x => x.EopId);
    }
}

public class RhshfEopAmendmentConfiguration : IEntityTypeConfiguration<RhshfEopAmendment>
{
    public void Configure(EntityTypeBuilder<RhshfEopAmendment> builder)
    {
        builder.ToTable("RhshfEopAmendments");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PreviousTotalEopValue).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.NewTotalEopValue).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.ChangesJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.PreviousBreakdownJson).IsRequired().HasColumnType("longtext");
        builder.Property(x => x.RawPayload).IsRequired().HasColumnType("longtext");
        builder.Ignore(x => x.Changes);

        builder.HasIndex(x => x.RhshfCreditProfileId);
        // One amendment per portal submission: a repeat is a retry.
        builder.HasIndex(x => x.SubmissionId).IsUnique();
    }
}

public class RhshfFinancingEopConfiguration : IEntityTypeConfiguration<RhshfFinancingEop>
{
    public void Configure(EntityTypeBuilder<RhshfFinancingEop> builder)
    {
        builder.ToTable("RhshfFinancingEops");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Crop).HasMaxLength(100);
        builder.Property(x => x.State).HasMaxLength(100);

        builder.Property(x => x.Inputs).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.PackagingExcess).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Insurance).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.WorkingCapital).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.TechServicesFee).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.ApprovedTotal).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.LoanAmount).IsRequired().HasColumnType("decimal(18,2)");

        // EOP snapshot reference (CRMSQA#3 item 3) — optional.
        builder.Property(x => x.EopReference).HasMaxLength(200);
        builder.Property(x => x.SnapshotHash).HasMaxLength(200);
        builder.Property(x => x.SnapshotHashScheme).HasMaxLength(200);
        builder.Property(x => x.SnapshotHashV2).HasMaxLength(200);
        builder.Property(x => x.SnapshotHashV2Scheme).HasMaxLength(200);
        builder.Property(x => x.SnapshotHashCheck).IsRequired().HasConversion<string>().HasMaxLength(20)
            .HasDefaultValue(CRMS.Domain.Enums.RhshfSnapshotHashCheck.NotSent);
        builder.Ignore(x => x.DisplayReference);
        builder.Ignore(x => x.DecisionHash);

        builder.HasIndex(x => x.RhshfCreditProfileId);
        builder.HasIndex(x => x.EopId);
    }
}

public class RhshfFinancingChargeConfiguration : IEntityTypeConfiguration<RhshfFinancingCharge>
{
    public void Configure(EntityTypeBuilder<RhshfFinancingCharge> builder)
    {
        builder.ToTable("RhshfFinancingCharges");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Label).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RateBasis).HasMaxLength(500);

        // Rate holds a percentage (4, 5) or naira per farmer (4000), so it needs room for both.
        builder.Property(x => x.Rate).HasColumnType("decimal(18,4)");
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");

        builder.HasIndex(x => x.RhshfCreditProfileId);
    }
}
