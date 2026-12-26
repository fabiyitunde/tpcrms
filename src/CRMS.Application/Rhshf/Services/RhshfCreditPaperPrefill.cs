using System.Globalization;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Application.Rhshf.Services;

/// <summary>Everything the credit paper is prefilled from: the same section DTOs the case tabs and the
/// Loan Pack show, so the paper starts from the figures the officer has already seen.</summary>
public sealed record RhshfCreditPaperSources(
    RhshfCaseWorkspaceDto Workspace,
    RhshfDirectorsDto? Directors,
    IReadOnlyList<RhshfBureauReportDto> Bureau,
    RhshfFinancialAppraisalDto? Appraisal,
    /// <summary>The saved appraisal's own inputs and limits, to lay out its cash flow, P&amp;L and
    /// sensitivity. Null until an appraisal on the bank's model is saved.</summary>
    RhshfBankModelInputs? ModelInputs,
    RhshfBankModelLimits? ModelLimits,
    RhshfAccountsAnalysisDto? Accounts,
    RhshfLoanRecommendationViewDto? Recommendation,
    IReadOnlyList<RhshfCollateralDto> Collateral,
    IReadOnlyList<RhshfGuarantorDto> Guarantors,
    RhshfAdvisoryDto? Advisory,
    RhshfProductTerms? Terms,
    string? TermsError,
    /// <summary>Why the saved appraisal no longer tests the loan as it stands (a changed amount, tenor
    /// or interest); null when it does. Its figures are still shown, with this said beside them.</summary>
    string? AppraisalProblem = null);

/// <summary>
/// Builds the credit paper as the CRMS would fill it today. Pure: the same sources always give the
/// same paper, so a saved paper can be compared with a fresh one to see what changed underneath it
/// (<see cref="RhshfCreditPaperComparer"/>).
/// <para>
/// Starter texts state only what the CRMS holds. Where the CRMS holds nothing (the project narrative,
/// management experience, the off-take arrangement) the section is left for the officer.
/// </para>
/// </summary>
public static class RhshfCreditPaperPrefill
{
    public static RhshfCreditPaperContent Build(RhshfCreditPaperSources src)
    {
        var b = new Builder(src);
        var sections = S.All.Select(d => b.Section(d.Key)).ToList();
        return new RhshfCreditPaperContent(RhshfCreditPaperContent.CurrentSchema, sections);
    }

    private sealed class Builder
    {
        private readonly RhshfCreditPaperSources _s;
        private readonly RhshfCaseWorkspaceDto _ws;
        private readonly RhshfBankModelResult? _model;
        private readonly RhshfRecommendationBreakdown? _breakdown;
        private readonly string _cur;

        public Builder(RhshfCreditPaperSources s)
        {
            _s = s;
            _ws = s.Workspace;
            _cur = string.IsNullOrWhiteSpace(_ws.Currency) ? "NGN" : _ws.Currency;
            _model = s.ModelInputs is { } i && s.ModelLimits is { } l ? RhshfViabilityCalculator.ComputeBankModel(i, l) : null;
            _breakdown = s.Recommendation?.Current?.Breakdown ?? s.Recommendation?.AsSent;
        }

        private RhshfAppraisalReportDto? Report => _s.Appraisal?.Report;
        private IReadOnlyList<RhshfFarmPlanDto> Plans => _s.Appraisal?.FarmPlans ?? [];
        private decimal Loan => _ws.AmountUnderReview;
        private string Crops => Plans.Count == 0 ? "crops" : JoinWords(Plans.Select(p => p.Crop).Distinct());
        private decimal Hectares => Plans.Sum(p => p.Hectares);

        public RhshfPaperSection Section(string key) => key switch
        {
            S.Cover => Cover(),
            S.Summary => Summary(),
            S.Company => Company(),
            S.Shareholding => Shareholding(),
            S.Management => Management(),
            S.Promoter => Promoter(),
            S.Bureau => Bureau(),
            S.Terms => Terms(),
            S.Collateral => Collateral(),
            S.BankStatement => BankStatement(),
            S.Accounts => Accounts(),
            S.AccountsComment => AccountsComment(),
            S.Project => Project(),
            S.Suppliers => Suppliers(),
            S.Jobs => Jobs(),
            S.Eop => Eop(),
            S.Revenue => Revenue(),
            S.Schedule => Schedule(),
            S.CashFlow => CashFlow(),
            S.ProfitAndLoss => ProfitAndLoss(),
            S.Viability => Viability(),
            S.Sensitivity => Sensitivity(),
            S.Concerns => Concerns(),
            S.Risks => Risks(),
            S.Environment => Environment(),
            S.Justification => Justification(),
            S.Recommendation => Recommendation(),
            S.Conditions => Conditions(),
            S.SignOff => Make(key, "Filled in when the paper is printed, with the name and date of each person who handled the case: the Credit Officer, the Legal Officer, the Risk Officer, each committee member's vote, and the Final Approver."),
            _ => Make(key, null),
        };

        // ── Sections ─────────────────────────────────────────────────────

        private RhshfPaperSection Cover() => Make(S.Cover, null, Facts("details",
            ("Customer", Crms("case/company", _ws.CompanyName)),
            ("Case reference", Crms("case/reference", _ws.Reference)),
            ("Request type", Text("Input Financing")),
            ("Line of credit", Text("Renewed Hope Smallholder Support and Value Chain Fund (RH-SHF)")),
            ("Programme / session", Crms("case/session", JoinNonBlank(" / ", _ws.ProgrammeName, _ws.SessionName))),
            ("Season", Crms("case/season", RhshfSeasonReader.Label(_ws.Season))),
            ("Amount", Crms("loan/amount", Money(Loan))),
            ("Supervised by", Text(""))));

