using CRMS.Application.Common;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Rhshf.Services;

/// <summary>
/// Assembles the payload for the merged post-approval document.
/// <para>
/// Shared so that ratification and a later reissue produce the same document. They used to build
/// their own: ratification issued the merged letter while a reissue still produced the old
/// letter-plus-Key-Facts pair, so the same facility had two different document shapes depending on
/// which path happened to run.
/// </para>
/// </summary>
public class RhshfOfferDocumentDataBuilder
{
    private const string BankName = "Bank of Agriculture";

    /// <summary>Where the borrower pays the up-front charges, as the approved template states it.</summary>
    private static readonly RhshfOfferFeesAccount FeesAccount =
        new("Bank of Agriculture (BOA)", "Renewed Hope Small Holders Fees", "0016840374");

    private readonly IRhshfCollateralRepository _collateralRepo;
    private readonly ILoanProductRepository _loanProductRepo;
    private readonly IFineractDirectService _fineract;
    private readonly ILogger<RhshfOfferDocumentDataBuilder> _logger;
    private readonly CRMS.Application.Servicing.IFinancialSwitches? _switches;
    private readonly IRhshfLoanRecommendationRepository? _recommendations;

    public RhshfOfferDocumentDataBuilder(
        IRhshfCollateralRepository collateralRepo,
        ILoanProductRepository loanProductRepo,
        IFineractDirectService fineract,
        ILogger<RhshfOfferDocumentDataBuilder> logger,
        CRMS.Application.Servicing.IFinancialSwitches? switches = null,
        IRhshfLoanRecommendationRepository? recommendations = null)
    {
        _collateralRepo = collateralRepo;
        _loanProductRepo = loanProductRepo;
        _fineract = fineract;
        _logger = logger;
        _switches = switches;
        _recommendations = recommendations;
    }

    /// <param name="offerVersion">The version this document will carry. Defaults to the case's
    /// current one; a corrected offer builds its document before the case records the correction, so
    /// it passes the next version itself.</param>
    /// <param name="reprintOf">An offer already issued whose document is being rebuilt. The letter keeps
    /// that offer's date and acceptance period, so a reprint cannot move the deadline the FAC was given.</param>
    public async Task<RhshfOfferDocumentBuild> BuildAsync(
        RhshfCreditProfile profile, decimal approvedAmount, CancellationToken ct, int? offerVersion = null,
        RhshfOffer? reprintOf = null)
    {
        var appraisal = profile.GetCurrentCycleFinancialAppraisal();
        var collateral = await _collateralRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        var product = await _loanProductRepo.GetActiveRhshfProductAsync(ct);
        var recommended = await RecommendedFiguresAsync(_recommendations, profile, ct);

        // A reprint states the terms the offer was issued with, even if the season's settings have
        // changed since; a new offer takes the season's current ones.
        var plan = reprintOf?.RepaymentPlan(profile.Season) ?? product?.RhshfRepaymentPlanFor(profile.Season);
        var (productFees, suppressed, terms) = await ResolveProductAsync(profile, product, plan, ct);

        // The acceptance period is an administrator's setting on the RH-SHF product; neither the
        // product paper nor core banking defines one.
        var validityDays = reprintOf is not null
            ? reprintOf.ValidityDays ?? RhshfOffer.DefaultValidityDays
            : product?.EffectiveOfferValidityDays ?? RhshfOffer.DefaultValidityDays;

        // Tenor, rate and interest as core banking will book them. Only when the product cannot be
        // read does the letter fall back to the appraisal — which, since tenor and rate stopped being
        // typed in, holds the product's own figures for any appraisal saved after that change.
        var instalments = terms?.EstimatedSchedule(approvedAmount) ?? [];
        var tenorMonths = terms?.TenorMonths ?? plan?.TenorMonths ?? appraisal?.CycleMonths;
        var ratePercent = terms?.AnnualRatePercent ?? appraisal?.InterestRatePercent;
        var interest = terms is not null ? instalments.Sum(i => i.Interest) : appraisal?.InterestCharge;
        var amountDue = terms is not null ? approvedAmount + interest : appraisal?.AmountDueAtHarvest;

        var data = new RhshfOfferDocumentData(
            Reference: profile.Reference,
            CompanyName: profile.CompanyName,
            RcNumber: profile.RcNumber,
            ProgrammeName: profile.ProgrammeName,
            SessionName: profile.SessionName,
            ApprovedAmount: approvedAmount,
            Currency: profile.Currency,
            GeneratedDate: reprintOf?.GeneratedAt ?? DateTime.UtcNow,
            BankName: BankName,
            AddressLines: BuildAddressLines(profile),
            InterestRatePercent: ratePercent,
            TenorMonths: tenorMonths,
            AmountDueAtHarvest: amountDue,
            InterestCharge: interest,
            // The farmers the facility finances, from the approved EOPs — not FarmerCount, which the
            // portal sends as everyone registered under the FAC (CRMSQA#2: 220 printed against 30).
            FarmerCount: recommended?.FinancedFarmers ?? profile.FinancedFarmerCount ?? profile.FarmerCount,
            PlanRows: BuildPlanRows(profile, approvedAmount, recommended),
            PlanIsItemised: profile.HasItemisedFinancing,
            ProductFees: productFees,
            SecurityDescriptions: collateral.Select(c => DescribeSecurity(c, approvedAmount)).ToList(),
            FeesAccount: FeesAccount,
            ValidityDays: validityDays,
            OfferVersion: offerVersion ?? Math.Max(profile.OfferVersion, 1),
            RegisteredFarmerCount: (recommended?.FinancedFarmers ?? profile.FinancedFarmerCount) is { } financed && profile.FarmerCount is { } registered
                && financed != registered ? registered : null,
            Schedules: profile.HasItemisedFinancing ? BuildSchedules(profile, recommended) : [],
            Summary: profile.HasItemisedFinancing ? BuildSummary(profile, approvedAmount, recommended) : [],
            PerPeriodInterestWording: await CRMS.Application.Servicing.FinancialSwitchesExtensions.SwitchedOnAsync(
                _switches, CRMS.Domain.Aggregates.Servicing.FinancialSwitchNames.ProductMethodWording, ct),
            IndicativeNotice: await CRMS.Application.Common.IndicativePreview.NoticeAsync(_switches, ct),
            RepaymentPlan: plan,
            Instalments: instalments,
            RecommendationNote: recommended?.Note(profile.Currency));

        return new RhshfOfferDocumentBuild(data, suppressed);
    }

