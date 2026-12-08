using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Cash;

/// <summary>Where the FAC repays (C2, CS-HOWPAY): its own BOA account, masked, from which core banking's nightly debit
/// collects; and, while the collection-account route is on, any approved virtual account for the facility.</summary>
public sealed record PortalHowToPayDto(string? OwnAccountMasked, string OwnAccountNote, bool CollectionRouteOn, IReadOnlyList<string> VirtualAccounts);

/// <summary>
/// One collection-account receipt as the portal shows it. <c>received</c> = <c>applied</c> + <c>notApplied</c> (CS-ALLOC);
/// <c>status</c> is PENDING (bank-confirmed, not yet on the loan), IN_SUSPENSE, CONFIRMED (core banking applied it) or
/// REVERSED (linked to the receipt it undoes). Only CONFIRMED moves a balance, and the balance is core banking's.
/// </summary>
public sealed record PortalCashReceiptDto(string BankReference, DateOnly ValueDate, string Currency, decimal Received, decimal Applied,
    decimal NotApplied, string Status, string Source);

/// <summary>A payment notice as the portal sent it: never a repayment.</summary>
public sealed record PortalPaymentNoticeDto(string NoticeId, decimal Amount, string Currency, DateOnly PaidOn, string? BankReference, string Status,
    string Message);

public sealed record PortalCashDto(string FacilityReference, string Currency, PortalHowToPayDto HowToPay, IReadOnlyList<PortalCashReceiptDto> Receipts,
    IReadOnlyList<PortalPaymentNoticeDto> Notices);

/// <summary>A FAC's "I paid" notice (C1). Keyed on the portal's own <c>noticeId</c>: the same id again is the same notice.</summary>
public sealed record PortalPaymentNoticeRequest(string FacId, string NoticeId, decimal Amount, string? Currency, DateOnly PaidOn, string? BankReference,
    string? PayerAccount = null, string? Channel = null, string? Note = null, int? Cycle = null);

/// <summary>
/// What the RH-SHF portal reads and sends about cash (CRMS-LR-010 C1, C2, PT-CASH): where to pay, the collection-account
/// receipts for the facility with their status, and the FAC's non-binding payment notices. Another FAC's case, an unknown
/// case and a case on another programme all get the same not-found answer (CT-15).
/// </summary>
public class CashPortalService
{
    public const string NoticeNotARepayment = "Notice received. It is not a repayment: it changes no balance until the bank confirms the money and BOA applies it.";

    private readonly PortalFacilityResolver _resolver;
    private readonly ICashRepaymentRepository _cash;
    private readonly IFinancialPostingRepository _postings;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly ILogger<CashPortalService> _logger;
    private readonly TimeProvider _clock;

    public CashPortalService(PortalFacilityResolver resolver, ICashRepaymentRepository cash, IFinancialPostingRepository postings, IFinancialSwitches switches,
        IServicingPolicy policy, ILogger<CashPortalService> logger, TimeProvider? clock = null)
    {
        _resolver = resolver;
        _cash = cash;
        _postings = postings;
        _switches = switches;
        _policy = policy;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<PortalServicingResult<PortalCashDto>> ReadAsync(PortalServicingRequest request, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(request, ct);
        if (f is null) return PortalServicingResult<PortalCashDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnAsync(FinancialSwitchNames.CashHowToPayOnPortal, f, ct))
            return PortalServicingResult<PortalCashDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);