        private RhshfPaperSection Summary()
        {
            var farmers = _ws.FarmersFinanced;
            var text = $"This paper presents a request for an input-financing facility of {_cur} {Loan:N2} for {_ws.CompanyName} "
                + $"(RC {_ws.RcNumber}), a Farmers' Aggregation Company in {Place()}, under the Renewed Hope Smallholder Support "
                + "and Value Chain Fund (RH-SHF).";
            if (farmers is { } f || Hectares > 0)
                text += $" The facility finances inputs for {(farmers is { } n ? $"{n:N0} farmers " : "")}"
                    + $"{(Hectares > 0 ? $"cultivating {Hectares:N2} hectares of {Crops} " : "")}in the {SeasonWords()}.";
            if (_breakdown is { IsReduced: true } r)
                text += $"\n\nThe FAC's EOPs came to {_cur} {r.OriginalLoanAmount:N2}. On review the facility was reduced to {_cur} {r.RecommendedLoanAmount:N2}"
                    + (string.IsNullOrWhiteSpace(_s.Recommendation?.Current?.Rationale) ? "." : $": {_s.Recommendation!.Current!.Rationale.Trim()}");
            return Make(S.Summary, text);
        }

        private RhshfPaperSection Company()
        {
            var d = _s.Directors;
            return Make(S.Company, null, Facts("details",
                ("Name of company", Crms("company/name", _ws.CompanyName)),
                ("RC number", Crms("company/rc", _ws.RcNumber)),
                ("Date of registration", Crms("company/registered", d?.CacRegistrationDate ?? "")),
                ("Entity type", Crms("company/entity", d?.CacEntityType ?? "")),
                ("CAC status", Crms("company/status", d?.CacStatus ?? "")),
                ("Nature of business", Crms("company/business", d?.CacNatureOfBusiness ?? "")),
                ("Share capital", Crms("company/capital", d?.CacShareCapital is { } c ? Money(c) : "")),
                ("Registered address", Crms("company/address", JoinNonBlank(", ", d?.CacAddress, d?.CacCity, d?.CacState))),
                ("TIN", Crms("company/tin", _ws.Tin ?? "")),
                ("BOA account", Crms("company/account", _ws.BoaAccountNumber)),
                ("Location of the project", Crms("company/location", Place()))));
        }

        private RhshfPaperSection Shareholding()
        {
            var directors = _s.Directors?.Directors ?? [];
            var rows = directors.Select(d => Row($"director/{d.Id}",
                Crms($"director/{d.Id}/name", d.FullName),
                Crms($"director/{d.Id}/role", JoinNonBlank(", ", d.IsChairman ? "Chairman" : null, d.AffiliateType, d.Occupation)),
                Crms($"director/{d.Id}/shares", d.NumSharesAllotted is { } n ? n.ToString("N0", Inv) : ""),
                Crms($"director/{d.Id}/sharetype", d.TypeOfShares ?? ""),
                Crms($"director/{d.Id}/percent", d.ShareholdingPercent is { } p ? $"{p:0.##}%" : ""))).ToList();
            var total = directors.Sum(d => d.ShareholdingPercent ?? 0m);
            var text = directors.Count == 0 ? null
                : total is > 0 and not 100m ? $"The shareholdings recorded add up to {total:0.##}%, not 100%." : null;
            return Make(S.Shareholding, text,
                Table("holders", null, ["Name", "Role", "Shares", "Type of shares", "% held"], rows, fromCrms: true));
        }

        private RhshfPaperSection Management()
        {
            var staff = _s.Directors?.ManagementStaff ?? [];
            var rows = staff.Select(m => Row($"staff/{m.Id}",
                Crms($"staff/{m.Id}/name", m.FullName),
                Crms($"staff/{m.Id}/position", m.Position),
                Text(""))).ToList();
            return Make(S.Management, null,
                Table("team", null, ["Name", "Position", "Profile and responsibility"], rows, fromCrms: true));
        }

        private RhshfPaperSection Promoter()
        {
            var director = _s.Directors?.Directors.FirstOrDefault(d => d.IsChiefPromoter);
            var staff = _s.Directors?.ManagementStaff?.FirstOrDefault(m => m.IsChiefPromoter);
            if (director is null && staff is null)
                return Make(S.Promoter, "No chief promoter has been named on the case.");
            return Make(S.Promoter, null, Facts("details",
                ("Name", Crms("promoter/name", director?.FullName ?? staff!.FullName)),
                ("Position", Crms("promoter/position", staff?.Position ?? director?.Occupation ?? "")),
                ("Shareholding", Crms("promoter/percent", director?.ShareholdingPercent is { } p ? $"{p:0.##}%" : "")),
                ("BVN", Crms("promoter/bvn", director?.BvnMasked ?? "")),
                ("Telephone", Crms("promoter/phone", director?.PhoneNumber ?? staff?.PhoneNumber ?? "")),
                ("Email", Crms("promoter/email", director?.Email ?? staff?.Email ?? ""))));
        }