    /// <summary>
    /// The recommended figures the plan is printed from, when the case's current recommendation is
    /// below the EOP and matches the amount the case carries. Null otherwise — including whenever the
    /// repository is not available — so the documents fall back to the portal's figures.
    /// </summary>
    public static async Task<RhshfRecommendedFigures?> RecommendedFiguresAsync(
        IRhshfLoanRecommendationRepository? recommendations, RhshfCreditProfile profile, CancellationToken ct)
    {
        if (recommendations is null || profile.CurrentRecommendedAmount is not { } amount)
            return null;
        var latest = await recommendations.GetLatestAsync(profile.Id, profile.CurrentCycleNumber, ct);
        return latest?.RecommendedLoanAmount == amount ? RhshfRecommendedFigures.For(profile, latest) : null;
    }

    /// <summary>Records on the offer the terms its letter printed, so screens showing the offer show
    /// what the FAC signed rather than recomputing from the appraisal — and booking books them.</summary>
    public static void RecordTerms(RhshfOffer offer, RhshfOfferDocumentData data)
    {
        if (data.TenorMonths is { } tenor && data.InterestRatePercent is { } rate && data.InterestCharge is { } interest)
            offer.RecordTerms(tenor, rate, interest, data.RepaymentPlan);
        offer.RecordValidity(data.ValidityDays);
    }

