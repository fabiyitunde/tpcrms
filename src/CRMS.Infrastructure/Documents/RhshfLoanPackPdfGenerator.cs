using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Queries;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CRMS.Infrastructure.Documents;

/// <summary>
/// RH-SHF Loan Pack PDF — the consolidated case dossier (see IRhshfLoanPackGenerator). Modelled on the
/// NAMP/corporate loan packs but driven by RH-SHF's data; every section is null/empty-safe so a case at
/// any stage from Risk Review onward produces a coherent pack. Uses BoaBrand for consistent branding.
/// </summary>
public class RhshfLoanPackPdfGenerator : IRhshfLoanPackGenerator
{
    public Task<byte[]> GenerateAsync(RhshfLoanPackData data, CancellationToken ct = default)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var ccy = string.IsNullOrWhiteSpace(data.Workspace.Currency) ? "NGN" : data.Workspace.Currency;

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(9).FontColor(Colors.Grey.Darken3));

                page.Header().Element(c => ComposeHeader(c, data));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(14);
                    // Same order as the tabs on the case page, so the pack reads the way the case is worked.
                    ComposeOverview(col, data);
                    // The frozen credit paper is what the committee decides on, so it comes first, whole,
                    // on its own pages; the dossier behind it follows.
                    if (data.CreditPaper is { } paper)
                    {
                        col.Item().PageBreak();
                        RhshfCreditPaperPdfComposer.ComposeBody(col, paper);
                        col.Item().PageBreak();
                    }
                    ComposeCaseSummary(col, data, ccy);
                    ComposeAppliedFor(col, data, ccy);
                    ComposeDirectors(col, data);
                    ComposeAuditedAccounts(col, data, ccy);
                    ComposeLoanRecommendation(col, data, ccy);
                    ComposeAppraisal(col, data, ccy);
                    ComposeBureau(col, data, ccy);
                    ComposeCollateral(col, data, ccy);
                    ComposeGuarantors(col, data, ccy);
                    ComposeAdvisory(col, data, ccy);
                    ComposeCommittee(col, data);
                    ComposeRatificationAndOffer(col, data, ccy);
                    ComposeDisbursement(col, data, ccy);
                    ComposeAuditTrail(col, data);
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                    text.Span($"RH-SHF Loan Pack — {data.Workspace.Reference}   ·   Page ");
                    text.CurrentPageNumber();
                    text.Span(" of ");
                    text.TotalPages();
                });
            });
        });

        return Task.FromResult(document.GeneratePdf());
    }

    // ── chrome ──────────────────────────────────────────────────────────────────
    private static void ComposeHeader(IContainer container, RhshfLoanPackData data)
    {
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                row.ConstantItem(54).Element(c => BoaBrand.RenderLogo(c, 48));
                row.RelativeItem().PaddingLeft(8).Column(t =>
                {
                    t.Item().Text(data.BankName.ToUpperInvariant()).Bold().FontSize(14).FontColor(Color.FromHex(BoaBrand.Primary));
                    t.Item().Text("RH-SHF Loan Pack — Credit Case Dossier").FontSize(10).SemiBold().FontColor(Color.FromHex(BoaBrand.Accent));
                    t.Item().Text("Renewed Hope – Smallholder Farmer Input Financing").FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
                });
                row.ConstantItem(150).AlignRight().Column(t =>
                {
                    t.Item().AlignRight().Text(data.Workspace.Reference).Bold().FontSize(11);
                    t.Item().AlignRight().Text($"Generated {Wat(data.GeneratedAt):dd MMM yyyy HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
                });
            });
            col.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor(Color.FromHex(BoaBrand.Primary));
        });
    }

    // ── sections ────────────────────────────────────────────────────────────────
    private static void ComposeOverview(ColumnDescriptor col, RhshfLoanPackData data)
    {
        var w = data.Workspace;
        Section(col, "Case Overview");
        col.Item().Element(c => KeyValues(c,
            ("Company", w.CompanyName),
            ("Status", w.Status.ToString()),
            ("Current stage", w.InternalStage?.ToString() ?? "—"),
            ("Financing cycle", $"Cycle {w.CurrentCycleNumber}"),
            ("Committee tier", string.IsNullOrWhiteSpace(w.CommitteeTier) ? "—"
                : $"{w.CommitteeTier}{(string.IsNullOrWhiteSpace(w.CommitteeTierBand) ? "" : $" ({w.CommitteeTierBand})")}"),
            ("Prepared by", data.GeneratedBy)));
    }

    private static void ComposeCaseSummary(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var w = data.Workspace;
        Section(col, "Applicant & Verification");
        col.Item().Element(c => KeyValues(c,
            ("RC number", w.RcNumber),
            ("TIN", w.Tin ?? "—"),
            ("BOA account", w.BoaAccountNumber),
            ("Location", JoinNonBlank(", ", w.Lga, w.State)),
            ("Programme", JoinNonBlank(" · ", w.ProgrammeName, w.SessionName)),
            ("Certified on portal", JoinNonBlank(", ", w.CertifiedByAdmin,
                w.CertifiedAt is { } certifiedAt ? Wat(certifiedAt).ToString("dd MMM yyyy") : null)),
            ("Contact", JoinNonBlank(" · ", w.ContactEmail, w.ContactPhone)),
            ("Farmers financed", w.FarmersFinanced?.ToString("N0") ?? "—"),
            ("Farmers declared by portal", w.FarmerCountsDiffer ? w.FarmerCount!.Value.ToString("N0") : "Same as financed"),
            ("Total EOP value", $"{ccy} {w.TotalEopValue:N2}"),
            ("Recommended loan", w.RecommendedLoanAmount is { } rec ? $"{ccy} {rec:N2}" : "None saved; assessed on the EOP"),
            ("Approved amount", w.ApprovedAmount is { } a ? $"{ccy} {a:N2}" : "—"),
            ("Decision", w.DecisionOutcome?.ToString() ?? "Pending"),
            ("Decided by", w.DecidedBy ?? "—"),
            ("Decided at", w.DecidedAt is { } decidedAt ? Wat(decidedAt).ToString("dd MMM yyyy HH:mm") : "—")));

        if (!string.IsNullOrWhiteSpace(w.BranchResolutionNote))
            col.Item().PaddingTop(4).Text($"Branch routing: {w.BranchResolutionNote}").FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
        if (!string.IsNullOrWhiteSpace(w.DecisionNotes))
            col.Item().PaddingTop(4).Text($"Decision notes: {w.DecisionNotes}").FontSize(8).FontColor(Colors.Grey.Darken2);
    }

    private static void ComposeAppliedFor(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        if (data.Workspace.Financing is { } financing)
        {
            ComposeItemisedFinancing(col, data.Workspace, financing, ccy);
            return;
        }

        var lines = data.Workspace.EopLines;
        Section(col, "Input Package Applied For");
        if (lines.Count == 0) { Empty(col, "No itemised EOP input package was recorded."); return; }

        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); });
            // "Quantity", not "Quantity (kg)": the portal sends a unit per line, and a line counted in
            // bags under a kilogramme header is a false statement in a credit document.
            Th(table, "Commodity", true); Th(table, "Quantity"); Th(table, "Unit price"); Th(table, "Line value");
            foreach (var l in lines)
            {
                Td(table, l.Commodity, true);
                Td(table, l.QuantityDisplay);
                Td(table, $"{ccy} {l.UnitPricePerKg:N2}");
                Td(table, $"{ccy} {l.LineValue:N2}");
            }
            table.Cell().ColumnSpan(3).Background(Color.FromHex(BoaBrand.PanelGreen)).Padding(5).Text("Total").SemiBold();
            table.Cell().Background(Color.FromHex(BoaBrand.PanelGreen)).Padding(5).AlignRight()
                .Text($"{ccy} {lines.Sum(l => l.LineValue):N2}").SemiBold();
        });
    }

    /// <summary>The portal's itemised breakdown as the EOP tab shows it: totals, each approved EOP, its
    /// input and service lines, and the charges financed inside the loan. Figures as received.</summary>
    private static void ComposeItemisedFinancing(
        ColumnDescriptor col, RhshfCaseWorkspaceDto w, RhshfFinancingViewDto f, string ccy)
    {
        Section(col, "Input Package Applied For");

        string Money(decimal v) => $"{ccy} {v:N2}";
        col.Item().Element(c => KeyValues(c,
            ("Inputs", Money(f.InputsTotal ?? f.Lines.Sum(l => l.Amount))),
            ("Packaging excess", Money(f.PackagingExcessTotal ?? f.Lines.Sum(l => l.PackagingExcess))),
            ("Financed charges", Money(f.ChargesTotal ?? f.Charges.Sum(c => c.Amount))),
            ("Approved EOP total", Money(f.ApprovedEopTotal ?? w.TotalEopValue)),
            ("Loan amount", Money(f.LoanAmount ?? w.TotalEopValue)),
            ("Excluded from loan", Money(f.ExcludedFromLoan ?? 0m))));

        if (w.FarmerCountsDiffer)
            col.Item().Text($"The portal declared {w.FarmerCount:N0} farmers for this FAC, but its EOPs finance {w.FinancedFarmerCount:N0}.")
                .FontSize(8).Italic().FontColor(Color.FromHex("#b45309"));

        if (f.Eops.Count > 0)
        {
            Section(col, "Approved EOPs", sec => sec.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(2.2f); c.RelativeColumn(1.8f); c.RelativeColumn(1);
                    c.RelativeColumn(1.7f); c.RelativeColumn(1.5f); c.RelativeColumn(1.6f); c.RelativeColumn(1.8f); c.RelativeColumn(1.8f);
                });
                Th(table, "EOP", true); Th(table, "Crop / State", true); Th(table, "Farmers"); Th(table, "Inputs");
                Th(table, "Pkg excess"); Th(table, "Charges"); Th(table, "Approved"); Th(table, "Loan");
                foreach (var e in f.Eops)
                {
                    var approved = e.ApprovedAt is { } at ? $"\napproved {Wat(at):dd MMM yyyy}" : "";
                    var hash = e.SnapshotHashCheck == CRMS.Domain.Enums.RhshfSnapshotHashCheck.Mismatch ? "\ncontent does not match the portal's fingerprint" : "";
                    Td(table, $"{e.DisplayReference ?? "—"}{approved}{hash}", true);
                    Td(table, JoinNonBlank(", ", e.Crop, e.State), true);
                    Td(table, e.Farmers?.ToString("N0") ?? "—");
                    Td(table, $"{e.Inputs:N2}");
                    Td(table, $"{e.PackagingExcess:N2}");
                    Td(table, $"{e.Insurance + e.WorkingCapital + e.TechServicesFee:N2}");
                    Td(table, $"{e.ApprovedTotal:N2}");
                    Td(table, $"{e.LoanAmount:N2}");
                }
                if (f.Eops.Count > 1)
                {
                    TotalCell(table, "Total", 2, left: true);
                    TotalCell(table, f.Eops.Sum(e => e.Farmers ?? 0).ToString("N0"));
                    TotalCell(table, $"{f.Eops.Sum(e => e.Inputs):N2}");
                    TotalCell(table, $"{f.Eops.Sum(e => e.PackagingExcess):N2}");
                    TotalCell(table, $"{f.Eops.Sum(e => e.Insurance + e.WorkingCapital + e.TechServicesFee):N2}");
                    TotalCell(table, $"{f.Eops.Sum(e => e.ApprovedTotal):N2}");
                    TotalCell(table, $"{f.Eops.Sum(e => e.LoanAmount):N2}");
                }
            }));
        }

        foreach (var e in f.Eops)
            ComposeFinancingLines(col,
                $"Inputs and services: {e.DisplayReference ?? "EOP"} ({JoinNonBlank(", ", e.Crop, e.State)}, {e.Farmers?.ToString("N0") ?? "—"} farmers)",
                f.LinesFor(e.EopId), ccy);
        if (f.UngroupedLines is { Count: > 0 } loose)
            ComposeFinancingLines(col, f.Eops.Count == 0 ? "Inputs and services" : "Lines not tied to an EOP above", loose, ccy);

        if (f.Charges.Count > 0)
        {
            Section(col, "Charges financed in the loan", sec => sec.Item().Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(1.2f); c.RelativeColumn(4); c.RelativeColumn(1.8f); });
                Th(table, "Charge", true); Th(table, "Rate"); Th(table, "How it is worked out", true); Th(table, "Amount");
                foreach (var c in f.Charges)
                {
                    Td(table, c.InLoan ? c.Label : $"{c.Label} (not financed)", true);
                    Td(table, c.Rate is not { } rate ? "Varies by EOP"
                        : c.RateBasis?.Contains("percent", StringComparison.OrdinalIgnoreCase) == true ? $"{rate:0.##}%" : $"{ccy} {rate:N2}");
                    Td(table, c.RateBasis ?? "—", true);
                    Td(table, $"{c.Amount:N2}");
                }
                TotalCell(table, "Total", 3, left: true);
                TotalCell(table, $"{f.Charges.Sum(c => c.Amount):N2}");
            }));
        }
    }

    private static void ComposeFinancingLines(ColumnDescriptor col, string title, List<RhshfFinancingLineViewDto> lines, string ccy)
    {
        if (lines.Count == 0)
            return;

        Section(col, title, sec => sec.Item().Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(1.4f); c.RelativeColumn(3); c.RelativeColumn(2.4f); c.RelativeColumn(1.5f);
                c.RelativeColumn(1.5f); c.RelativeColumn(1.9f); c.RelativeColumn(1.5f);
            });
            Th(table, "Category", true); Th(table, "Input", true); Th(table, "Supplier / provider", true);
            Th(table, "Qty / farmer"); Th(table, "Unit price"); Th(table, "Amount"); Th(table, "Pkg excess");
            foreach (var l in lines)
            {
                var input = l.Description;
                if (l.PackDisplay is { } pack) input += $"\n{pack}";
                if (!l.InLoan) input += "\n(not financed)";
                var party = l.IsService ? l.ProviderName ?? l.Supplier ?? "No provider sent" : l.Supplier ?? "No supplier sent";
                if (l.ProviderUnassigned) party += "\n(provider not assigned)";

                Td(table, l.Category ?? "—", true);
                Td(table, input, true);
                Td(table, party, true);
                Td(table, l.QuantityPerFarmer is { } q ? (string.IsNullOrWhiteSpace(l.Unit) ? $"{q:#,0.###}" : char.IsDigit(l.Unit.Trim()[0]) ? $"{q:#,0.###} × {l.Unit.Trim()}" : $"{q:#,0.###} {l.Unit.Trim()}") : "—");
                Td(table, l.UnitPrice is { } p ? $"{p:N2}" : "—");
                Td(table, $"{l.Amount:N2}");
                Td(table, l.PackagingExcess == 0m ? "—" : $"{l.PackagingExcess:N2}");
            }
            TotalCell(table, "Total", 5, left: true);
            TotalCell(table, $"{lines.Sum(l => l.Amount):N2}");
            TotalCell(table, $"{lines.Sum(l => l.PackagingExcess):N2}");
        }));
    }

    private static void TotalCell(TableDescriptor table, string text, uint span = 1, bool left = false)
    {
        IContainer cell = table.Cell().ColumnSpan(span).Background(Color.FromHex(BoaBrand.PanelGreen)).Padding(5);
        if (!left) cell = cell.AlignRight();
        cell.Text(text).SemiBold().FontSize(8);
    }

    private static void ComposeDirectors(ColumnDescriptor col, RhshfLoanPackData data)
    {
        var d = data.Directors;
        Section(col, "Directors & Shareholders");
        var hasCac = d?.CacFetchedAt is not null || !string.IsNullOrWhiteSpace(d?.CacStatus) || !string.IsNullOrWhiteSpace(d?.CacEntityType);
        if (d is null || (d.Directors.Count == 0 && !hasCac)) { Empty(col, "No directors recorded."); return; }

        if (hasCac)
            ComposeCacProfile(col, d);

        if (d.Directors.Count == 0) return;
        col.Item().PaddingTop(hasCac ? 6 : 0).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(1.4f); c.RelativeColumn(1.4f); });
            Th(table, "Name", true); Th(table, "Role / occupation", true); Th(table, "Shareholding"); Th(table, "BVN"); Th(table, "Source");
            foreach (var m in d.Directors)
            {
                Td(table, m.FullName + (m.IsChairman ? " (Chair)" : ""), true);
                Td(table, m.Occupation ?? "—", true);
                Td(table, m.ShareholdingPercent is { } s ? $"{s:0.##}%" : "—");
                Td(table, m.HasBvn ? "Provided" : "Missing");
                Td(table, m.SourcedFromCac ? "CAC" : m.DeclaredByFac ? "FAC" : "Staff");
            }
        });
    }

    /// <summary>What the CAC registry said about the company, in full: every company field the answer
    /// carried and every person at the registry. Blank fields are left out; identity numbers are never
    /// printed, only whether the registry holds one.</summary>
    private static void ComposeCacProfile(ColumnDescriptor col, RhshfDirectorsDto d)
    {
        var p = d.CacProfile;
        var rows = new List<(string Label, string? Value)>
        {
            ("CAC status", p?.Status ?? d.CacStatus),
            ("Entity type", p?.CompanyType ?? d.CacEntityType),
            ("Name as registered", p?.CompanyName),
            ("RC number", p?.RcNumber),
            ("Registered", DateText(p?.RegistrationDate ?? d.CacRegistrationDate)),
            ("CAC company id", p?.CompanyId?.ToString()),
            ("Email", p?.Email),
            ("City", p?.City ?? d.CacCity),
            ("LGA", p?.Lga),
            ("State", p?.State ?? d.CacState),
            ("Share capital", (p?.ShareCapital ?? d.CacShareCapital) is { } cap ? $"NGN {cap:N2}" : null),
            ("Nature of business", p?.NatureOfBusiness ?? d.CacNatureOfBusiness),
            ("Head office address", p?.Address ?? d.CacAddress),
            ("Branch address", p?.BranchAddress),
            ("CAC data fetched", d.CacFetchedAt?.ToString("dd MMM yyyy HH:mm")),
        };
        var kept = rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => (r.Label, r.Value!.Trim())).ToArray();
        if (kept.Length > 0)
            col.Item().PaddingBottom(4).Element(c => KeyValues(c, kept));

        List<CRMS.Domain.Interfaces.SmartComplyCacDirector> people = p is null ? [] : (p.Affiliates is { Count: > 0 } all ? all : p.Directors ?? []);
        if (people.Count == 0) return;

        col.Item().PaddingTop(4).PaddingBottom(2).Text($"People at the CAC registry ({people.Count})").SemiBold().FontSize(9).FontColor(Color.FromHex(BoaBrand.Primary));
        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(1.2f); c.RelativeColumn(1.4f); c.RelativeColumn(1.4f); c.RelativeColumn(1.8f); c.RelativeColumn(1.3f); });
            Th(table, "Name", true); Th(table, "Role", true); Th(table, "Status", true); Th(table, "Nationality", true); Th(table, "Appointed"); Th(table, "Shares"); Th(table, "Identity");
            foreach (var a in people)
            {
                var name = FirstNonBlank(a.FullName, a.CorporationName, Join(a.FirstName, a.OtherName, a.Surname)) ?? "(name not given)";
                var flags = string.Join(", ", new[]
                {
                    a.IsChairman == true ? "Chairman" : null,
                    a.IsDesignated == true ? "Designated" : null,
                    a.IsCorporate == true ? "Corporate" : null,
                }.Where(s => s is not null));
                var former = FirstNonBlank(a.FormerName, Join(a.FormerFirstName, a.FormerSurname));
                Td(table, name + (flags.Length > 0 ? $" ({flags})" : "") + (former is null ? "" : $"\nformerly {former}") + (a.CorporateRcNumber is null ? "" : $"\n{a.CorporateRcNumber}"), true);
                Td(table, FirstNonBlank(a.AffiliateType, a.Occupation) ?? "—", true);
                Td(table, a.Status ?? "—", true);
                Td(table, a.Nationality ?? "—", true);
                Td(table, DateText(a.DateOfAppointment) ?? "—");
                Td(table, a.NumSharesAlloted is { } n ? $"{n:N0}{(string.IsNullOrWhiteSpace(a.TypeOfShares) ? "" : $" {a.TypeOfShares}")}" : "—");
                Td(table, string.IsNullOrWhiteSpace(a.IdentityNumber) ? "Not provided" : "Provided");
            }
        });

        // Everything else the registry holds on each person.
        var details = people
            .Select(a => (Name: FirstNonBlank(a.FullName, a.CorporationName) ?? "(name not given)", Lines: PersonLines(a)))
            .Where(x => x.Lines.Count > 0)
            .ToList();
        if (details.Count > 0)
            col.Item().PaddingTop(4).Element(c => KeyValues(c, details.Select(x => (x.Name, string.Join("; ", x.Lines))).ToArray()));

        static List<string> PersonLines(CRMS.Domain.Interfaces.SmartComplyCacDirector a)
        {
            var lines = new List<(string Label, string? Value)>
            {
                ("Date of birth", DateText(a.DateOfBirth)),
                ("Occupation", a.Occupation),
                ("Email", a.Email),
                ("Phone", a.PhoneNumber),
                ("Address", Join(Join(a.StreetNumber, a.Address), Join(a.City, a.Lga, a.State, a.Postcode))),
                ("Country", a.Country),
                ("Corporation", a.CorporationName),
                ("Former nationality", a.FormerNationality),
                ("Other directorships", a.OtherDirectorshipDetails),
                ("Significant control", a.PscInformation),
            };
            return lines.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Select(l => $"{l.Label}: {l.Value!.Trim()}").ToList();
        }
    }

    private static string? Join(params string?[] parts)
    {
        var kept = parts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
        return kept.Count == 0 ? null : string.Join(" ", kept);
    }

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    /// <summary>Registry dates come as "2015-07-24T00:00:00" or "2015-07-24"; print the date alone.</summary>
    private static string? DateText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var dt)
            ? dt.ToString("dd MMM yyyy")
            : value.Trim();
    }

    private static void ComposeBureau(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var reports = data.BureauReports;
        Section(col, "Credit Bureau");
        if (reports.Count == 0) { Empty(col, "No credit bureau reports on file."); return; }

        foreach (var r in reports)
        {
            col.Item().PaddingBottom(6).Border(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(8).Column(box =>
            {
                box.Item().Row(row =>
                {
                    row.RelativeItem().Text($"{r.SubjectName}").SemiBold().FontColor(Color.FromHex(BoaBrand.Primary));
                    row.ConstantItem(140).AlignRight().Text(
                        r.CreditScore is { } sc ? $"Score {sc}{(string.IsNullOrWhiteSpace(r.ScoreGrade) ? "" : $" ({r.ScoreGrade})")}" : r.Status)
                        .SemiBold();
                });
                box.Item().PaddingTop(4).Element(c => KeyValues(c,
                    ("Subject type", r.SubjectType),
                    ("Status", r.Status),
                    ("Active loans", r.ActiveLoans.ToString()),
                    ("Total accounts", r.TotalAccounts.ToString()),
                    ("Delinquent facilities", r.DelinquentFacilities.ToString()),
                    ("Max delinquency (days)", r.MaxDelinquencyDays.ToString()),
                    ("Total outstanding", $"{ccy} {r.TotalOutstanding:N2}"),
                    ("Total overdue", $"{ccy} {r.TotalOverdue:N2}"),
                    ("Legal actions", r.HasLegalActions ? "Yes" : "No"),
                    ("Fraud risk", r.FraudRiskScore is { } f ? $"{f}{(string.IsNullOrWhiteSpace(r.FraudRecommendation) ? "" : $" — {r.FraudRecommendation}")}" : "—")));
                if (!string.IsNullOrWhiteSpace(r.ErrorMessage))
                    box.Item().PaddingTop(3).Text($"Note: {r.ErrorMessage}").FontSize(8).Italic().FontColor(Colors.Red.Darken1);
            });
        }
    }

    private static void ComposeAppraisal(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        Section(col, data.FinancialAppraisal?.Report?.Bank is not null
            ? "Credit Appraisal (BOA Credit Appraisal Calculator)"
            : "Credit Appraisal (Crop Economics)");
        ComposeFinancialAppraisal(col, data.FinancialAppraisal, ccy);
    }

    /// <summary>
    /// The financial appraisal as the tab shows it: farm plan, the figures, each viability test with
    /// the mark it had to meet, the season cashflow, break-even sensitivities, and the officer's
    /// notes. Shared by the loan pack and the stand-alone credit appraisal document, so the two
    /// always print the same thing.
    /// </summary>
    internal static void ComposeFinancialAppraisal(ColumnDescriptor col, RhshfFinancialAppraisalDto? fa, string ccy)
    {
        if (fa is null || fa.Report is null) { Empty(col, "No credit appraisal has been saved for this cycle."); return; }
        var r = fa.Report;
        if (r.Bank is { } bank) { ComposeBankAppraisal(col, fa, r, bank, ccy); return; }
        var t = fa.Thresholds;

        if (fa.FarmPlans.Count > 0)
        {
            col.Item().PaddingBottom(6).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1.5f); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); });
                Th(table, "Crop", true); Th(table, "Hectares"); Th(table, "Yield (kg/ha)"); Th(table, "Price (/kg)"); Th(table, "Revenue");
                foreach (var p in fa.FarmPlans)
                {
                    Td(table, p.Crop, true);
                    Td(table, p.Hectares.ToString("N1"));
                    Td(table, p.ExpectedYieldKgPerHectare.ToString("N0"));
                    Td(table, $"{ccy} {p.ExpectedPricePerKg:N2}");
                    Td(table, $"{ccy} {p.ExpectedRevenue:N2}");
                }
            });
        }

        col.Item().Element(c => KeyValues(c,
            ("Interest rate", $"{r.InterestRatePercent:0.##}% a year"),
            ("Crop cycle", $"{r.CycleMonths} month(s)"),
            ("Gross revenue", $"{ccy} {r.GrossRevenue:N2}"),
            ("Financed input cost", $"{ccy} {r.FinancedInputCost:N2}"),
            ("Interest charge", $"{ccy} {r.InterestCharge:N2}"),
            ("Amount due at harvest", $"{ccy} {r.AmountDueAtHarvest:N2}"),
            ("Gross margin", $"{ccy} {r.GrossMargin:N2} ({r.GrossMarginPercent:0.##}%)"),
            ("DSCR", r.Dscr.ToString("0.##")),
            // IRR is stored as a fraction (0.18 is 18%).
            ("IRR", r.Irr is { } irr ? $"{irr * 100:0.##}%" : "—"),
            ("NPV", $"{ccy} {r.NetPresentValue:N2}"),
            ("Net return to farmer", $"{ccy} {r.NetReturnToFarmer:N2}"),
            ("Repayment capacity", r.RepaymentCapacityRating.ToString())));

        // Viability tests, each with the mark it had to meet.
        col.Item().PaddingTop(6).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(2.2f); c.RelativeColumn(1.6f); c.RelativeColumn(1.6f); c.RelativeColumn(1); });
            Th(table, "Test", true); Th(table, "Result"); Th(table, "Must meet"); Th(table, "Outcome");
            // Version 1 report: its own five tests. The marks are today's thresholds, as before.
            TestRow(table, "Debt service cover (DSCR)", r.Dscr.ToString("0.##"), $"≥ {t.MinDscr:0.##}", r.DscrPass);
            TestRow(table, "Gross margin", $"{r.GrossMarginPercent:0.##}%", $"≥ {t.MinGrossMarginPercent:0.##}%", r.GrossMarginPass);
            TestRow(table, "Internal rate of return", r.Irr is { } i ? $"{i * 100:0.##}%" : "—", $"≥ {t.HurdleRatePercent:0.##}%", r.IrrPass);
            TestRow(table, "Yield headroom", r.YieldHeadroomPercent is { } y ? $"{y:0.##}%" : "—", $"≥ {t.MinYieldHeadroomPercent:0.##}%", r.YieldHeadroomPass);
            TestRow(table, "Price headroom", r.PriceHeadroomPercent is { } p ? $"{p:0.##}%" : "—", $"≥ {t.MinPriceHeadroomPercent:0.##}%", r.PriceHeadroomPass);
        });
        col.Item().PaddingTop(4).Text($"Tests passed: {r.GatesPassed}/5 — {(r.AllGatesPass ? "ALL PASS" : "NOT ALL PASS")}")
            .SemiBold().FontColor(Color.FromHex(r.AllGatesPass ? BoaBrand.Accent : "#b45309"));

        // Season cashflow and break-even, as on the tab.
        Section(col, "Season cashflow", sec => sec.Item().Element(c => KeyValues(c,
            ("Gross revenue", $"{ccy} {r.GrossRevenue:N2}"),
            ("Own production cost", $"{ccy} {r.OwnProductionCost:N2}"),
            ("Harvest & logistics", $"{ccy} {r.HarvestAndLogisticsCost:N2}"),
            ("Own cash costs", $"{ccy} {r.OwnCashCosts:N2}"),
            ("Total cost", $"{ccy} {r.TotalCost:N2}"),
            ("Cash available for debt service", $"{ccy} {r.CashAvailableForDebtService:N2}"))));
        Section(col, "Break-even sensitivities", sec => sec.Item().Element(c => KeyValues(c,
            ("Hectares", $"{r.TotalHectares:N1} ha"),
            ("Blended yield", $"{r.BlendedYieldKgPerHectare:N0} kg/ha"),
            ("Break-even yield", r.BreakEvenYieldKgPerHectare is { } by ? $"{by:N0} kg/ha" : "—"),
            ("Blended price", $"{ccy} {r.BlendedPricePerKg:N2} /kg"),
            ("Break-even price", r.BreakEvenPricePerKg is { } bp ? $"{ccy} {bp:N2} /kg" : "—"))));

        col.Item().PaddingTop(6).Text($"Credit Officer recommendation: {r.CreditOfficerRecommendation}").SemiBold();
        if (!string.IsNullOrWhiteSpace(r.SummaryNotes))
            Para(col, "Risk commentary", r.SummaryNotes);
        if (!string.IsNullOrWhiteSpace(r.AssumptionBasisNote))
            Para(col, "Basis of the cost assumptions", r.AssumptionBasisNote);
        if (!string.IsNullOrWhiteSpace(r.OverrideJustification))
            Para(col, "Override justification", r.OverrideJustification);
        col.Item().PaddingTop(3).Text($"Prepared by {r.PreparedByName} on {Wat(r.SavedAt):dd MMM yyyy HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
    }

    /// <summary>
    /// A bank-model appraisal in the shape of BOA's credit appraisal calculator: obligor and facility,
    /// economics of production, profitability and viability, the acceptance criteria with their
    /// determination, the repayment, then the officer's conclusion.
    /// </summary>
    private static void ComposeBankAppraisal(
        ColumnDescriptor col, RhshfFinancialAppraisalDto fa, RhshfAppraisalReportDto r, RhshfBankAppraisalDto b, string ccy)
    {
        var crops = string.Join(", ", fa.FarmPlans.Select(p => p.Crop).Distinct());
        var location = JoinNonBlank(" / ", fa.State, fa.Lga);

        col.Item().Text("Credit obligor and facility").SemiBold().FontSize(9);
        col.Item().Element(c => KeyValues(c,
            ("Applicant", JoinNonBlank("", fa.CompanyName)),
            ("CAC registration", JoinNonBlank("", fa.RcNumber)),
            ("Project location", location),
            ("Value chain", JoinNonBlank("", crops)),
            ("Loan facility", $"{ccy} {r.FinancedInputCost:N2}"),
            ("Tenor and repayment", r.RepaymentTerms),
            ("Pricing", $"{r.InterestRatePercent:0.##}% a year"),
            ("Peak annual turnover", b.PeakTurnover is { } pt ? $"{ccy} {pt:N2} ({b.PeakTurnoverYear})" : "No audited statements captured"),
            ("Upfront fees (core banking product)", $"{ccy} {b.UpfrontFees:N2}"),
            ("Farmers", fa.FarmerCount is { } fc ? fc.ToString("N0") : "—")));

        Section(col, "Economics of production", sec =>
        {
            if (fa.FarmPlans.Count > 0)
            {
                var keep = 1m - b.AggregationLossPercent / 100m;
                sec.Item().PaddingBottom(4).Table(table =>
                {
                    table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1.5f); c.RelativeColumn(1.6f); c.RelativeColumn(2); c.RelativeColumn(2.2f); });
                    Th(table, "Crop", true); Th(table, "Hectares"); Th(table, "Yield (t/ha)"); Th(table, "Off-take (/t)"); Th(table, "Sales after loss");
                    foreach (var p in fa.FarmPlans)
                    {
                        Td(table, p.Crop, true);
                        Td(table, p.Hectares.ToString("N1"));
                        Td(table, (p.ExpectedYieldKgPerHectare / 1000m).ToString("N2"));
                        Td(table, $"{ccy} {p.ExpectedPricePerKg * 1000m:N0}");
                        Td(table, $"{ccy} {p.ExpectedRevenue * keep:N2}");
                    }
                });
            }
            sec.Item().Element(c => KeyValues(c,
                ("Planted area", $"{r.TotalHectares:N1} ha"),
                ("Aggregation loss allowance", $"{b.AggregationLossPercent:0.##}%"),
                ("Marketable output", $"{b.NetMarketableKg / 1000m:N1} t"),
                ("Gross sales revenue", $"{ccy} {r.GrossRevenue:N2}"),
                ("Farmer field costs", $"{ccy} {b.FieldOpCostPerHectare:N2} /ha, {ccy} {b.FieldCosts:N2} in all"),
                ("Management and overheads", $"{ccy} {b.ManagementOverheads:N2}"),
                ("Bank charges on sales", $"{ccy} {b.BankCharges:N2} ({b.BankChargesPercent:0.##}%)"),
                ("Direct project cost", $"{ccy} {b.DirectProjectCost:N2}")));
        });

        Section(col, "Profitability and viability", sec => sec.Item().Element(c => KeyValues(c,
            ("Net project profit", $"{ccy} {b.NetProfit:N2}"),
            ("Interest", $"{ccy} {r.InterestCharge:N2}"),
            ("Total repayment", $"{ccy} {r.AmountDueAtHarvest:N2}"),
            ("Debt service coverage", $"{r.Dscr:N2}×"),
            ($"NPV at {b.HurdleRatePercent:0.##}%", $"{ccy} {r.NetPresentValue:N2}"),
            ("Benefit-cost ratio", b.Bcr.ToString("N2")),
            ("Sales / repayment cover", $"{b.RevenueCoverage:N2}×"),
            ("Equity / debt", $"{b.EquityPercent:N1}% / {b.DebtPercent:N1}%"),
            ("Borrower equity", $"{ccy} {b.BorrowerEquity:N2}"),
            ("Cash after repayment", $"{ccy} {b.CashAfterRepayment:N2} ({(b.CoversNextCycle ? "covers" : "does not cover")} next season's field costs and overheads; for information)"),
            ("Repayment capacity", r.RepaymentCapacityRating.ToString()))));

        Section(col, "Risk acceptance criteria", sec => sec.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(2.4f); c.RelativeColumn(2.2f); c.RelativeColumn(1.2f); });
            Th(table, "Criterion", true); Th(table, "Benchmark", true); Th(table, "Applicant", true); Th(table, "Determination");
            foreach (var g in r.Gates)
            {
                Td(table, g.Name, true);
                Td(table, g.Benchmark, true);
                Td(table, g.Actual, true);
                table.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(5).AlignCenter()
                    .Text(g.Pass ? "COMPLIANT" : "BREACH").SemiBold().FontSize(8)
                    .FontColor(Color.FromHex(g.Pass ? BoaBrand.Accent : "#b91c1c"));
            }
        }));

        var narrative = r.VerdictNarrative(fa.CompanyName, ccy);
        col.Item().PaddingTop(6).Background(Color.FromHex(b.Verdict switch
        {
            Domain.Aggregates.Rhshf.RhshfAppraisalVerdict.Recommended => "#f0fdf4",
            Domain.Aggregates.Rhshf.RhshfAppraisalVerdict.Conditional => "#fffbeb",
            _ => "#fef2f2",
        })).Padding(6).Column(c =>
        {
            c.Item().Text($"Suggested outcome: {Domain.Aggregates.Rhshf.RhshfAppraisalNarrative.Headline(b.Verdict)}").SemiBold().FontSize(9);
            if (narrative is not null) c.Item().PaddingTop(2).Text(narrative).FontSize(8);
        });

        Section(col, "Repayment", sec => sec.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); });
            Th(table, "Due", true); Th(table, "Principal"); Th(table, $"Interest ({r.InterestRatePercent:0.##}% a year)"); Th(table, "Total payment");
            Td(table, DueWhen(r.CycleMonths, r.GraceMonths), true);
            Td(table, $"{ccy} {r.FinancedInputCost:N2}");
            Td(table, $"{ccy} {r.InterestCharge:N2}");
            Td(table, $"{ccy} {r.AmountDueAtHarvest:N2}");
        }));

        Section(col, "Supporting figures (not acceptance criteria)", sec => sec.Item().Element(c => KeyValues(c,
            // IRR is stored as a fraction (0.18 is 18%).
            ("IRR", r.Irr is { } irr ? $"{irr * 100:0.##}%" : "—"),
            ("Net margin on sales", $"{r.GrossMarginPercent:0.##}%"),
            ("Break-even yield", r.BreakEvenYieldKgPerHectare is { } by ? $"{by / 1000m:N2} t/ha ({r.YieldHeadroomPercent:0.#}% headroom)" : "—"),
            ("Break-even price", r.BreakEvenPricePerKg is { } bp ? $"{ccy} {bp * 1000m:N0} /t ({r.PriceHeadroomPercent:0.#}% headroom)" : "—"))));

        col.Item().PaddingTop(6).Text($"Credit Officer recommendation: {r.CreditOfficerRecommendation}").SemiBold();
        if (!string.IsNullOrWhiteSpace(r.SummaryNotes))
            Para(col, "Risk commentary", r.SummaryNotes);
        if (!string.IsNullOrWhiteSpace(r.AssumptionBasisNote))
            Para(col, "Basis of the cost assumptions", r.AssumptionBasisNote);
        if (!string.IsNullOrWhiteSpace(r.OverrideJustification))
            Para(col, "Override justification", r.OverrideJustification);
        col.Item().PaddingTop(3).Text($"Prepared by {r.PreparedByName} on {Wat(r.SavedAt):dd MMM yyyy HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
    }

    /// <summary>The memorandum heading BOA's calculator prints above a bank-model appraisal: who it is
    /// for, the facility, and the subject line.</summary>
    internal static void ComposeBankMemoHead(ColumnDescriptor col, RhshfFinancialAppraisalDto fa, string ccy)
    {
        if (fa.Report is not { Bank: not null } r) return;
        var crops = string.Join(", ", fa.FarmPlans.Select(p => p.Crop).Distinct());
        var place = JoinNonBlank(" / ", fa.State, fa.Lga);

        col.Item().Element(c => KeyValues(c,
            ("To", "Management Credit Committee (MCC)"),
            ("From", "Products & Segment Department"),
            ("Applicant", JoinNonBlank(" ", fa.CompanyName, string.IsNullOrWhiteSpace(fa.RcNumber) ? null : $"({fa.RcNumber})")),
            ("Facility", $"{ccy} {r.FinancedInputCost:N2}"),
            ("Tenor", r.RepaymentTerms),
            ("Pricing", $"{r.InterestRatePercent:0.##}% a year")));
        col.Item().Background(Color.FromHex("#fefce8")).Border(0.5f).BorderColor(Color.FromHex("#fef08a")).Padding(6)
            .Text($"SUBJECT: MANAGEMENT CREDIT PAPER ON INPUT FINANCING LOAN OF {ccy} {r.FinancedInputCost:N2} IN RESPECT OF "
                + $"{(string.IsNullOrWhiteSpace(crops) ? "CROP" : crops.ToUpperInvariant())} PRODUCERS UNDER {fa.CompanyName.ToUpperInvariant()}"
                + (place == "—" ? "" : $" IN {place.ToUpperInvariant()}"))
            .SemiBold().FontSize(8.5f).FontColor(Color.FromHex("#854d0e"));
    }

    /// <summary>The two sign-off lines at the foot of the memorandum.</summary>
    internal static void ComposeMemoSignatures(ColumnDescriptor col)
    {
        col.Item().PaddingTop(28).Row(row =>
        {
            row.RelativeItem().Column(c =>
            {
                c.Item().Width(170).LineHorizontal(0.75f);
                c.Item().PaddingTop(2).Text("Credit Analyst").FontSize(8);
            });
            row.RelativeItem().AlignRight().Column(c =>
            {
                c.Item().Width(170).LineHorizontal(0.75f);
                c.Item().PaddingTop(2).Text("Head, Products & Segment Department").FontSize(8);
            });
        });
    }

    private static void TestRow(TableDescriptor table, string test, string result, string mark, bool pass)
    {
        Td(table, test, true);
        Td(table, result);
        Td(table, mark);
        Gate(table, pass);
    }

    private static void ComposeGuarantors(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var gs = data.Guarantors;
        Section(col, "Guarantors");
        if (gs.Count == 0) { Empty(col, "No guarantors recorded."); return; }

        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(1.4f); c.RelativeColumn(2); });
            Th(table, "Name", true); Th(table, "Type", true); Th(table, "Relationship", true); Th(table, "ID"); Th(table, "Guarantee");
            foreach (var g in gs)
            {
                Td(table, g.FullName, true);
                Td(table, g.GuarantorType.ToString(), true);
                Td(table, g.RelationshipDisplay ?? "—", true);
                Td(table, g.HasBvn ? "BVN" : !string.IsNullOrWhiteSpace(g.RcNumber) ? "RC" : "—");
                Td(table, g.GuaranteeAmount is { } ga ? $"{ccy} {ga:N2}" : "—");
            }
        });
    }

    private static void ComposeCollateral(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var cs = data.Collaterals;
        Section(col, "Collateral");
        if (cs.Count == 0) { Empty(col, "No collateral recorded."); return; }

        foreach (var c in cs)
        {
            col.Item().PaddingBottom(5).Border(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(8).Column(box =>
            {
                box.Item().Row(row =>
                {
                    row.RelativeItem().Text(c.Type.ToString()).SemiBold().FontColor(Color.FromHex(BoaBrand.Primary));
                    row.ConstantItem(150).AlignRight().Text(c.PerfectionStatus?.ToString() ?? "—").FontSize(8);
                });
                box.Item().PaddingTop(3).Element(cc => KeyValues(cc,
                    ("Reference no.", c.ReferenceNumber ?? "—"),
                    ("Issued", c.IssuedDate?.ToString("dd MMM yyyy") ?? "—"),
                    ("Expiry", c.ExpiryDate?.ToString("dd MMM yyyy") ?? "—"),
                    ("Guarantor bank", c.GuarantorBankName ?? "—"),
                    ("Guarantee amount", c.GuaranteeAmount is { } ga ? $"{ccy} {ga:N2}" : "—"),
                    ("CRG coverage", c.CrgCoveragePercentage is { } cov ? $"{cov:0.##}%" : "—"),
                    ("Property", c.PropertyDescription ?? "—"),
                    ("Property value", c.PropertyValue is { } pv ? $"{ccy} {pv:N2}" : "—"),
                    ("Title ref.", c.TitleReferenceNumber ?? "—"),
                    ("Recorded by", $"{c.RecordedByName} ({Wat(c.RecordedAt):dd MMM yyyy})")));
                if (!string.IsNullOrWhiteSpace(c.Notes))
                    box.Item().PaddingTop(3).Text(c.Notes).FontSize(8).FontColor(Colors.Grey.Darken2);
            });
        }
    }

    private static void ComposeCommittee(ColumnDescriptor col, RhshfLoanPackData data)
    {
        var cr = data.CommitteeReview;
        Section(col, "Committee Decision");
        if (cr is null) { Empty(col, "This case has not reached committee voting."); return; }

        var approvals = cr.Votes.Count(v => v.Vote == Domain.Enums.RhshfCommitteeVoteChoice.Approve);
        col.Item().Element(c => KeyValues(c,
            ("Committee tier", cr.Tier.ToString()),
            ("Decision", cr.FinalDecision?.ToString() ?? "Pending"),
            ("Votes cast", cr.Votes.Count.ToString()),
            ("Approvals", approvals.ToString()),
            ("Required votes", cr.RequiredVotes.ToString()),
            ("Minimum approvals", cr.MinimumApprovalVotes.ToString())));

        if (cr.Votes.Count > 0)
        {
            col.Item().PaddingTop(5).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(2.5f); c.RelativeColumn(1.5f); c.RelativeColumn(2); c.RelativeColumn(3); });
                Th(table, "Member", true); Th(table, "Vote", true); Th(table, "When", true); Th(table, "Comment", true);
                foreach (var v in cr.Votes.OrderBy(v => v.VotedAt))
                {
                    Td(table, v.UserName, true);
                    Td(table, v.Vote.ToString(), true);
                    Td(table, Wat(v.VotedAt).ToString("dd MMM yyyy HH:mm"), true);
                    Td(table, v.Comment ?? "—", true);
                }
            });
        }
    }

    private static void ComposeRatificationAndOffer(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var rats = data.Workspace.Ratifications;
        var offer = data.Offer;
        Section(col, "Ratification & Offer");
        if (rats.Count == 0 && offer is null) { Empty(col, "This case has not been ratified."); return; }

        foreach (var r in rats.OrderBy(r => r.RatifiedAt))
        {
            col.Item().Text($"{r.Outcome} — {r.FinalApproverName} on {Wat(r.RatifiedAt):dd MMM yyyy HH:mm}"
                + (r.ApprovedAmount is { } a ? $" — {ccy} {a:N2}" : "")).FontSize(9);
            if (!string.IsNullOrWhiteSpace(r.Notes))
                col.Item().Text(r.Notes).FontSize(8).FontColor(Colors.Grey.Darken2);
        }

        if (offer is not null)
            col.Item().PaddingTop(5).Element(c => KeyValues(c,
                ("Offer status", offer.Status.ToString()),
                ("Offer amount", offer.ApprovedAmount is { } a ? $"{ccy} {a:N2}" : "—"),
                ("Generated", Wat(offer.GeneratedAt).ToString("dd MMM yyyy HH:mm")),
                ("FAC responded", offer.FacRespondedAt is { } respondedAt ? Wat(respondedAt).ToString("dd MMM yyyy HH:mm") : "—"),
                ("Signed copies", offer.SignedDocuments.Count.ToString())));
    }

    private static void ComposeDisbursement(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var ds = data.Disbursements;
        Section(col, "Disbursement");
        if (ds.Count == 0) { Empty(col, "No disbursement has been booked."); return; }

        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); c.RelativeColumn(2); });
            // Suppliers are paid by the bank from core banking, not recorded per attempt, so the
            // column names the core banking loan the attempt produced.
            Th(table, "Booked", true); Th(table, "Officer", true); Th(table, "Amount"); Th(table, "Core banking loan", true); Th(table, "Status", true);
            foreach (var d in ds.OrderBy(d => d.BookedAt))
            {
                // Core banking's disbursement date, when known, is the loan's; the booking day is the officer's.
                Td(table, Wat(d.BookedAt).ToString("dd MMM yyyy")
                    + (d.CoreBankingDisbursedOn is { } on ? $"\nDisbursed {on:dd MMM yyyy} (core banking)" : ""), true);
                Td(table, d.DisbursementOfficerName, true);
                Td(table, $"{ccy} {d.DisbursedAmount:N2}");
                Td(table, d.FineractLoanAccountNumber ?? "—", true);
                Td(table, d.Status.ToString() + (string.IsNullOrWhiteSpace(d.FailureReason) ? "" : $" — {d.FailureReason}"), true);
            }
        });
    }

    private static void ComposeAdvisory(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        var a = data.Advisory;
        Section(col, "AI Credit Advisory");
        if (a is null) { Empty(col, "No AI advisory has been generated."); return; }

        col.Item().Element(c => KeyValues(c,
            ("Overall rating", $"{a.OverallRating} ({a.OverallScore:0.##})"),
            ("Recommendation", a.Recommendation),
            ("Recommended amount", a.RecommendedAmount is { } ra ? $"{ccy} {ra:N2}" : "—"),
            ("Critical red flags", a.HasCriticalRedFlags ? "Yes" : "No"),
            ("Model", a.ModelVersion),
            ("Generated", Wat(a.GeneratedAt).ToString("dd MMM yyyy HH:mm"))));

        if (!string.IsNullOrWhiteSpace(a.ExecutiveSummary))
            Para(col, "Executive summary", a.ExecutiveSummary);
        if (!string.IsNullOrWhiteSpace(a.KeyRisks))
            Para(col, "Key risks", a.KeyRisks);
        if (a.RedFlags.Count > 0)
            Para(col, "Red flags", string.Join("; ", a.RedFlags));
        if (a.Conditions.Count > 0)
            Para(col, "Conditions", string.Join("; ", a.Conditions));
    }

    private static void ComposeAuditTrail(ColumnDescriptor col, RhshfLoanPackData data)
    {
        var h = data.StatusHistory;
        Section(col, "Audit Trail");
        if (h.Count == 0) { Empty(col, "No status history recorded."); return; }

        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(3); c.RelativeColumn(2); c.RelativeColumn(3); });
            Th(table, "When", true); Th(table, "Action", true); Th(table, "Actor", true); Th(table, "Note", true);
            foreach (var e in h.OrderBy(x => x.ChangedAt))
            {
                Td(table, Wat(e.ChangedAt).ToString("dd MMM yyyy HH:mm"), true);
                Td(table, e.Action, true);
                Td(table, e.Actor, true);
                Td(table, e.Note ?? "—", true);
            }
        });
    }

    /// <summary>The Financial Analysis tab: the FAC's audited accounts, the same section the standalone
    /// report prints.</summary>
    private static void ComposeAuditedAccounts(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        if (data.AuditedAccounts is not { } accounts)
            return;
        Section(col, "Financial Analysis — Audited Accounts");
        RhshfAccountsPdfSection.Compose(col, accounts, ccy);
    }

    /// <summary>The Loan Recommendation tab: what the bank recommends lending against the EOP, why,
    /// and every EOP and line the Credit Officer changed.</summary>
    private static void ComposeLoanRecommendation(ColumnDescriptor col, RhshfLoanPackData data, string ccy)
    {
        Section(col, "Loan Recommendation");
        if (data.LoanRecommendation is not { } r)
        {
            Empty(col, $"No recommendation was saved this cycle; the case is assessed on the EOP as sent ({ccy} {data.Workspace.TotalEopValue:N2}).");
            return;
        }

        var reduction = r.OriginalLoanAmount - r.RecommendedLoanAmount;
        col.Item().Element(c => KeyValues(c,
            ("EOP loan amount (as sent)", $"{ccy} {r.OriginalLoanAmount:N2}"),
            ("Recommended loan amount", $"{ccy} {r.RecommendedLoanAmount:N2}"),
            ("Reduction", reduction > 0m && r.OriginalLoanAmount > 0m
                ? $"{ccy} {reduction:N2} ({reduction / r.OriginalLoanAmount * 100m:0.0}%)" : "None"),
            ("Recommended by", $"{r.RecommendedByName}, {Wat(r.RecommendedAt):dd MMM yyyy HH:mm} (version {r.Version}, cycle {r.CycleNumber})")));
        if (!string.IsNullOrWhiteSpace(r.Rationale))
            Para(col, "Why this amount", r.Rationale);

        var eops = r.Breakdown.Eops;
        if (eops.Count == 0)
            return;

        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(3f);
                c.RelativeColumn(1.2f);
                c.RelativeColumn(1.6f);
                c.RelativeColumn(1.6f);
                c.RelativeColumn(3f);
            });
            Th(table, "EOP", left: true);
            Th(table, "Farmers");
            Th(table, $"Loan as sent ({ccy})");
            Th(table, $"Recommended ({ccy})");
            Th(table, "Reason", left: true);
            foreach (var e in eops)
            {
                Td(table, e.Excluded ? $"{e.Name} (left out)" : e.Name, true);
                Td(table, e.Farmers == e.OriginalFarmers || e.Excluded
                    ? e.OriginalFarmers?.ToString("N0") ?? "—"
                    : $"{e.OriginalFarmers:N0} → {e.Farmers:N0}");
                Td(table, e.OriginalLoan.ToString("N2"));
                Td(table, e.Loan.ToString("N2"));
                Td(table, e.Reason ?? "", true);
            }
        });

        var changedLines = eops.SelectMany(e => e.Lines.Where(l => l.IsChanged && !e.Excluded).Select(l => (Eop: e, Line: l))).ToList();
        if (changedLines.Count == 0)
            return;

        Section(col, "Lines changed", sec => sec.Item().Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(2.6f);
                c.RelativeColumn(1.6f);
                c.RelativeColumn(1.5f);
                c.RelativeColumn(1.5f);
                c.RelativeColumn(2.8f);
            });
            Th(table, "Input / service", left: true);
            Th(table, "Per farmer");
            Th(table, $"As sent ({ccy})");
            Th(table, $"Recommended ({ccy})");
            Th(table, "Reason", left: true);
            foreach (var (_, l) in changedLines)
            {
                var unit = string.IsNullOrWhiteSpace(l.Unit) ? "" : " " + l.Unit;
                Td(table, l.Excluded ? $"{l.Description} (left out)" : l.Description, true);
                Td(table, l.Excluded || l.Quantity == l.OriginalQuantity
                    ? (l.OriginalQuantity is { } q ? $"{q:0.###}{unit}" : "—")
                    : $"{l.OriginalQuantity:0.###} → {l.Quantity:0.###}{unit}");
                Td(table, l.OriginalAmount.ToString("N2"));
                Td(table, l.Amount.ToString("N2"));
                Td(table, l.Reason ?? "", true);
            }
        }));
    }

    // ── shared helpers ───────────────────────────────────────────────────────────
    private static void Section(ColumnDescriptor col, string title) =>
        col.Item().Column(c =>
        {
            c.Item().Text(title).Bold().FontSize(11).FontColor(Color.FromHex(BoaBrand.Primary));
            c.Item().PaddingTop(2).LineHorizontal(0.75f).LineColor(Color.FromHex(BoaBrand.Subtle));
        });

    /// <summary>A sub-heading and its content as one block, so the heading never ends a page on its
    /// own: the block moves to the next page when there is no room for the heading and some content.</summary>
    private static void Section(ColumnDescriptor col, string title, Action<ColumnDescriptor> body) =>
        col.Item().EnsureSpace(100).Column(sec =>
        {
            sec.Spacing(8);
            sec.Item().PaddingTop(6).Text(title).SemiBold().FontSize(9);
            body(sec);
        });

    // The server runs on UTC; the bank reads West Africa Time, which has no daylight saving.
    private static DateTime Wat(DateTime utc) => (utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc) + TimeSpan.FromHours(1);
    private static DateTime Wat(DateTimeOffset at) => at.UtcDateTime + TimeSpan.FromHours(1);

    private static void Empty(ColumnDescriptor col, string text) =>
        col.Item().PaddingTop(3).Text(text).FontSize(8).Italic().FontColor(Colors.Grey.Darken1);

    private static void Para(ColumnDescriptor col, string label, string body)
    {
        // Kept together where it fits, so a heading never ends a page without its text.
        col.Item().EnsureSpace(40).Column(c =>
        {
            c.Item().PaddingTop(4).Text(label).SemiBold().FontSize(9);
            c.Item().Text(body).FontSize(8).FontColor(Colors.Grey.Darken2);
        });
    }

    /// <summary>Two-column key/value grid, two pairs per row.</summary>
    private static void KeyValues(IContainer container, params (string Label, string Value)[] rows)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(1.3f); c.RelativeColumn(2); c.RelativeColumn(1.3f); c.RelativeColumn(2); });
            for (var i = 0; i < rows.Length; i += 2)
            {
                KvCell(table, rows[i].Label, rows[i].Value);
                if (i + 1 < rows.Length) KvCell(table, rows[i + 1].Label, rows[i + 1].Value);
                else { table.Cell(); table.Cell(); }
            }
        });
    }

    private static void KvCell(TableDescriptor table, string label, string value)
    {
        table.Cell().PaddingVertical(2).Text(label).FontSize(8).FontColor(Colors.Grey.Darken1);
        table.Cell().PaddingVertical(2).Text(value).FontSize(9);
    }

    private static void Th(TableDescriptor table, string text, bool left = false)
    {
        IContainer cell = table.Cell().Background(Color.FromHex(BoaBrand.Primary)).Padding(5);
        if (!left) cell = cell.AlignRight();
        cell.Text(text).SemiBold().FontSize(8).FontColor(Colors.White);
    }

    private static void Td(TableDescriptor table, string text, bool left = false)
    {
        IContainer cell = table.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(5);
        if (!left) cell = cell.AlignRight();
        cell.Text(text).FontSize(8);
    }

    private static void Gate(TableDescriptor table, bool pass)
    {
        table.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(5).AlignCenter()
            .Text(pass ? "PASS" : "FAIL").SemiBold().FontSize(8)
            .FontColor(Color.FromHex(pass ? BoaBrand.Accent : "#b91c1c"));
    }

    private static string JoinNonBlank(string sep, params string?[] parts)
    {
        var text = string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return string.IsNullOrWhiteSpace(text) ? "—" : text;
    }

    /// <summary>When the bank calculator's repayment falls due. An appraisal saved before the season set
    /// the terms has no grace recorded and was one payment at the end.</summary>
    private static string DueWhen(int tenorMonths, int? graceMonths)
    {
        var first = (graceMonths ?? tenorMonths - 1) + 1;
        var count = tenorMonths - first + 1;
        return count switch
        {
            <= 1 => $"Month {tenorMonths}, single payment",
            2 => $"Months {first} and {tenorMonths}, 2 monthly instalments",
            _ => $"Months {first} to {tenorMonths}, {count} monthly instalments",
        };
    }
}