        private RhshfPaperSection Bureau()
        {
            var reports = _s.Bureau;
            var rows = reports.Select(r => Row($"bureau/{r.Id}",
                Crms($"bureau/{r.Id}/subject", r.SubjectName),
                Crms($"bureau/{r.Id}/type", SubjectLabel(r.SubjectType)),
                Crms($"bureau/{r.Id}/status", r.Status),
                Crms($"bureau/{r.Id}/score", JoinNonBlank(" ", r.CreditScore?.ToString(Inv), r.ScoreGrade is { } g ? $"({g})" : null)),
                Crms($"bureau/{r.Id}/active", r.ActiveLoans.ToString(Inv)),
                Crms($"bureau/{r.Id}/outstanding", Amount(r.TotalOutstanding)),
                Crms($"bureau/{r.Id}/overdue", Amount(r.TotalOverdue)),
                Crms($"bureau/{r.Id}/delinquent", r.DelinquentFacilities.ToString(Inv)),
                Crms($"bureau/{r.Id}/legal", r.HasLegalActions ? "Yes" : "No"),
                Crms($"bureau/{r.Id}/date", r.CreatedAt.ToString("dd MMM yyyy", Inv)))).ToList();

            // Only a completed search says anything about a subject's facilities. "Not found" is the
            // bureau holding no record, and a failed search says nothing at all, so each is stated as
            // what it is rather than counted as a clean result.
            string? text = null;
            if (reports.Count > 0)
            {
                var completed = reports.Where(r => r.Status == "Completed").ToList();
                var delinquent = completed.Where(r => r.DelinquentFacilities > 0 || r.TotalOverdue > 0).ToList();
                var notFound = reports.Where(r => r.Status == "NotFound").ToList();
                var failed = reports.Where(r => r.Status is not ("Completed" or "NotFound")).ToList();
                var parts = new List<string>();
                if (delinquent.Count > 0)
                    parts.Add($"{JoinWords(delinquent.Select(r => r.SubjectName))} {(delinquent.Count == 1 ? "has" : "have")} delinquent or overdue facilities on the credit bureau.");
                else if (completed.Count > 0)
                    parts.Add($"{(completed.Count == 1 ? completed[0].SubjectName + " has" : $"None of the {completed.Count} subjects with a bureau report has")} "
                        + $"{(completed.Count == 1 ? "no" : "a")} delinquent or overdue facility.");
                if (notFound.Count > 0)
                    parts.Add($"The bureau holds no credit record for {JoinWords(notFound.Select(r => r.SubjectName))}.");
                if (failed.Count > 0)
                    parts.Add($"The search on {JoinWords(failed.Select(r => r.SubjectName))} did not complete ({string.Join(", ", failed.Select(r => r.Status).Distinct())}), "
                        + $"so {(failed.Count == 1 ? "that subject has" : "those subjects have")} not been checked.");
                text = string.Join(" ", parts);
            }
            return Make(S.Bureau, text, Table("reports", null,
                ["Subject", "Type", "Result", "Score", "Active loans", $"Outstanding ({_cur})", $"Overdue ({_cur})",
                 "Delinquent facilities", "Legal action", "Searched"], rows, fromCrms: true));
        }

        private RhshfPaperSection Terms()
        {
            var t = _s.Terms;
            return Make(S.Terms, t is null && _s.TermsError is { } e ? $"The loan's terms could not be read from core banking: {e}" : null,
                Facts("terms",
                    ("Facility type", Text("Input financing under RH-SHF")),
                    ("Amount", Crms("loan/amount", Money(Loan))),
                    ("Purpose", Crms("terms/purpose", $"Inputs for {Crops} production in the {SeasonWords()}")),
                    ("Tenor and repayment", Crms("terms/tenor", t?.Plan.Describe() ?? Report?.RepaymentTerms ?? "")),
                    ("Interest rate", Crms("terms/rate", t is null ? "" : $"{t.AnnualRatePercent:0.##}% per annum ({InterestMethod(t)})")),
                    ("Fees", Crms("terms/fees", t is null ? "" : Fees(t))),
                    ("Security", Crms("terms/security", SecuritySummary())),
                    ("Repayment source", Text("Proceeds from the sale of the harvest through the FAC's off-take arrangement")),
                    ("Early repayment", Crms("terms/early", t?.Plan.EarlyRepaymentNote() ?? ""))));
        }

        private RhshfPaperSection Collateral()
        {
            var rows = _s.Collateral.Select(c => Row($"collateral/{c.Id}",
                Crms($"collateral/{c.Id}/type", CollateralType(c.Type)),
                Crms($"collateral/{c.Id}/detail", c.Type switch
                {
                    RhshfCollateralType.BankGuarantee => JoinNonBlank(", ", c.GuarantorBankName, c.IsUnconditional == true ? "unconditional" : null),
                    RhshfCollateralType.NirsalCrg => c.CrgCoveragePercentage is { } p ? $"{p:0.##}% cover" : "",
                    _ => c.PropertyDescription ?? "",
                }),
                Crms($"collateral/{c.Id}/ref", c.TitleReferenceNumber ?? c.ReferenceNumber ?? ""),
                Crms($"collateral/{c.Id}/value", c.Type == RhshfCollateralType.BankGuarantee ? Amount(c.GuaranteeAmount) : Amount(c.PropertyValue)),
                Crms($"collateral/{c.Id}/omv", Amount(c.Valuation?.OpenMarketValue)),
                Crms($"collateral/{c.Id}/fsv", Amount(c.Valuation?.ForcedSaleValue)),
                Crms($"collateral/{c.Id}/accepted", c.Valuation is { } v ? $"{Amount(v.AcceptedValue)} ({v.AcceptedPercentOfForcedSale:0.##}% of FSV)" : ""),
                Crms($"collateral/{c.Id}/owner", c.Valuation is { } o ? JoinNonBlank(" - ", o.RegisteredOwnerName, o.RegisteredOwnerRelationship) : ""),
                Crms($"collateral/{c.Id}/perfection", c.PerfectionStatus?.ToString() ?? "Not yet confirmed by Legal"))).ToList();

            var guarantors = _s.Guarantors.Select(g => Row($"guarantor/{g.Id}",
                Crms($"guarantor/{g.Id}/name", g.FullName),
                Crms($"guarantor/{g.Id}/type", g.GuarantorType.ToString()),
                Crms($"guarantor/{g.Id}/relationship", g.RelationshipDisplay ?? ""),
                Crms($"guarantor/{g.Id}/amount", Amount(g.GuaranteeAmount)))).ToList();

            string? text = null;
            var counted = _s.Collateral.Sum(SecuredValue);
            if (counted > 0)
                text = $"The security counted is {_cur} {counted:N2} against a facility of {_cur} {Loan:N2}, a cover of {counted / Loan * 100m:N0}%.";

            return Make(S.Collateral, text,
                Table("instruments", "Security instruments",
                    ["Type", "Description", "Reference", $"Declared value ({_cur})", $"Open market value ({_cur})",
                     $"Forced sale value ({_cur})", $"Accepted value ({_cur})", "Registered owner", "Perfection"], rows, fromCrms: true),
                Table("guarantors", "Guarantors", ["Name", "Type", "Relationship", $"Guarantee ({_cur})"], guarantors, fromCrms: true));
        }

        // The live statement is pulled when the officer asks for it (it changes daily), so only the
        // BOA account is filled here.
        private RhshfPaperSection BankStatement() => Make(S.BankStatement, null, Table("statements", null,
            ["Bank", "Account", "Period", $"Opening balance ({_cur})", $"Total credits ({_cur})", $"Total debits ({_cur})", $"Closing balance ({_cur})"],
            [Row("boa", Text("Bank of Agriculture"), Crms("company/account", _ws.BoaAccountNumber), Text(""), Text(""), Text(""), Text(""), Text(""))]));