    /// <summary>
    /// Schedule A, one per approved EOP: its lines in full, then its own subtotals from the portal's
    /// per-EOP summary. Lines are grouped by the EOP the portal tagged them with; a line with no EOP
    /// on a single-EOP case belongs to that EOP, and on a multi-EOP case is printed in its own group
    /// rather than guessed into one.
    /// </summary>
    public static List<RhshfOfferEopSchedule> BuildSchedules(RhshfCreditProfile profile, RhshfRecommendedFigures? recommended = null)
    {
        var eops = profile.FinancingEops.ToList();
        var singleEopId = eops.Count == 1 ? eops[0].EopId
            : profile.FinancingLines.Select(l => l.EopId).Where(id => id is not null).Distinct().Count() == 1
                ? profile.FinancingLines.First(l => l.EopId is not null).EopId
                : null;

        var groups = profile.FinancingLines
            .Where(l => l.Amount != 0m || l.PackagingExcess != 0m)
            // A line or EOP the bank left out is not financed, so it is not in the plan the FAC signs.
            .Where(l => recommended?.Excludes(l) != true)
            .GroupBy(l => l.EopId ?? singleEopId)
            .ToList();

        var schedules = new List<RhshfOfferEopSchedule>();
        foreach (var group in groups)
        {
            var eop = eops.FirstOrDefault(e => e.EopId == group.Key);
            var recEop = eop is null ? null : recommended?.Eop(eop);
            var lines = group.ToList();
            var farmers = recEop?.Farmers ?? eop?.Farmers ?? lines.Max(l => l.Farmers);
            var crop = eop?.Crop ?? lines.Select(l => l.Crop).FirstOrDefault(c => c is not null);

            var title = group.Key is null
                ? "Other financed items"
                : string.Join(", ", new[]
                {
                    crop, eop?.State,
                    farmers is { } f ? $"{f:N0} farmers" : null,
                    // The portal's own reference where it sent one, so the offer and BOA's supplier
                    // release letter name the EOP the same way (CRMSQA#3 item 3).
                    eop?.DisplayReference ?? $"EOP {group.Key.Value.ToString()[..8].ToUpperInvariant()}",
                    eop?.EopRevision is { } rev ? $"revision {rev}" : null,
                    eop?.EopApprovedAt is { } at ? $"approved {at:d MMM yyyy}" : null,
                }.Where(s => !string.IsNullOrWhiteSpace(s)));

            var rows = lines
                .OrderBy(l => IsService(l) ? 1 : 0).ThenBy(l => l.Item)
                .Select(l =>
                {
                    var (amount, packaging) = recommended?.Amounts(l) ?? (l.Amount, l.PackagingExcess);
                    var perFarmer = recommended?.QuantityPerFarmer(l) ?? l.QuantityPerFarmer;
                    var lineFarmers = recommended?.Farmers(l) ?? l.Farmers;
                    return new RhshfOfferInputRow(
                        Input: l.Item,
                        Product: string.IsNullOrWhiteSpace(l.SpecificInput) ? null : l.SpecificInput,
                        Supplier: l.ResponsibleParty,
                        PerFarmer: IsPerFarmer(l) ? QuantityDisplay(perFarmer, l.Unit) : null,
                        TotalQuantity: TotalQuantity(l, perFarmer, lineFarmers),
                        UnitPrice: l.UnitPrice,
                        Amount: amount,
                        PackagingExcess: packaging,
                        Farmers: IsPerFarmer(l) ? lineFarmers : null,
                        // The supplier's pack count was bought for the EOP as sent; it no longer
                        // describes a line the bank has cut.
                        Detail: LineDetail(l, profile.Currency, includePacks: recommended?.Unchanged(l) != false));
                })
                .ToList();

            var subtotals = new List<RhshfOfferSummaryRow>();
            decimal? approvedTotal = eop?.ApprovedTotal;
            var packagingTotal = eop?.PackagingExcess ?? 0m;
            if (recEop is not null)
            {
                // The EOP as the bank recommends it: its lines as printed above, its charges as worked out.
                decimal ChargeOf(string code) => recEop.Charges.Where(c => c.Code == code).Sum(c => c.Amount);
                packagingTotal = rows.Sum(r => r.PackagingExcess);
                subtotals.Add(new("Inputs and services", rows.Sum(r => r.Amount), null, RhshfOfferSummaryRow.FinancedInLoan));
                if (packagingTotal != 0m)
                    subtotals.Add(new("Packaging excess (whole supplier packs)", packagingTotal, null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Insurance", ChargeOf(RhshfBasisCharge.Insurance), null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Working capital", ChargeOf(RhshfBasisCharge.WorkingCapital), null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Technology services fee", ChargeOf(RhshfBasisCharge.TechServicesFee), null, RhshfOfferSummaryRow.FinancedInLoan));
                approvedTotal = subtotals.Sum(s => s.Amount);
            }
            else if (eop is not null)
            {
                subtotals.Add(new("Inputs and services", eop.Inputs, null, RhshfOfferSummaryRow.FinancedInLoan));
                if (eop.PackagingExcess != 0m)
                    subtotals.Add(new("Packaging excess (whole supplier packs)", eop.PackagingExcess, null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Insurance", eop.Insurance, null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Working capital", eop.WorkingCapital, null, RhshfOfferSummaryRow.FinancedInLoan));
                subtotals.Add(new("Technology services fee", eop.TechServicesFee, null, RhshfOfferSummaryRow.FinancedInLoan));
            }

            schedules.Add(new RhshfOfferEopSchedule(title, farmers, rows, subtotals, approvedTotal,
                eop is null ? null : CostBasis(farmers, approvedTotal ?? 0m, packagingTotal, profile.Currency)));
        }

        return schedules;
    }

    /// <summary>
    /// Schedule B, the whole facility by component, footing to the approved amount. Physical inputs
    /// and services are separated because they are fulfilled differently — a supplier delivers one, a
    /// provider performs the other — and the charges carry the portal's own wording for their basis.
    /// </summary>
    public static List<RhshfOfferSummaryRow> BuildSummary(
        RhshfCreditProfile profile, decimal approvedAmount, RhshfRecommendedFigures? recommended = null)
    {
        var lines = profile.FinancingLines
            .Select(l => (Line: l, Figures: recommended?.Amounts(l) ?? (l.Amount, l.PackagingExcess)))
            .ToList();
        var rows = new List<RhshfOfferSummaryRow>
        {
            new("Physical inputs", lines.Where(l => !IsService(l.Line)).Sum(l => l.Figures.Amount), null, RhshfOfferSummaryRow.FinancedInLoan),
        };

        var services = lines.Where(l => IsService(l.Line)).Sum(l => l.Figures.Amount);
        if (services != 0m)
            rows.Add(new("Services", services, null, RhshfOfferSummaryRow.FinancedInLoan));

        var excess = lines.Sum(l => l.Figures.PackagingExcess);
        if (excess != 0m)
            rows.Add(new("Packaging excess (whole supplier packs)", excess, null, RhshfOfferSummaryRow.FinancedInLoan));

        rows.AddRange(profile.FinancingCharges.Select(c => new RhshfOfferSummaryRow(
            c.Label, recommended?.Charge(c) ?? c.Amount,
            ChargeBasis(c, profile.Currency, recommended?.FinancedFarmers ?? profile.FinancedFarmerCount),
            c.InLoan ? RhshfOfferSummaryRow.FinancedInLoan : "Not financed")));

        return rows;
    }

    /// <summary>
    /// The EOP total as the approved EOP states it: farmers times the cost per farmer, plus the
    /// whole-EOP adjustments (packaging excess). Grandbai: 30 × 427,268.80 + 66,400.00. Null unless
    /// the per-farmer figure divides to the kobo — a rounded figure that did not multiply back to
    /// the total would be worse on a contract than no figure.
    /// </summary>
    private static string? CostBasis(int? eopFarmers, decimal approvedTotal, decimal packagingExcess, string currency)
    {
        if (eopFarmers is not { } farmers || farmers <= 0)
            return null;

        var perFarmerTotal = approvedTotal - packagingExcess;
        var perFarmer = Math.Round(perFarmerTotal / farmers, 2);
        if (perFarmer * farmers != perFarmerTotal)
            return null;

        var basis = $"{farmers:N0} farmers × {currency} {perFarmer:N2} per farmer";
        if (packagingExcess != 0m)
            basis += $" + {currency} {packagingExcess:N2} whole-pack adjustments";
        return $"{basis} = {currency} {approvedTotal:N2}";
    }

    /// <summary>
    /// How a charge was worked out, with its actual rate — "4% of the per-farmer input subtotal, for 30
    /// farmers" — rather than the portal's generic formula text, which QA flagged as reading like a
    /// template. The two percentage charges and the per-farmer fee are known by code; a charge the
    /// portal sent with no single rate (EOPs on different rates) keeps the portal's own wording.
    /// </summary>
    private static string? ChargeBasis(RhshfFinancingCharge charge, string currency, int? farmers)
    {
        if (charge.Rate is not { } rate)
            return charge.RateBasis;

        var forFarmers = farmers is { } f ? $", for {f:N0} farmers" : "";
        return charge.Code switch
        {
            "insurance" or "workingCapital" => $"{rate:0.##}% of the per-farmer input subtotal{forFarmers}",
            "techServicesFee" => $"{currency} {rate:N2} per farmer{forFarmers}",
            _ => charge.RateBasis,
        };
    }

    private static bool IsService(RhshfFinancingLine line) =>
        string.Equals(line.Category, "Services", StringComparison.OrdinalIgnoreCase);

    private static bool IsPerFarmer(RhshfFinancingLine line) =>
        !string.Equals(line.Basis, "wholeEop", StringComparison.OrdinalIgnoreCase);

    /// <summary>Per-farmer quantity times the EOP's farmers, in the line's own unit — the quantity the
    /// EOP finances before rounding up to whole packs. A whole-EOP service is stated as sent.</summary>
    /// <summary>
    /// What was actually bought and at which price version, or for a service the provider's rate —
    /// the detail QA asked for so a line can be traced to the supplier's pack and price list
    /// (CRMSQA#2 items 6 and 7). Null when the portal sent none of it, which is every case before its
    /// Slice B. Ids are shortened the way the letter already prints EOP ids.
    /// </summary>
    public static string? LineDetail(RhshfFinancingLine line, string currency, bool includePacks = true)
    {
        var parts = new List<string>();
        if (includePacks && line.PackDisplay(currency) is { } packs)
            parts.Add(packs);
        if (line.PriceVersion is { } priceVersion)
            parts.Add($"price version {priceVersion}");
        else if (line.PriceVersionId is { } price)
            parts.Add($"price version {Short(price)}");
        if (line.ProviderRate is { } rate)
        {
            var basis = string.IsNullOrWhiteSpace(line.ProviderRateBasis) ? "" : $" {line.ProviderRateBasis}";
            parts.Add($"provider rate {currency} {rate:N2}{basis}");
        }
        if (line.ProviderRateVersion is { } rateVersion)
            parts.Add($"rate version {Short(rateVersion)}");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string Short(string id) => id.Length > 8 ? id[..8].ToUpperInvariant() : id.ToUpperInvariant();

    /// <summary>"10 Kg": the per-farmer quantity with its unit, as <see cref="RhshfFinancingLine.QuantityDisplay"/>
    /// prints it, for a quantity the recommendation may have changed.</summary>
    private static string? QuantityDisplay(decimal? quantity, string? unit) =>
        quantity is null || string.IsNullOrWhiteSpace(unit) ? null : $"{quantity:#,0.###} {unit.Trim()}";

    private static string? TotalQuantity(RhshfFinancingLine line, decimal? quantityPerFarmer, int? eopFarmers)
    {
        if (quantityPerFarmer is not { } perFarmer || string.IsNullOrWhiteSpace(line.Unit))
            return null;
        if (!IsPerFarmer(line) || eopFarmers is not { } farmers)
            return $"{perFarmer:0.###} {line.Unit.Trim()}";

        // "Per Farmer" is a unit of service, not a quantity of goods: 30 farmers served, not "30 Per Farmer".
        return line.Unit.Trim().StartsWith("Per ", StringComparison.OrdinalIgnoreCase)
            ? $"{farmers:N0} farmers"
            : $"{perFarmer * farmers:#,0.###} {line.Unit.Trim()}";
    }

    /// <summary>
    /// The implementation plan rows: the portal's itemised inputs and charges where they exist,
    /// otherwise the crop-level lines plus one balancing row so the plan still foots to the approved
    /// amount. Public because the disbursement form shows the bank the same plan to pay suppliers
    /// from; one routine keeps the form and the letter's Schedule B identical.
    /// </summary>
    public static List<RhshfOfferPlanRow> BuildPlanRows(
        RhshfCreditProfile profile, decimal approvedAmount, RhshfRecommendedFigures? recommended = null)
    {
        if (profile.HasItemisedFinancing)
        {
            var rows = profile.FinancingLines
                // A zero-amount line (an extension service bundled into another) would print as a
                // row the borrower cannot act on, so it is left out of the plan — as is a line the
                // bank's recommendation left out.
                .Where(l => l.Amount != 0m || l.PackagingExcess != 0m)
                .Where(l => recommended?.Excludes(l) != true)
                .OrderBy(l => l.Crop).ThenBy(l => l.Item)
                .Select(l =>
                {
                    var (amount, packaging) = recommended?.Amounts(l) ?? (l.Amount, l.PackagingExcess);
                    return new RhshfOfferPlanRow(
                        Supplier: l.ResponsibleParty,
                        Description: l.Description,
                        QuantityDisplay: recommended is null ? l.QuantityDisplay : QuantityDisplay(recommended.QuantityPerFarmer(l), l.Unit),
                        Amount: amount + packaging,
                        IsCharge: false,
                        Basis: packaging != 0m
                            ? $"Includes {profile.Currency} {packaging:N2} of whole-pack excess"
                            : null);
                })
                .ToList();

            rows.AddRange(profile.FinancingCharges
                .Select(c => new RhshfOfferPlanRow(
                    Supplier: null,
                    Description: c.Label,
                    QuantityDisplay: null,
                    Amount: recommended?.Charge(c) ?? c.Amount,
                    IsCharge: true,
                    Basis: c.RateBasis)));

            return rows;
        }

        // The portal's contract sends eopLines as a crop-level summary with zero quantities, so a
        // quantity printed here would be "0 kg" — a placeholder a borrower reads as a real figure.
        // Left blank instead; the note under the table says why the plan is not itemised. A
        // recommendation on such a case scaled the whole amount by farmers, so the lines scale with it.
        var ratio = recommended?.WholeCaseRatio ?? 1m;
        var fallback = profile.EopLines
            .Select(l => new RhshfOfferPlanRow(
                Supplier: null, Description: l.Commodity,
                QuantityDisplay: l.QuantityKg > 0 && ratio == 1m ? l.QuantityDisplay : null,
                Amount: decimal.Round(l.LineValue * ratio, 2, MidpointRounding.AwayFromZero), IsCharge: false, Basis: null))
            .ToList();

        // Whatever the crop-level lines do not account for is the programme charges, which were not
        // itemised on this case. One row keeps the plan footing rather than leaving a silent gap.
        var remainder = approvedAmount - fallback.Sum(r => r.Amount);
        if (Math.Abs(remainder) > 0.01m)
            fallback.Add(new RhshfOfferPlanRow(
                Supplier: null, Description: "Programme charges", QuantityDisplay: null,
                Amount: remainder, IsCharge: true,
                Basis: "Insurance, working capital and programme fees, as approved"));

        return fallback;
    }

    /// <summary>
    /// The fees the core banking product applies at booking, read from the product rather than held
    /// in CRMS — the letter must state what will actually be deducted. A lookup failure leaves the
    /// list empty and the document falls back to "per the approved credit terms": an offer must not
    /// fail to generate because a product catalogue call did not answer.
    /// <para>
    /// Anything the EOP already finances is dropped before it reaches the letter. The programme's
    /// rule is that no fee may be financed and then deducted again, so a letter that lists insurance
    /// or working capital as "deducted at disbursement" when the borrower has already borrowed it
    /// would be promising exactly the double charge the rule forbids.
    /// </para>
    /// </summary>
    /// <para>
    /// The same product read also gives the tenor and rate (the letter's terms), so the letter
    /// states the loan core banking will actually book. Null terms when the product could not be
    /// read; the caller then falls back to the appraisal's figures.
    /// </para>
    private async Task<(List<RhshfOfferFee> Fees, List<string> Suppressed, RhshfProductTerms? Terms)> ResolveProductAsync(
        RhshfCreditProfile profile, Domain.Aggregates.ProductCatalog.LoanProduct? product, RhshfRepaymentPlan? plan,
        CancellationToken ct)
    {
        if (product?.FineractProductId is null or <= 0)
            return ([], [], null);

        // The single-product read: core banking leaves charges out of the catalogue list, so reading
        // the fees from there always found none.
        var read = await _fineract.GetLoanProductAsync(product.FineractProductId.Value, ct);
        if (read.IsFailure || !read.Value.IsActive)
            return ([], [], null);

        var match = read.Value;

        var terms = plan is null
            ? Domain.Common.Result.Failure<RhshfProductTerms>(RhshfProductTermsResolver.SeasonUnknown)
            : RhshfProductTermsResolver.Build(match, plan);
        if (terms.IsFailure)
            _logger.LogWarning("RH-SHF {Reference}: product terms could not be read for the letter: {Error}",
                profile.Reference, terms.Error);

        var financed = RhshfFinancedChargeMatcher.FinancedBy(profile);

        var fees = new List<RhshfOfferFee>();
        var suppressed = new List<string>();

        foreach (var charge in match.ProductCharges)
        {
            if (RhshfFinancedChargeMatcher.IsAlreadyFinanced(charge.Name, financed))
            {
                // Booking leaves this charge off the loan too (BookRhshfDisbursementHandler), so the
                // FAC is not charged twice. The product is still misconfigured, so it is logged with
                // the reference and returned for the case to show to whoever can fix it.
                _logger.LogWarning(
                    "RH-SHF {Reference}: core banking product {ProductId} charges \"{Charge}\", which this " +
                    "EOP already finances. Left off the offer letter and the booking; the product " +
                    "configuration needs fixing.",
                    profile.Reference, match.Id, charge.Name);

                suppressed.Add(charge.Name);
                continue;
            }

            fees.Add(new RhshfOfferFee(charge.Name, charge.Display));
        }

        return (fees, suppressed, terms.IsSuccess ? terms.Value : null);
    }


    /// <summary>The CAC registered address where one was fetched, otherwise the location the portal
    /// supplied. Empty rather than a stub when neither is known.</summary>
    private static List<string> BuildAddressLines(RhshfCreditProfile profile)
    {
        var lines = new List<string>();

        if (!string.IsNullOrWhiteSpace(profile.CacAddress))
        {
            lines.Add(profile.CacAddress.Trim());
            var locality = string.Join(", ", new[] { profile.CacCity, profile.CacState }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
            if (locality.Length > 0) lines.Add(locality);
        }
        else
        {
            var locality = string.Join(", ", new[] { profile.Lga, profile.State }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
            if (locality.Length > 0) lines.Add(locality);
        }

        return lines;
    }

    /// <summary>
    /// One security, as recorded. A bank guarantee is described as covering the facility only when its
    /// amount does; otherwise the letter states the share it covers. It used to say every guarantee
    /// covered "the principal and accrued interest" — printed beside a ₦60,000 guarantee on a
    /// ₦12.9m facility (CRMSQA#2), a contractual claim the security cannot support.
    /// </summary>
    private static string DescribeSecurity(RhshfCollateral collateral, decimal approvedAmount) => collateral.Type switch
    {
        RhshfCollateralType.BankGuarantee =>
            $"Bank guarantee{Named(collateral.GuarantorBankName)}{Valued(collateral.GuaranteeAmount)}"
            + GuaranteeCoverage(collateral.GuaranteeAmount, approvedAmount) + ".",
        RhshfCollateralType.NirsalCrg =>
            $"NIRSAL Credit Risk Guarantee{Covering(collateral.CrgCoveragePercentage)}"
            + $"{Referenced(collateral.ReferenceNumber)}.",
        RhshfCollateralType.LegalMortgage =>
            $"Legal mortgage over {collateral.PropertyDescription ?? "the property recorded on this facility"}"
            + $"{Valued(collateral.PropertyValue)}.",
        _ => "Security as recorded on this facility.",
    };

    private static string GuaranteeCoverage(decimal? amount, decimal approvedAmount) =>
        amount is not { } guaranteed || approvedAmount <= 0m ? ""
        : guaranteed >= approvedAmount ? ", covering the principal of the facility"
        : $", covering {guaranteed / approvedAmount * 100m:0.##}% of the facility amount";

    private static string Named(string? name) => string.IsNullOrWhiteSpace(name) ? "" : $" from {name.Trim()}";
    private static string Valued(decimal? amount) => amount is null ? "" : $" for NGN {amount:N2}";
    private static string Covering(decimal? percent) => percent is null ? "" : $" covering {percent:0.##}% of the facility";
    private static string Referenced(string? reference) =>
        string.IsNullOrWhiteSpace(reference) ? "" : $" (reference {reference.Trim()})";

}

/// <summary>
/// The offer document payload, plus anything the caller needs to act on afterwards.
/// <para>
/// The suppressed fees travel with the data rather than being left to a log line: the letter and
/// the booking both leave them out, but the product is still misconfigured, and fixing it is a
/// thing a person has to do.
/// </para>
/// </summary>
public record RhshfOfferDocumentBuild(
    RhshfOfferDocumentData Data,
    IReadOnlyList<string> SuppressedProductFees);