        var routeOn = await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct)
                      && string.Equals(await _policy.GetAsync<string>(ServicingPolicyKeys.CollectionAccountRoute, ct), "On", StringComparison.OrdinalIgnoreCase);
        var virtualAccounts = routeOn
            ? (await _cash.GetAccountsAsync(ct)).Where(a => a.Kind == CashCollectionAccountKind.VirtualAccount && a.IsActive && a.FacilityId == f.Id)
                .Select(a => a.AccountNumber).ToList()
            : [];
        var howToPay = new PortalHowToPayDto(f.RepaymentAccountNumberMasked,
            "Pay into your own BOA account. Core banking collects each instalment from it on the night it falls due; it takes the whole amount due or nothing.",
            routeOn, virtualAccounts);

        var receipts = new List<PortalCashReceiptDto>();
        foreach (var l in (await _cash.GetLinesOfFacilityAsync(f.Id, ct)).Where(l => l.IsCredit))
        {
            var instruction = l.PostingInstructionId is { } pid ? await _postings.GetAsync(pid, ct) : null;
            var status = PortalStatus(CashPaymentStages.Of(l, instruction?.Status));
            // A partly reversed posting (CRMS-LR-014 RC-004) stays confirmed for what still stands, and only that is applied.
            var applied = status == "CONFIRMED"
                ? instruction is { IsPartiallyReversed: true } ? Math.Min(l.AppliedAmount ?? 0m, instruction.AmountOnLoan) : l.AppliedAmount ?? 0m
                : 0m;
            receipts.Add(new PortalCashReceiptDto(l.LineReference, l.ValueDate, l.Currency, l.Amount, applied, l.Amount - applied, status, "CASH"));
        }
        var notices = (await _cash.GetNoticesOfFacilityAsync(f.Id, ct)).Select(ToDto).ToList();
        return PortalServicingResult<PortalCashDto>.Ok(new PortalCashDto(f.FacilityReference, f.Currency, howToPay, receipts, notices));
    }

    /// <summary>How the portal names a collection-account receipt's stage: only CONFIRMED is a repayment. Also used by the
    /// FAC dashboard's pending list (CRMS-LR-016 MOD-7).</summary>
    public static string PortalStatus(CashPaymentStage stage) => stage switch
    {
        CashPaymentStage.PostingConfirmed or CashPaymentStage.Reconciled or CashPaymentStage.ReconciliationHold => "CONFIRMED",
        CashPaymentStage.Reversed or CashPaymentStage.ReversalPending => "REVERSED",
        CashPaymentStage.Suspense => "IN_SUSPENSE",
        _ => "PENDING",
    };

    /// <summary>Records a FAC's payment notice, unverified (C1, BOA Dec 5). It changes no balance, is never a repayment, and only
    /// points the person matching at the bank line it names. The same notice id again is the same notice; another content
    /// under the same id is refused.</summary>
    public async Task<PortalServicingResult<PortalPaymentNoticeDto>> RecordNoticeAsync(string reference, PortalPaymentNoticeRequest body,
        CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(new PortalServicingRequest(reference, body.FacId, body.Cycle), ct);
        if (f is null) return PortalServicingResult<PortalPaymentNoticeDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnAsync(FinancialSwitchNames.CashPaymentNotices, f, ct))
            return PortalServicingResult<PortalPaymentNoticeDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        var currency = string.IsNullOrWhiteSpace(body.Currency) ? f.Currency : body.Currency.Trim();

        if (await _cash.FindNoticeAsync(body.NoticeId ?? "", ct) is { } earlier)
            return Same(earlier, f.Id, body, currency);

        var recorded = CashPaymentNotice.Record(body.NoticeId ?? "", f.Id, f.FacilityReference, f.SourceReference, body.FacId, body.Amount, currency,
            body.PaidOn, body.BankReference, body.PayerAccount, body.Channel, body.Note, _clock.GetUtcNow().UtcDateTime, $"notice_{Guid.NewGuid():N}");
        if (recorded.IsFailure) return PortalServicingResult<PortalPaymentNoticeDto>.Invalid(recorded.Error);
        var n = recorded.Value;
        await _cash.AddNoticeAsync(n, ct);
        await _cash.AddAuditAsync(CashAuditEntry.Of("PaymentNotice", n.Id, "Received", null,
            $"{n.Currency} {n.Amount:N2} paid {n.PaidOn:yyyy-MM-dd}, bank reference {n.BankReference ?? "none"}: unverified, not a repayment.", null,
            "RH-SHF portal", n.ReceivedAt, n.CorrelationId), ct);
        if (!await _cash.TrySaveAsync(ct))
        {
            // The same notice landed from a second call at the same moment (the id is unique): that one stands.
            if (await _cash.FindNoticeAsync(n.PortalNoticeId, ct) is { } winner) return Same(winner, f.Id, body, currency);
            return PortalServicingResult<PortalPaymentNoticeDto>.Invalid("The notice could not be recorded; send it again.");
        }
        _logger.LogInformation("Payment notice {Notice} recorded for {Facility} (unverified)", n.PortalNoticeId, f.FacilityReference);
        return PortalServicingResult<PortalPaymentNoticeDto>.Ok(ToDto(n));
    }

    private static PortalServicingResult<PortalPaymentNoticeDto> Same(CashPaymentNotice earlier, Guid facilityId, PortalPaymentNoticeRequest body, string currency) =>
        earlier.IsSameAs(facilityId, body.Amount, currency, body.PaidOn, body.BankReference)
            ? PortalServicingResult<PortalPaymentNoticeDto>.Ok(ToDto(earlier))
            : PortalServicingResult<PortalPaymentNoticeDto>.Conflict($"Notice {earlier.PortalNoticeId} was already sent with other details; it is not changed.");

    private static PortalPaymentNoticeDto ToDto(CashPaymentNotice n) => new(n.PortalNoticeId, n.Amount, n.Currency, n.PaidOn, n.BankReference,
        n.Status == CashPaymentNoticeStatus.LinedUp ? "LINED_UP_NOT_A_REPAYMENT" : "RECEIVED_NOT_A_REPAYMENT", NoticeNotARepayment);
}