        private RhshfPaperSection Accounts()
        {
            var a = _s.Accounts;
            if (a is null || a.Years.Count == 0)
                return Make(S.Accounts, "No audited financial statements have been captured on the case.");

            var rows = a.Years.OrderBy(y => y.Year.FinancialYear).Select(y =>
            {
                var k = $"accounts/{y.Year.FinancialYear}";
                var v = y.Year;
                return Row(k,
                    Crms($"{k}/year", JoinNonBlank(" ", v.FinancialYear.ToString(Inv), v.YearEndDate is { } e ? $"({e})" : null)),
                    Crms($"{k}/status", y.Status),
                    Crms($"{k}/turnover", Amount(v.Turnover)),
                    Crms($"{k}/pbt", Amount(v.ProfitBeforeTax)),
                    Crms($"{k}/pat", Amount(v.ProfitAfterTax)),
                    Crms($"{k}/assets", Amount(v.TotalAssets)),
                    Crms($"{k}/liabilities", Amount(v.TotalLiabilities)),
                    Crms($"{k}/networth", Amount(v.NetWorth)),
                    Crms($"{k}/current", Ratio(v.CurrentRatio)),
                    Crms($"{k}/quick", Ratio(v.QuickRatio)),
                    Crms($"{k}/margin", Pct(v.NetMarginPercent)),
                    Crms($"{k}/gearing", Ratio(v.Gearing)),
                    Crms($"{k}/growth", Pct(y.TurnoverGrowthPercent)));
            }).ToList();

            var tables = new List<RhshfPaperTable>
            {
                Table("years", null,
                    ["Year", "Status", $"Turnover ({_cur})", $"Profit before tax ({_cur})", $"Profit after tax ({_cur})",
                     $"Total assets ({_cur})", $"Total liabilities ({_cur})", $"Net worth ({_cur})", "Current ratio", "Quick ratio",
                     "Net margin", "Gearing", "Turnover growth"], rows, fromCrms: true),
            };
            if (a.ProForma is { } pf)
                tables.Add(Facts("proforma",
                    ("Requested loan", Crms("accounts/proforma/loan", Money(pf.Loan))),
                    ("Based on", Crms("accounts/proforma/basis", $"FY{a.ProFormaYear} accounts; {a.RequestedLoanBasis}")),
                    ("Total liabilities with the loan", Crms("accounts/proforma/liabilities", Amount(pf.TotalLiabilities))),
                    ("Total debt with the loan", Crms("accounts/proforma/debt", Amount(pf.TotalDebt))),
                    ("Net worth", Crms("accounts/proforma/networth", Amount(pf.NetWorth))),
                    ("Gearing with the loan", Crms("accounts/proforma/gearing",
                        $"{Ratio(pf.Gearing)}{(a.ProFormaGearingPasses is { } ok ? ok ? " (within the limit)" : " (over the limit)" : "")}"))) with { Title = "Pro forma on the requested loan" });

            return Make(S.Accounts, null, tables.ToArray());
        }

        private RhshfPaperSection AccountsComment()
        {
            var a = _s.Accounts;
            var years = a?.Years.OrderBy(y => y.Year.FinancialYear).ToList() ?? [];
            if (a is null || years.Count == 0) return Make(S.AccountsComment, null);

            var latest = years[^1];
            var parts = new List<string>();
            if (years.Count > 1 && years[^2].Year.Turnover is { } before && latest.Year.Turnover is { } after)
                parts.Add($"Turnover moved from {_cur} {before:N0} in FY{years[^2].Year.FinancialYear} to {_cur} {after:N0} in FY{latest.Year.FinancialYear}"
                    + (latest.TurnoverGrowthPercent is { } g ? $", a change of {g:N1}%." : "."));
            else if (latest.Year.Turnover is { } t)
                parts.Add($"Turnover for FY{latest.Year.FinancialYear} was {_cur} {t:N0}.");

            var m = a.PassMarks;
            var y = latest.Year;
            if (y.CurrentRatio is { } cr)
                parts.Add($"The current ratio is {cr:N2} against a minimum of {m.MinCurrentRatio:N2}, and the quick ratio {Ratio(y.QuickRatio)} against {m.MinQuickRatio:N2}.");
            if (y.NetMarginPercent is { } nm)
                parts.Add($"The net margin is {nm:N1}%.");
            if (y.Gearing is { } gr)
                parts.Add($"Gearing is {gr:N2} against a maximum of {m.MaxGearing:N2}"
                    + (a.ProForma?.Gearing is { } pg ? $"; with the requested loan it would be {pg:N2}." : "."));
            var gaps = latest.VerificationGaps;
            if (gaps.Count > 0)
                parts.Add($"Open points on the FY{y.FinancialYear} accounts: {string.Join("; ", gaps)}.");

            return Make(S.AccountsComment, string.Join(" ", parts));
        }

        private RhshfPaperSection Project()
        {
            var text = Plans.Count == 0 ? null
                : $"The project is the production of {Crops} on {Hectares:N2} hectares"
                  + (_ws.FarmersFinanced is { } f ? $" by {f:N0} farmers" : "")
                  + $" in {Place()} during the {SeasonWords()}. The Bank finances the inputs listed under Economics of Production; "
                  + "the FAC and its farmers carry the field costs and overheads.";
            var rows = Plans.Select(p => Row($"plan/{p.Id}",
                Crms($"plan/{p.Id}/crop", p.Crop),
                Crms($"plan/{p.Id}/ha", p.Hectares.ToString("N2", Inv)),
                Crms($"plan/{p.Id}/yield", p.ExpectedYieldKgPerHectare.ToString("N0", Inv)),
                Crms($"plan/{p.Id}/price", p.ExpectedPricePerKg.ToString("N2", Inv)))).ToList();
            return Make(S.Project, text,
                Table("plans", "Production programme", ["Crop", "Hectares", "Expected yield (kg/ha)", $"Expected price ({_cur}/kg)"], rows, fromCrms: true));
        }

