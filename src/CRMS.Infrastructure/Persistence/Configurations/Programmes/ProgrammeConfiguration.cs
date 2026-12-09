using CRMS.Domain.Aggregates.Programmes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRMS.Infrastructure.Persistence.Configurations.Programmes;

// The programme adapters' tables (CRMS-LR-019 A19-TBL). Every enum by name; every amount decimal(18,2); every key the source's own
// id, never a name. The unique indexes are the duplicate guard (ADP-015, ADP-016, ADP-029): a resend or two racing intakes land once.

public class ProgrammeParticipantConfiguration : IEntityTypeConfiguration<ProgrammeParticipant>
{
    public void Configure(EntityTypeBuilder<ProgrammeParticipant> builder)
    {
        builder.ToTable("ProgrammeParticipants");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ParticipantType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.SourceSystem).IsRequired().HasMaxLength(50);
        builder.Property(x => x.SourceParticipantId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(300);
        builder.Property(x => x.RegistrationNumber).HasMaxLength(50);
        builder.Property(x => x.RegistrationAuthority).HasMaxLength(100);
        builder.Property(x => x.State).HasMaxLength(100);
        builder.Property(x => x.Lga).HasMaxLength(100);
        builder.Property(x => x.BoaAccountNumber).HasMaxLength(34);
        builder.Property(x => x.CallbackUrl).HasMaxLength(500);
        builder.Property(x => x.SourceReference).HasMaxLength(120);
        builder.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.VerificationStatus).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.VerificationRecordedBy).HasMaxLength(200);
        builder.Property(x => x.VerificationNote).HasMaxLength(1000);
        builder.Property(x => x.VerifiedBy).HasMaxLength(200);
        builder.Property(x => x.Eligibility).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.EligibilityReason).HasMaxLength(500);
        builder.Property(x => x.Version).IsConcurrencyToken();

        // ADP-001, A19-CANON: one row per source id; one cooperative per registration number in a programme (members carry none).
        builder.HasIndex(x => new { x.ProgrammeCode, x.ParticipantType, x.SourceParticipantId }).IsUnique();
        builder.HasIndex(x => new { x.ProgrammeCode, x.ParticipantType, x.RegistrationNumber }).IsUnique();
        builder.HasIndex(x => x.ParentParticipantId);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeProductPolicyConfiguration : IEntityTypeConfiguration<ProgrammeProductPolicy>
{
    public void Configure(EntityTypeBuilder<ProgrammeProductPolicy> builder)
    {
        builder.ToTable("ProgrammeProductPolicies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.AdapterType).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PolicyCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ProductCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.BorrowerModel).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Commodity).HasMaxLength(100);
        builder.Property(x => x.FarmingCycle).HasMaxLength(100);
        builder.Property(x => x.Season).HasMaxLength(50);
        builder.Property(x => x.RepaymentFrequency).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.PrincipalAllocation).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ApprovedCharges).HasMaxLength(1000);
        builder.Property(x => x.RepaymentChannels).IsRequired().HasMaxLength(300);
        builder.Property(x => x.MaxMemberSubLimit).HasPrecision(18, 2);
        builder.Property(x => x.SubsidyPolicy).HasMaxLength(1000);
        builder.Property(x => x.SubsidyMaxPercent).HasPrecision(5, 2);
        builder.Property(x => x.SubsidyTreatment).IsRequired().HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.ApprovalAuthority).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ApprovalReference).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.MakerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CheckerName).HasMaxLength(200);
        builder.Property(x => x.RejectionReason).HasMaxLength(1000);
        builder.Property(x => x.Revision).IsConcurrencyToken();

        builder.HasIndex(x => new { x.ProgrammeCode, x.PolicyCode, x.VersionNumber }).IsUnique();
        // One version in force per programme and policy code.
        builder.HasIndex(x => new { x.ProgrammeCode, x.PolicyCode, x.ActiveMarker }).IsUnique();
        builder.Ignore(x => x.Channels);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeFinancingApplicationConfiguration : IEntityTypeConfiguration<ProgrammeFinancingApplication>
{
    public void Configure(EntityTypeBuilder<ProgrammeFinancingApplication> builder)
    {
        builder.ToTable("ProgrammeFinancingApplications");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.AdapterType).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Reference).IsRequired().HasMaxLength(60);
        builder.Property(x => x.SourceSystem).IsRequired().HasMaxLength(50);
        builder.Property(x => x.SourceApplicationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ApplicantType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.PolicyCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.Season).HasMaxLength(50);
        builder.Property(x => x.Commodity).HasMaxLength(100);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.RequestedAmount).HasPrecision(18, 2);
        builder.Property(x => x.ProposedAmount).HasPrecision(18, 2);
        builder.Property(x => x.ApprovedAmount).HasPrecision(18, 2);
        builder.Property(x => x.BorrowerModel).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CreditAssessmentReference).HasMaxLength(120);
        builder.Property(x => x.CreditNote).HasMaxLength(2000);
        builder.Property(x => x.CreditApprovalReference).HasMaxLength(60);
        builder.Property(x => x.CreditRaisedBy).HasMaxLength(200);
        builder.Property(x => x.DecisionNote).HasMaxLength(2000);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Version).IsConcurrencyToken();

        // ADP-015: a resend of an application is the same application.
        builder.HasIndex(x => new { x.ProgrammeCode, x.SourceApplicationId }).IsUnique();
        builder.HasIndex(x => x.Reference).IsUnique();
        builder.HasIndex(x => x.ApplicantParticipantId);
        builder.HasIndex(x => x.CreditApprovalRequestId);

        builder.HasMany(x => x.Allocations).WithOne().HasForeignKey(a => a.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Allocations).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(x => x.Guarantees).WithOne().HasForeignKey(g => g.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Guarantees).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeMemberAllocationConfiguration : IEntityTypeConfiguration<ProgrammeMemberAllocation>
{
    public void Configure(EntityTypeBuilder<ProgrammeMemberAllocation> builder)
    {
        builder.ToTable("ProgrammeMemberAllocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.MemberSourceId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.RequestedAmount).HasPrecision(18, 2);
        builder.Property(x => x.SubLimit).HasPrecision(18, 2);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        // A member once per application.
        builder.HasIndex(x => new { x.ApplicationId, x.MemberParticipantId }).IsUnique();
        builder.HasIndex(x => new { x.ApplicationId, x.Sequence }).IsUnique();
    }
}

public class ProgrammeGuaranteeReferenceConfiguration : IEntityTypeConfiguration<ProgrammeGuaranteeReference>
{
    public void Configure(EntityTypeBuilder<ProgrammeGuaranteeReference> builder)
    {
        builder.ToTable("ProgrammeGuaranteeReferences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Reference).IsRequired().HasMaxLength(120);
        builder.Property(x => x.GuarantorName).HasMaxLength(300);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.EvidenceHash).HasMaxLength(128);
        builder.HasIndex(x => new { x.ApplicationId, x.Kind, x.Reference }).IsUnique();
    }
}

public class ProgrammeFacilityMappingConfiguration : IEntityTypeConfiguration<ProgrammeFacilityMapping>
{
    public void Configure(EntityTypeBuilder<ProgrammeFacilityMapping> builder)
    {
        builder.ToTable("ProgrammeFacilityMappings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.AdapterType).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.ApplicationReference).IsRequired().HasMaxLength(60);
        builder.Property(x => x.SourceApplicationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.ParticipantSourceId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.LegalBorrowerType).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.ApprovedOfferReference).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.CbsReference).HasMaxLength(50);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Version).IsConcurrencyToken();

        // ADP-016, DOD-04: one mapping per legal borrower on an application, one per facility reference, one per facility.
        builder.HasIndex(x => new { x.ApplicationId, x.ParticipantId, x.IsUmbrella }).IsUnique();
        builder.HasIndex(x => x.FacilityReference).IsUnique();
        builder.HasIndex(x => x.FacilityId).IsUnique();
        builder.HasIndex(x => x.ParentMappingId);
        builder.Ignore(x => x.IsBookable);
        builder.Ignore(x => x.DomainEvents);
    }
}

