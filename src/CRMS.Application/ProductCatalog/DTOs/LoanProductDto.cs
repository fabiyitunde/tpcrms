using CRMS.Application.OfferAcceptance.DTOs;

namespace CRMS.Application.ProductCatalog.DTOs;

public record LoanProductDto(
    Guid Id,
    string Code,
    string Name,
    string Description,
    string Type,
    decimal MinAmount,
    decimal MaxAmount,
    string Currency,
    int MinTenorMonths,
    int MaxTenorMonths,
    decimal BaseInterestRate,
    string Status,
    DateTime CreatedAt,
    int? FineractProductId,
    List<PricingTierDto> PricingTiers,
    List<EligibilityRuleDto> EligibilityRules,
    List<DocumentRequirementDto> DocumentRequirements,
    List<ChecklistTemplateItemDto> DisbursementChecklist,
    int? OfferValidityDays = null,
    string? AmendmentRestartStage = null,
    RhshfSeasonTermsDto? SeasonTerms = null
);

public record LoanProductSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string Type,
    decimal MinAmount,
    decimal MaxAmount,
    string Currency,
    string Status,
    int MinTenorMonths,
    int MaxTenorMonths,
    decimal BaseInterestRate,
    int? FineractProductId,
    int? OfferValidityDays = null,
    string? AmendmentRestartStage = null,
    RhshfSeasonTermsDto? SeasonTerms = null
);

public record PricingTierDto(
    Guid Id,
    string Name,
    decimal InterestRatePerAnnum,
    string RateType,
    decimal? ProcessingFeePercent,
    decimal? ProcessingFeeFixed,
    string? ProcessingFeeCurrency,
    int? MinCreditScore,
    int? MaxCreditScore
);

public record EligibilityRuleDto(
    Guid Id,
    string RuleType,
    string FieldName,
    string Operator,
    string Value,
    bool IsHardRule,
    string FailureMessage
);

public record DocumentRequirementDto(
    Guid Id,
    string DocumentType,
    string Name,
    bool IsMandatory,
    int? MaxFileSizeMB,
    string? AllowedExtensions
);

/// <summary>RH-SHF only: each season's tenor and grace period in months, as an administrator set
/// them. A null figure means the default (dry 6 and 4, wet 9 and 6).</summary>
public record RhshfSeasonTermsDto(int? DryTenorMonths, int? DryGraceMonths, int? WetTenorMonths, int? WetGraceMonths);