        private RhshfPaperSection Suppliers()
        {
            var lines = (_breakdown?.Eops ?? []).Where(e => !e.Excluded).SelectMany(e => e.Lines).Where(l => !l.Excluded && l.Amount > 0);
            var rows = lines
                .GroupBy(l => string.IsNullOrWhiteSpace(l.Supplier) ? "Supplier not named" : l.Supplier!.Trim())
                .OrderBy(g => g.Key)
                .Select(g => Row($"supplier/{g.Key.ToLowerInvariant()}",
                    Crms($"supplier/{g.Key.ToLowerInvariant()}/name", g.Key),
                    Crms($"supplier/{g.Key.ToLowerInvariant()}/items", string.Join(", ", g.Select(l => l.Description).Distinct())),
                    Crms($"supplier/{g.Key.ToLowerInvariant()}/amount", Amount(g.Sum(l => l.Amount)))))
                .ToList();
            return Make(S.Suppliers, null,
                Table("suppliers", "Input suppliers", ["Supplier", "Items", $"Amount ({_cur})"], rows, fromCrms: true));
        }

        private RhshfPaperSection Jobs() => Make(S.Jobs,
            _ws.FarmersFinanced is { } f ? $"The facility supports {f:N0} farmers directly." : null,
            Facts("jobs",
                ("Direct (farmers financed)", Crms("jobs/direct", _ws.FarmersFinanced?.ToString("N0", Inv) ?? "")),
                ("Indirect", Text(""))));

        private RhshfPaperSection Eop()
        {
            var tables = new List<RhshfPaperTable>();
            foreach (var e in _breakdown?.Eops ?? [])
            {
                var k = $"eop/{e.Key}";
                var rows = e.Lines.Select(l => Row($"{k}/line/{l.LineId}",
                    Crms($"{k}/line/{l.LineId}/item", l.Description + (l.Excluded ? " (left out)" : "")),
                    Crms($"{k}/line/{l.LineId}/supplier", l.Supplier ?? ""),
                    Crms($"{k}/line/{l.LineId}/qty", l.Quantity is { } q ? Quantity(q, l.Unit, l.PerFarmer) : ""),
                    Crms($"{k}/line/{l.LineId}/amount", Amount(l.Amount)))).ToList();
                rows.AddRange(e.Charges.Select(c => Row($"{k}/charge/{c.Code}",
                    Crms($"{k}/charge/{c.Code}/item", c.Label), Text(""), Text(""),
                    Crms($"{k}/charge/{c.Code}/amount", Amount(c.Amount)))));
                rows.Add(Row($"{k}/total", Text("Loan for this EOP"), Text(""),
                    Crms($"{k}/farmers", e.Farmers is { } f ? $"{f:N0} farmers" : ""), Crms($"{k}/loan", Amount(e.Loan))));
                tables.Add(Table(k, e.Name + (e.Excluded ? " (left out)" : ""), ["Item", "Supplier", "Quantity", $"Amount ({_cur})"], rows, fromCrms: true));
            }

            if (_model is { } r)
                tables.Add(Facts("financing",
                    ("Bank loan (inputs)", Crms("financing/loan", $"{Amount(r.FinancedCost)} ({r.DebtPercent:N1}%)")),
                    ("FAC and farmers' contribution (field costs and overheads)", Crms("financing/equity", $"{Amount(r.BorrowerEquity)} ({r.EquityPercent:N1}%)")),
                    ("Total project cost", Crms("financing/total", Amount(r.ProjectCost)))) with { Title = $"Financing plan ({_cur})" });

            var text = _breakdown is null ? null
                : $"The EOPs below come to {_cur} {_breakdown.RecommendedLoanAmount:N2}"
                  + (_breakdown.IsReduced ? $", reduced on review from {_cur} {_breakdown.OriginalLoanAmount:N2}." : ".");
            return Make(S.Eop, text, tables.ToArray());
        }

        private RhshfPaperSection Revenue()
        {
            var loss = _s.ModelInputs?.AggregationLossPercent ?? 0m;
            var rows = Plans.Select(p =>
            {
                var gross = p.Hectares * p.ExpectedYieldKgPerHectare;
                var net = gross * (1m - loss / 100m);
                return Row($"revenue/{p.Id}",
                    Crms($"revenue/{p.Id}/crop", p.Crop),
                    Crms($"revenue/{p.Id}/ha", p.Hectares.ToString("N2", Inv)),
                    Crms($"revenue/{p.Id}/gross", gross.ToString("N0", Inv)),
                    Crms($"revenue/{p.Id}/net", net.ToString("N0", Inv)),
                    Crms($"revenue/{p.Id}/price", p.ExpectedPricePerKg.ToString("N2", Inv)),
                    Crms($"revenue/{p.Id}/revenue", Amount(net * p.ExpectedPricePerKg)));
            }).ToList();
            if (_model is { } r)
                rows.Add(Row("revenue/total", Text("Total"), Crms("revenue/total/ha", r.TotalHectares.ToString("N2", Inv)),
                    Crms("revenue/total/gross", r.GrossOutputKg.ToString("N0", Inv)), Crms("revenue/total/net", r.NetMarketableKg.ToString("N0", Inv)),
                    Text(""), Crms("revenue/total/revenue", Amount(r.GrossRevenue))));
            var text = Plans.Count == 0 ? null : $"Output is taken net of a {loss:0.##}% allowance for losses in aggregation.";
            return Make(S.Revenue, text, Table("revenue", null,
                ["Crop", "Hectares", "Gross output (kg)", "Marketable (kg)", $"Price ({_cur}/kg)", $"Revenue ({_cur})"], rows, fromCrms: true));
        }