public class ProgrammeIntegrationAuditConfiguration : IEntityTypeConfiguration<ProgrammeIntegrationAudit>
{
    public void Configure(EntityTypeBuilder<ProgrammeIntegrationAudit> builder)
    {
        builder.ToTable("ProgrammeIntegrationAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProgrammeCode).IsRequired().HasMaxLength(50);
        builder.Property(x => x.SourceReference).IsRequired().HasMaxLength(120);
        builder.Property(x => x.EntityType).IsRequired().HasMaxLength(60);
        builder.Property(x => x.Action).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Detail).HasMaxLength(2000);
        builder.HasIndex(x => new { x.ApplicationId, x.OccurredAt });
        builder.HasIndex(x => new { x.SourceReference, x.OccurredAt });
    }
}

public class ProgrammeRepaymentAttributionConfiguration : IEntityTypeConfiguration<ProgrammeRepaymentAttribution>
{
    public void Configure(EntityTypeBuilder<ProgrammeRepaymentAttribution> builder)
    {
        builder.ToTable("ProgrammeRepaymentAttributions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.FacilityReference).IsRequired().HasMaxLength(80);
        builder.Property(x => x.MemberSourceId).IsRequired().HasMaxLength(100);
        builder.Property(x => x.SourceKind).IsRequired().HasMaxLength(30);
        builder.Property(x => x.SourceKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.Currency).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Method).IsRequired().HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.AttributedBy).IsRequired().HasMaxLength(200);
        builder.Property(x => x.AssetReference).HasMaxLength(120);
        // One attribution per receipt or transaction.
        builder.HasIndex(x => new { x.SourceKind, x.SourceKey }).IsUnique();
        builder.HasIndex(x => x.FacilityId);
    }
}
