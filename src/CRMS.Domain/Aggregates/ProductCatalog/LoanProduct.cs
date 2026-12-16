using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.ValueObjects;

namespace CRMS.Domain.Aggregates.ProductCatalog;

public class LoanProduct : AggregateRoot
{
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public LoanProductType Type { get; private set; }
    public Money MinAmount { get; private set; } = null!;
    public Money MaxAmount { get; private set; } = null!;
    public int MinTenorMonths { get; private set; }
    public int MaxTenorMonths { get; private set; }
    public ProductStatus Status { get; private set; }
    
    /// <summary>Base annual interest rate for this product (% p.a.).</summary>
    public decimal BaseInterestRate { get; private set; }

    /// <summary>
    /// The corresponding loan product ID in Fineract core banking.
    /// Used for repayment schedule calculation via Fineract API.
    /// Null means the product has not been mapped to a Fineract product yet (in-house calculation will be used).
    /// </summary>
    public int? FineractProductId { get; private set; }

    /// <summary>
    /// RH-SHF only: how many days an offer stays open for the FAC to accept. Set by an administrator,
    /// since neither the product paper nor core banking defines it. Null means the default,
    /// <see cref="DefaultOfferValidityDays"/>. Each offer keeps the period it was issued with, so a
    /// change here only affects offers issued afterwards.
    /// </summary>
    public int? OfferValidityDays { get; private set; }

    public const int DefaultOfferValidityDays = 7;
    public const int MaxOfferValidityDays = 90;

    /// <summary>The period an offer issued now is given.</summary>
    public int EffectiveOfferValidityDays => OfferValidityDays ?? DefaultOfferValidityDays;

    /// <summary>Null clears it back to the default.</summary>
    public Result SetOfferValidityDays(int? days)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");
        if (days is < 1 or > MaxOfferValidityDays)
            return Result.Failure($"Offer validity must be between 1 and {MaxOfferValidityDays} days.");