        private RhshfPaperSection Schedule()
        {
            if (_s.Terms is not { } t)
                return Make(S.Schedule, $"The repayment schedule could not be worked out: {_s.TermsError ?? "the loan's terms are not known"}.");

            var schedule = t.EstimatedSchedule(Loan);
            var rows = schedule.Select(i => Row($"schedule/{i.Month}",
                Crms($"schedule/{i.Month}/month", $"Month {i.Month}"),
                Crms($"schedule/{i.Month}/principal", Amount(i.Principal)),
                Crms($"schedule/{i.Month}/interest", Amount(i.Interest)),
                Crms($"schedule/{i.Month}/total", Amount(i.Total)))).ToList();
            rows.Add(Row("schedule/total", Text("Total"),
                Crms("schedule/total/principal", Amount(schedule.Sum(i => i.Principal))),
                Crms("schedule/total/interest", Amount(schedule.Sum(i => i.Interest))),
                Crms("schedule/total/total", Amount(schedule.Sum(i => i.Total)))));
            var text = $"{t.Plan.Describe()}, at {t.AnnualRatePercent:0.##}% per annum ({InterestMethod(t)}). "
                + "The interest for the months of grace is collected with the first instalment. "
                + "Core banking works out the final figures from the disbursement date, so they may differ by a few days' interest."
                + (t.Plan.EarlyRepaymentNote() is { } early ? " " + early : "");
            return Make(S.Schedule, text, Table("instalments", null,
                ["Month", $"Principal ({_cur})", $"Interest ({_cur})", $"Total ({_cur})"], rows, fromCrms: true));
        }

        private RhshfPaperSection CashFlow()
        {
            if (_model is not { } r) return NoAppraisal(S.CashFlow);
            var cf = RhshfAppraisalProjections.CashFlow(r);
            return Make(S.CashFlow, Financial(null), Facts("cashflow",
                ("Revenue from sales", Crms("cashflow/revenue", Amount(cf.RevenueFromSales))),
                ("Bank loan", Crms("cashflow/loan", Amount(cf.LoanProceeds))),
                ("FAC and farmers' contribution", Crms("cashflow/equity", Amount(cf.BorrowerContribution))),
                ("Total inflows", Crms("cashflow/inflows", Amount(cf.TotalInflows))),
                ("Inputs financed", Crms("cashflow/inputs", Amount(cf.FinancedInputs))),
                ("Field costs", Crms("cashflow/field", Amount(cf.FieldCosts))),
                ("Overheads", Crms("cashflow/overheads", Amount(cf.Overheads))),
                ("Bank charges on sales", Crms("cashflow/charges", Amount(cf.BankCharges))),
                ("Principal repayment", Crms("cashflow/principal", Amount(cf.PrincipalRepayment))),
                ("Interest", Crms("cashflow/interest", Amount(cf.InterestPayment))),
                ("Total outflows", Crms("cashflow/outflows", Amount(cf.TotalOutflows))),
                ("Net cash balance", Crms("cashflow/net", Amount(cf.NetCashBalance)))) with { Title = $"Single season ({_cur})" });
        }

        private RhshfPaperSection ProfitAndLoss()
        {
            if (_model is not { } r) return NoAppraisal(S.ProfitAndLoss);
            var pl = RhshfAppraisalProjections.ProfitAndLoss(r);
            return Make(S.ProfitAndLoss, Financial(null), Facts("pnl",
                ("Revenue from sales", Crms("pnl/revenue", Amount(pl.Revenue))),
                ("Direct costs (inputs and field costs)", Crms("pnl/direct", Amount(pl.DirectCost))),
                ("Gross profit", Crms("pnl/gross", Amount(pl.GrossProfit))),
                ("Overheads", Crms("pnl/overheads", Amount(pl.Overheads))),
                ("Interest on the loan", Crms("pnl/interest", Amount(pl.Interest))),
                ("Bank charges on sales", Crms("pnl/charges", Amount(pl.BankCharges))),
                ("Net profit", Crms("pnl/net", Amount(pl.NetProfit))),
                ("Return on sales", Crms("pnl/ros", Pct(pl.ReturnOnSalesPercent))),
                ("Return on capital employed (on total project cost)", Crms("pnl/roce", Pct(pl.ReturnOnCapitalEmployedPercent))),
                ("Return on equity (on the FAC's contribution)", Crms("pnl/roe", Pct(pl.ReturnOnEquityPercent)))) with { Title = $"Single season ({_cur})" });
        }

        private RhshfPaperSection Viability()
        {
            if (_model is not { } r || _s.ModelLimits is not { } limits) return NoAppraisal(S.Viability);
            var gates = r.Gates(limits, _cur).Select((g, i) => Row($"gate/{i}",
                Crms($"gate/{i}/name", g.Name), Crms($"gate/{i}/actual", g.Actual),
                Crms($"gate/{i}/benchmark", g.Benchmark), Crms($"gate/{i}/result", g.Pass ? "COMPLIANT" : "BREACH"))).ToList();
            var text = Report?.VerdictNarrative(_ws.CompanyName, _cur);
            return Make(S.Viability, Financial(text),
                Table("criteria", "Risk acceptance criteria", ["Criterion", "Result", "Benchmark", "Status"], gates),
                Facts("figures",
                    ("Net present value", Crms("viability/npv", $"{_cur} {r.Npv:N2} at {limits.HurdleRatePercent:0.##}%")),
                    ("Benefit-cost ratio", Crms("viability/bcr", r.Bcr.ToString("N2", Inv))),
                    ("Internal rate of return", Crms("viability/irr", r.Irr is { } irr ? $"{irr * 100m:N1}%" : "Not computable")),
                    ("Debt service coverage", Crms("viability/dscr", $"{r.Dscr:N2}x")),
                    ("Sales cover the repayment", Crms("viability/coverage", $"{r.RevenueCoverage:N2} times")),
                    ("Suggested outcome", Crms("viability/verdict", RhshfAppraisalNarrative.Headline(r.Verdict)))) with { Title = "Supporting figures" });
        }

        private RhshfPaperSection Sensitivity()
        {
            if (_s.ModelInputs is not { } input || _s.ModelLimits is not { } limits) return NoAppraisal(S.Sensitivity);
            var rows = RhshfAppraisalProjections.Sensitivity(input, limits).Select((x, i) => Row($"sensitivity/{i}",
                Crms($"sensitivity/{i}/name", x.Scenario.Name),
                Crms($"sensitivity/{i}/basis", $"Yield {x.Scenario.YieldPercent:0.##}%, price {x.Scenario.PricePercent:0.##}%"),
                Crms($"sensitivity/{i}/revenue", Amount(x.GrossRevenue)),
                Crms($"sensitivity/{i}/profit", Amount(x.NetProfit)),
                Crms($"sensitivity/{i}/dscr", $"{x.Dscr:N2}x"),
                Crms($"sensitivity/{i}/verdict", RhshfAppraisalNarrative.Headline(x.Verdict)))).ToList();
            return Make(S.Sensitivity, Financial("Each scenario re-runs the appraisal with every crop's yield and price reduced as shown; the loan, its interest, the field costs and the overheads stay as planned."),
                Table("scenarios", null, ["Scenario", "Assumption", $"Revenue ({_cur})", $"Net profit ({_cur})", "DSCR", "Outcome"], rows));
        }

        private RhshfPaperSection Concerns()
        {
            var items = new List<string>();
            if (_model is { } r && _s.ModelLimits is { } limits)
                items.AddRange(r.Gates(limits, _cur).Where(g => !g.Pass).Select(g => Capitalise(g.Failure) + "."));
            if (_s.Advisory is { Status: "Completed" } a)
                items.AddRange(a.RedFlags.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()));
            if (_s.Collateral.Count == 0 && _s.Guarantors.Count == 0)
                items.Add("No security or guarantee has been declared on the case.");
            return Make(S.Concerns, items.Count == 0 ? null : string.Join("\n", items.Distinct().Select(i => "- " + i)));
        }

        private RhshfPaperSection Risks()
        {
            (string Risk, string Impact, string Probability, string Mitigant)[] defaults =
            [
                ("Production risk", "High", "Medium", "Approved inputs, extension services, crop insurance and field monitoring."),
                ("Market and off-take risk", "High", "Medium", "Executed off-take agreement, conservative prices and sales proceeds paid into the BOA account."),
                ("Default risk", "High", "Medium", "Security and guarantees as recorded, and repayment from sales proceeds before release to the FAC."),
                ("Input diversion", "High", "Medium", "Inputs paid for directly to approved suppliers, with delivery notes and farmer-level distribution records."),
                ("Theft and pilferage", "Medium", "Low", "Secured storage and supervised distribution."),
                ("Governance and management", "Medium", "Medium", "Management profiles, implementation responsibilities and regular reporting to the Bank."),
                ("Monitoring", "High", "Medium", "BOA monitoring visits, geotagged farms and utilisation reports."),
                ("Industry and policy", "Medium", "Low", "Government policy currently supports the programme."),
            ];
            var rows = defaults.Select((d, i) => Row($"risk/{i}", Text(d.Risk), Text(d.Impact), Text(d.Probability), Text(d.Mitigant))).ToList();
            var text = _s.Advisory is { Status: "Completed", KeyRisks: { Length: > 0 } risks } ? $"Key risks from the credit advisory: {risks.Trim()}" : null;
            return Make(S.Risks, text, Table("risks", null, ["Risk", "Impact", "Probability", "Mitigant"], rows));
        }

        private RhshfPaperSection Environment() => Make(S.Environment,
            $"The project is the seasonal cultivation of {Crops} on existing farmland with approved inputs. No adverse environmental "
            + "impact is expected, provided agrochemicals are applied as the extension service advises.");

        private RhshfPaperSection Justification()
        {
            var parts = new List<string>();
            if (_ws.FarmersFinanced is { } f)
                parts.Add($"The facility supports {f:N0} smallholder farmers in {Place()} and adds to domestic {Crops} production, in line with the RH-SHF objectives.");
            if (_model is { } r && _s.ModelLimits is { } limits)
                parts.Add($"On the appraisal the project's net present value at {limits.HurdleRatePercent:0.##}% is {_cur} {r.Npv:N2}, its benefit-cost ratio is {r.Bcr:N2}"
                    + (r.Irr is { } irr ? $" and its internal rate of return {irr * 100m:N1}%" : "")
                    + $"; sales are projected to cover the repayment {r.RevenueCoverage:N1} times.");
            return Make(S.Justification, parts.Count == 0 ? null : string.Join(" ", parts));
        }

        // "Recommended" only when the Credit Officer recommended Pass on the appraisal; otherwise the
        // paper presents the facility without claiming a recommendation nobody made.
        private RhshfPaperSection Recommendation()
        {
            var t = _s.Terms;
            var recommended = Report?.CreditOfficerRecommendation == RhshfCreditRecommendation.Pass;
            return Make(S.Recommendation,
                recommended
                    ? $"In view of the above, a facility of {_cur} {Loan:N2} for {_ws.CompanyName} is recommended for Management's consideration on the following terms."
                    : $"A facility of {_cur} {Loan:N2} for {_ws.CompanyName} is presented for Management's consideration on the following terms."
                      + (Report is null ? "" : " The Credit Officer did not recommend it on the credit appraisal."),
                Facts("terms",
                    ("Loan amount", Crms("loan/amount", Money(Loan))),
                    ("Tenor and repayment", Crms("terms/tenor", t?.Plan.Describe() ?? Report?.RepaymentTerms ?? "")),
                    ("Interest rate", Crms("terms/rate", t is null ? "" : $"{t.AnnualRatePercent:0.##}% per annum ({InterestMethod(t)})")),
                    ("Fees", Crms("terms/fees", t is null ? "" : Fees(t))),
                    ("Security", Crms("terms/security", SecuritySummary()))));
        }

        private RhshfPaperSection Conditions()
        {
            var items = new List<string> { "Completion of the legal documentation of the security." };
            if (_s.Collateral.Any(c => c.Type == RhshfCollateralType.BankGuarantee))
                items.Add("Receipt of the original bank guarantee, for the approved amount.");
            items.AddRange(
            [
                "Crop insurance in place for the financed inputs.",
                "Payment of the fees due before disbursement.",
                "An executed off-take agreement.",
                "Inputs paid for directly to the approved suppliers.",
            ]);
            var rows = items.Select((c, i) => Row($"condition/{i}", Text(c))).ToList();
            return Make(S.Conditions, null, Table("conditions", null, ["Condition"], rows));
        }