        OfferValidityDays = days;
        return Result.Success();
    }

    /// <summary>
    /// RH-SHF only: where a case's new review starts when the portal amends its EOPs (CRMSQA#3). Set
    /// by an administrator; null means <see cref="DefaultAmendmentRestartStage"/>, so every stage
    /// looks at the amended EOPs again.
    /// </summary>
    public RhshfInternalStage? AmendmentRestartStage { get; private set; }

    public const RhshfInternalStage DefaultAmendmentRestartStage = RhshfInternalStage.Appraisal;

    public RhshfInternalStage EffectiveAmendmentRestartStage => AmendmentRestartStage ?? DefaultAmendmentRestartStage;

    /// <summary>Null clears it back to the default.</summary>
    public Result SetAmendmentRestartStage(RhshfInternalStage? stage)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");
        if (stage is not null && !Rhshf.RhshfCreditProfile.AmendmentRestartStages.Contains(stage.Value))
            return Result.Failure("An amended case can restart at appraisal or legal clearance only.");

        AmendmentRestartStage = stage;
        return Result.Success();
    }

    /// <summary>
    /// RH-SHF only: the tenor and grace period for each season, in months. The bank set them in
    /// December 2026 (dry 6 with 4 months' grace, wet 9 with 6); an administrator can change them
    /// without a release. Null means the default. Rate, interest method and fees still come from the
    /// core banking product. A change applies to offers issued afterwards; an offer already issued
    /// is booked on the terms it states.
    /// </summary>
    public int? RhshfDryTenorMonths { get; private set; }
    public int? RhshfDryGraceMonths { get; private set; }
    public int? RhshfWetTenorMonths { get; private set; }
    public int? RhshfWetGraceMonths { get; private set; }

    public const int DefaultRhshfDryTenorMonths = 6;
    public const int DefaultRhshfDryGraceMonths = 4;
    public const int DefaultRhshfWetTenorMonths = 9;
    public const int DefaultRhshfWetGraceMonths = 6;

    /// <summary>The season's plan, or null for a season that is not known.</summary>
    public Rhshf.RhshfRepaymentPlan? RhshfRepaymentPlanFor(RhshfSeason season) => season switch
    {
        RhshfSeason.Dry => new(season,
            RhshfDryTenorMonths ?? DefaultRhshfDryTenorMonths, RhshfDryGraceMonths ?? DefaultRhshfDryGraceMonths),
        RhshfSeason.Wet => new(season,
            RhshfWetTenorMonths ?? DefaultRhshfWetTenorMonths, RhshfWetGraceMonths ?? DefaultRhshfWetGraceMonths),
        _ => null,
    };

    /// <summary>Null clears a figure back to its default. Checked as the pair it makes with the other
    /// figure for the same season, defaults included.</summary>
    public Result SetRhshfSeasonTerms(int? dryTenorMonths, int? dryGraceMonths, int? wetTenorMonths, int? wetGraceMonths)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var dry = Rhshf.RhshfRepaymentPlan.Validate(
            dryTenorMonths ?? DefaultRhshfDryTenorMonths, dryGraceMonths ?? DefaultRhshfDryGraceMonths);
        if (dry.IsFailure)
            return Result.Failure($"Dry season: {dry.Error}");
        var wet = Rhshf.RhshfRepaymentPlan.Validate(
            wetTenorMonths ?? DefaultRhshfWetTenorMonths, wetGraceMonths ?? DefaultRhshfWetGraceMonths);
        if (wet.IsFailure)
            return Result.Failure($"Wet season: {wet.Error}");

        RhshfDryTenorMonths = dryTenorMonths;
        RhshfDryGraceMonths = dryGraceMonths;
        RhshfWetTenorMonths = wetTenorMonths;
        RhshfWetGraceMonths = wetGraceMonths;
        return Result.Success();
    }

    private readonly List<PricingTier> _pricingTiers = [];
    private readonly List<EligibilityRule> _eligibilityRules = [];
    private readonly List<DocumentRequirement> _documentRequirements = [];
    private readonly List<DisbursementChecklistTemplate> _disbursementChecklist = [];

    public IReadOnlyCollection<PricingTier> PricingTiers => _pricingTiers.AsReadOnly();
    public IReadOnlyCollection<EligibilityRule> EligibilityRules => _eligibilityRules.AsReadOnly();
    public IReadOnlyCollection<DocumentRequirement> DocumentRequirements => _documentRequirements.AsReadOnly();
    public IReadOnlyCollection<DisbursementChecklistTemplate> DisbursementChecklist => _disbursementChecklist.AsReadOnly();

    private LoanProduct() { }

    public static Result<LoanProduct> Create(
        string code,
        string name,
        string description,
        LoanProductType type,
        Money minAmount,
        Money maxAmount,
        int minTenorMonths,
        int maxTenorMonths,
        decimal baseInterestRate = 0m,
        int? fineractProductId = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Result.Failure<LoanProduct>("Product code is required");

        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<LoanProduct>("Product name is required");

        if (minAmount.IsGreaterThan(maxAmount))
            return Result.Failure<LoanProduct>("Minimum amount cannot be greater than maximum amount");

        if (minTenorMonths <= 0)
            return Result.Failure<LoanProduct>("Minimum tenor must be greater than 0");

        if (maxTenorMonths < minTenorMonths)
            return Result.Failure<LoanProduct>("Maximum tenor cannot be less than minimum tenor");

        var product = new LoanProduct
        {
            Code = code.ToUpperInvariant(),
            Name = name,
            Description = description,
            Type = type,
            MinAmount = minAmount,
            MaxAmount = maxAmount,
            MinTenorMonths = minTenorMonths,
            MaxTenorMonths = maxTenorMonths,
            BaseInterestRate = baseInterestRate,
            FineractProductId = fineractProductId,
            Status = ProductStatus.Draft
        };

        product.AddDomainEvent(new LoanProductCreatedEvent(product.Id, product.Code, product.Name));

        return Result.Success(product);
    }

    public Result Update(string name, string description, Money minAmount, Money maxAmount, int minTenorMonths, int maxTenorMonths, decimal baseInterestRate = 0m, int? fineractProductId = null)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot update a discontinued product");

        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure("Product name is required");

        if (minAmount.IsGreaterThan(maxAmount))
            return Result.Failure("Minimum amount cannot be greater than maximum amount");

        if (minTenorMonths <= 0)
            return Result.Failure("Minimum tenor must be greater than 0");

        if (maxTenorMonths < minTenorMonths)
            return Result.Failure("Maximum tenor cannot be less than minimum tenor");

        Name = name;
        Description = description;
        MinAmount = minAmount;
        MaxAmount = maxAmount;
        MinTenorMonths = minTenorMonths;
        MaxTenorMonths = maxTenorMonths;
        BaseInterestRate = baseInterestRate;
        FineractProductId = fineractProductId;

        return Result.Success();
    }

    /// <summary>
    /// Changes the product segment/channel (Retail / Corporate / Namp). Determines which
    /// origination flow the product belongs to — e.g. NAMP ratification resolves its product
    /// via Type == LoanProductType.Namp.
    /// </summary>
    public Result ChangeSegment(LoanProductType type)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        Type = type;
        return Result.Success();
    }

    public Result Activate()
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot activate a discontinued product.");

        Status = ProductStatus.Active;
        AddDomainEvent(new LoanProductActivatedEvent(Id, Code));
        return Result.Success();
    }

    public Result Suspend()
    {
        if (Status != ProductStatus.Active)
            return Result.Failure("Only active products can be suspended");

        Status = ProductStatus.Suspended;
        AddDomainEvent(new LoanProductSuspendedEvent(Id, Code));
        return Result.Success();
    }

    public Result Discontinue()
    {
        Status = ProductStatus.Discontinued;
        return Result.Success();
    }

    public Result<PricingTier> AddPricingTier(
        string name,
        decimal interestRatePerAnnum,
        InterestRateType rateType,
        decimal? processingFeePercent,
        Money? processingFeeFixed,
        int? minCreditScore,
        int? maxCreditScore)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure<PricingTier>("Cannot modify a discontinued product");

        var tierResult = PricingTier.Create(
            Id, name, interestRatePerAnnum, rateType,
            processingFeePercent, processingFeeFixed,
            minCreditScore, maxCreditScore);

        if (tierResult.IsFailure)
            return tierResult;

        _pricingTiers.Add(tierResult.Value);
        return tierResult;
    }

    public Result RemovePricingTier(Guid tierId)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var tier = _pricingTiers.FirstOrDefault(t => t.Id == tierId);
        if (tier == null)
            return Result.Failure("Pricing tier not found");

        if (Status == ProductStatus.Active && _pricingTiers.Count == 1)
            return Result.Failure("Active product must have at least one pricing tier");

        _pricingTiers.Remove(tier);
        return Result.Success();
    }

    public Result<EligibilityRule> AddEligibilityRule(
        EligibilityRuleType ruleType,
        string fieldName,
        ComparisonOperator comparisonOperator,
        string value,
        bool isHardRule,
        string failureMessage)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure<EligibilityRule>("Cannot modify a discontinued product");

        var ruleResult = EligibilityRule.Create(
            Id, ruleType, fieldName, comparisonOperator,
            value, isHardRule, failureMessage);

        if (ruleResult.IsFailure)
            return ruleResult;

        _eligibilityRules.Add(ruleResult.Value);
        return ruleResult;
    }

    public Result RemoveEligibilityRule(Guid ruleId)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var rule = _eligibilityRules.FirstOrDefault(r => r.Id == ruleId);
        if (rule == null)
            return Result.Failure("Eligibility rule not found");

        _eligibilityRules.Remove(rule);
        return Result.Success();
    }

    public Result<DocumentRequirement> AddDocumentRequirement(
        DocumentType documentType,
        string name,
        bool isMandatory,
        int? maxFileSizeMB,
        string? allowedExtensions)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure<DocumentRequirement>("Cannot modify a discontinued product");

        if (_documentRequirements.Any(d => d.DocumentType == documentType))
            return Result.Failure<DocumentRequirement>($"Document requirement for {documentType} already exists");

        var reqResult = DocumentRequirement.Create(
            Id, documentType, name, isMandatory,
            maxFileSizeMB, allowedExtensions);

        if (reqResult.IsFailure)
            return reqResult;

        _documentRequirements.Add(reqResult.Value);
        return reqResult;
    }

    public Result RemoveDocumentRequirement(Guid requirementId)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var req = _documentRequirements.FirstOrDefault(r => r.Id == requirementId);
        if (req == null)
            return Result.Failure("Document requirement not found");

        _documentRequirements.Remove(req);
        return Result.Success();
    }

    // -------------------------------------------------------------------------
    // Disbursement checklist template management
    // -------------------------------------------------------------------------

    public Result<DisbursementChecklistTemplate> AddChecklistTemplateItem(
        string itemName,
        string description,
        bool isMandatory,
        Enums.ConditionType conditionType,
        int? subsequentDueDays,
        bool requiresDocumentUpload,
        bool requiresLegalRatification,
        bool canBeWaived,
        int sortOrder,
        Enums.DocumentCategory? linkedDocumentCategory = null)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure<DisbursementChecklistTemplate>("Cannot modify a discontinued product");

        var result = DisbursementChecklistTemplate.Create(
            Id, itemName, description, isMandatory, conditionType,
            subsequentDueDays, requiresDocumentUpload, requiresLegalRatification,
            canBeWaived, sortOrder, linkedDocumentCategory);

        if (result.IsFailure)
            return result;

        _disbursementChecklist.Add(result.Value);
        return result;
    }

    public Result UpdateChecklistTemplateItem(
        Guid itemId,
        string itemName,
        string description,
        bool isMandatory,
        Enums.ConditionType conditionType,
        int? subsequentDueDays,
        bool requiresDocumentUpload,
        bool requiresLegalRatification,
        bool canBeWaived,
        int sortOrder,
        Enums.DocumentCategory? linkedDocumentCategory = null)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var item = _disbursementChecklist.FirstOrDefault(i => i.Id == itemId);
        if (item == null)
            return Result.Failure("Checklist item not found");

        return item.Update(itemName, description, isMandatory, conditionType,
            subsequentDueDays, requiresDocumentUpload, requiresLegalRatification,
            canBeWaived, sortOrder, linkedDocumentCategory);
    }

    public Result RemoveChecklistTemplateItem(Guid itemId)
    {
        if (Status == ProductStatus.Discontinued)
            return Result.Failure("Cannot modify a discontinued product");

        var item = _disbursementChecklist.FirstOrDefault(i => i.Id == itemId);
        if (item == null)
            return Result.Failure("Checklist item not found");

        _disbursementChecklist.Remove(item);
        return Result.Success();
    }
}

public record LoanProductCreatedEvent(Guid ProductId, string Code, string Name) : DomainEvent;
public record LoanProductActivatedEvent(Guid ProductId, string Code) : DomainEvent;
public record LoanProductSuspendedEvent(Guid ProductId, string Code) : DomainEvent;