        // ── Pieces ───────────────────────────────────────────────────────

        /// <summary>A financial section's starter text, led by the reason the saved appraisal is out of
        /// date when it is, so its figures are never read as the loan's without that warning.</summary>
        private string? Financial(string? text) => _s.AppraisalProblem is { } problem
            ? $"These figures come from a credit appraisal that is out of date. {problem}" + (text is null ? "" : "\n\n" + text)
            : text;

        private static string SubjectLabel(string partyType) => partyType switch
        {
            "RhshfCompany" => "Company",
            "RhshfDirector" => "Director",
            "RhshfGuarantor" => "Guarantor",
            _ => partyType.StartsWith("Rhshf", StringComparison.Ordinal) ? partyType["Rhshf".Length..] : partyType,
        };

        /// <summary>"10 Kg per farmer". The portal sometimes sends the unit as "Per Farmer" itself, which
        /// is not repeated.</summary>
        private static string Quantity(decimal quantity, string? unit, bool perFarmer)
        {
            var text = quantity.ToString("0.##", Inv) + (string.IsNullOrWhiteSpace(unit) ? "" : " " + unit.Trim());
            return perFarmer && !text.Contains("farmer", StringComparison.OrdinalIgnoreCase) ? text + " per farmer" : text;
        }

        private RhshfPaperSection NoAppraisal(string key) =>
            Make(key, "The credit appraisal has not been saved yet. Save it on the Credit Appraisal tab, then refresh this section.");

        private string Place() => JoinNonBlank(", ", _ws.Lga, string.IsNullOrWhiteSpace(_ws.State) ? null : $"{_ws.State} State");

        private string SeasonWords() => _ws.Season switch
        {
            RhshfSeason.Dry => "dry season",
            RhshfSeason.Wet => "wet season",
            _ => "season",
        };

        private string SecuritySummary()
        {
            var parts = _s.Collateral.Select(c => c.Type switch
            {
                RhshfCollateralType.BankGuarantee => $"Bank guarantee from {c.GuarantorBankName} for {_cur} {c.GuaranteeAmount:N2}",
                RhshfCollateralType.NirsalCrg => $"NIRSAL credit risk guarantee, {c.CrgCoveragePercentage:0.##}% cover",
                _ => c.Valuation is { } v
                    ? $"Legal mortgage over {c.PropertyDescription}, accepted at {_cur} {v.AcceptedValue:N2}"
                    : $"Legal mortgage over {c.PropertyDescription}",
            }).ToList();
            if (_s.Guarantors.Count > 0)
                parts.Add($"Guarantee{Plural(_s.Guarantors.Count)} of {JoinWords(_s.Guarantors.Select(g => g.FullName))}");
            return parts.Count == 0 ? "None declared" : string.Join("; ", parts);
        }

        private decimal SecuredValue(RhshfCollateralDto c) => c.Type switch
        {
            RhshfCollateralType.BankGuarantee => c.GuaranteeAmount ?? 0m,
            RhshfCollateralType.LegalMortgage => c.Valuation?.AcceptedValue ?? 0m,
            _ => 0m,
        };

        private string Fees(RhshfProductTerms t)
        {
            var fees = t.Charges
                .Where(c => c.TimeTypeId != FineractLoanProductCharge.OverdueInstallmentTimeType)
                .Select(c => c.IsPercentage ? $"{c.Name}: {c.Amount:0.##}% of the loan" : $"{c.Name}: {_cur} {c.Amount:N2}")
                .ToList();
            return fees.Count == 0 ? "None" : string.Join("; ", fees);
        }

        private static string InterestMethod(RhshfProductTerms t) => t.IsFlat ? "flat" : "on the reducing balance";

        private static string CollateralType(RhshfCollateralType type) => type switch
        {
            RhshfCollateralType.BankGuarantee => "Bank guarantee",
            RhshfCollateralType.NirsalCrg => "NIRSAL credit risk guarantee",
            RhshfCollateralType.LegalMortgage => "Legal mortgage",
            _ => type.ToString(),
        };

        private string Money(decimal v) => $"{_cur} {v.ToString("N2", Inv)}";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static string Amount(decimal? v) => v is { } x ? x.ToString("N2", Inv) : "";
        private static string Ratio(decimal? v) => v is { } x ? x.ToString("N2", Inv) : "";
        private static string Pct(decimal? v) => v is { } x ? $"{x.ToString("N1", Inv)}%" : "";
        private static string Plural(int n) => n == 1 ? "" : "s";
        private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

        private static string JoinNonBlank(string sep, params string?[] parts) =>
            string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

        private static string JoinWords(IEnumerable<string> items)
        {
            var list = items.Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
            return list.Count switch
            {
                0 => "",
                1 => list[0],
                _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
            };
        }

        private static RhshfPaperCell Crms(string key, string text) => RhshfPaperCell.Crms(key, text);
        private static RhshfPaperCell Text(string text) => RhshfPaperCell.Label(text);
        private static RhshfPaperRow Row(string key, params RhshfPaperCell[] cells) => new(key, cells);

        private static RhshfPaperTable Table(string key, string? title, IReadOnlyList<string> columns, IReadOnlyList<RhshfPaperRow> rows, bool fromCrms = false) =>
            new(key, title, columns, rows, fromCrms);

        /// <summary>A two-column table of labelled facts; the label is fixed, the value is the CRMS's.</summary>
        private static RhshfPaperTable Facts(string key, params (string Label, RhshfPaperCell Value)[] facts) =>
            new(key, null, ["Item", "Details"],
                facts.Select((f, i) => new RhshfPaperRow($"{key}/{i}", [RhshfPaperCell.Label(f.Label), f.Value])).ToList());

        private static RhshfPaperSection Make(string key, string? starter, params RhshfPaperTable[] tables) =>
            new(key, S.TitleOf(key), IsCustom: false, Hidden: false,
                Narrative: RhshfDelta.FromPlainText(starter), StarterText: starter, Tables: tables);
    }
}
