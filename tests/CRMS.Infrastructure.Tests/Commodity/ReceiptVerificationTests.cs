using CRMS.Application.Commodity;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Approvals;

namespace CRMS.Infrastructure.Tests.Commodity;

/// <summary>
/// CRMS-LR-008 (CRMSQA#12) receipt verification: one IC officer records what the receipt shows with its evidence
/// fingerprinted, a second confirms; or the exchange answers where it has an interface. Each test is named after the
/// row it proves (EWR test matrix §16, WR rules §4, ACC-REC §5).
/// </summary>
public class ReceiptVerificationTests
{
    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    [Fact]
    public async Task EWR_001_and_WR_001_a_valid_receipt_is_verified_by_one_officer_recording_and_a_second_confirming()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-001")).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), r.Status);

        var evidence = EwrHarness.Evidence("scan of WR-001");
        var recorded = await h.RecordAsync(r.Id, EwrHarness.Facts(), evidence: evidence);
        Assert.True(recorded.IsSuccess, recorded.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.AwaitingConfirmation), recorded.Data!.Status);

        var confirmed = await h.DecideManualAsync(r.Id);
        Assert.True(confirmed.IsSuccess, confirmed.Error);
        var v = confirmed.Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Verified), v.Status);
        Assert.Equal(nameof(ReceiptVerificationSource.Manual), v.Source);
        Assert.Equal(Sha(evidence), v.EvidenceSha256);
        Assert.Equal(1, v.EvidenceVersion);
        Assert.Equal(h.Clock.Now, v.VerifiedAt);
        Assert.NotNull(v.VerificationFingerprint);
        // The evidence itself is kept, under its fingerprint.
        Assert.Contains(h.M.Approvals.Storage.Files, f => f.Key.Contains(Sha(evidence)) && f.Value.SequenceEqual(evidence));
        Assert.Empty(await h.ReceiptExceptionsAsync());
    }

    [Fact]
    public async Task EWR_001_and_WR_002_WR_003_WR_005_verified_only_when_ownership_custody_and_grade_all_check_out()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-002", warehouse: "AFEX-KANO-01")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(warehouse: "AFEX-KANO-01"));
        var ok = (await h.DecideManualAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Verified), ok.Status);
        Assert.Equal("AFEX-KANO-01", ok.WarehouseCode);
        Assert.Equal("A", ok.Grade);
        Assert.Equal(nameof(ReceiptOwnershipStatus.Confirmed), ok.OwnershipStatus);

        // WR-003: the grain is somewhere else than the warehouse the batch went to: held.
        var other = (await h.RegisterAsync("WR-003", warehouse: "AFEX-KANO-01")).Data!;
        await h.RecordAsync(other.Id, EwrHarness.Facts(warehouse: "AFEX-ABUJA-02"));
        var held = (await h.DecideManualAsync(other.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Held), held.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptWrongWarehouse);
    }

    [Fact]
    public async Task EWR_002_an_unknown_receipt_is_rejected_and_no_manual_verification_can_override_the_exchange()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-UNKNOWN")).Data!;
        h.Afex.Next = new ExchangeReceiptAnswer(ExchangeAnswerOutcome.NotFound, null, new string('b', 64), "AFEX-Q-1", "No such receipt");

        var answer = await h.VerifyWithExchangeAsync(r.Id);
        Assert.True(answer.IsSuccess, answer.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.Rejected), answer.Data!.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptUnknown);

        // §14: a manual verification never silently overrides an authoritative external rejection.
        var manual = await h.RecordAsync(r.Id, EwrHarness.Facts());
        Assert.False(manual.IsSuccess);
        Assert.Contains("cannot override the exchange", manual.Error);
    }

    [Fact]
    public async Task EWR_003_and_WR_002_a_receipt_whose_holder_is_not_the_FAC_is_held_not_verified()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-OWNER")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(owner: ReceiptOwnershipStatus.Mismatch));
        var d = (await h.DecideManualAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Held), d.Status);
        Assert.Null(d.VerifiedAt);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptWrongOwner);
        Assert.False((await h.EligibilityAsync("WR-OWNER")).Data!.Eligible);
    }

    [Theory]
    [InlineData(ReceiptRegistryStatus.Cancelled, ServicingExceptionType.ReceiptCancelled)]
    [InlineData(ReceiptRegistryStatus.Expired, ServicingExceptionType.ReceiptExpired)]
    public async Task EWR_004_and_WR_007_a_cancelled_or_expired_receipt_is_ineligible(ReceiptRegistryStatus status, ServicingExceptionType raised)
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-004")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(registry: status));
        var d = (await h.DecideManualAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Ineligible), d.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == raised);
    }

    [Fact]
    public async Task WR_007_a_receipt_past_its_expiry_date_is_ineligible_even_if_the_registry_says_active()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-007")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(expiry: h.Today.AddDays(-1)));
        Assert.Equal(nameof(ReceiptVerificationStatus.Ineligible), (await h.DecideManualAsync(r.Id)).Data!.Status);
    }

    [Theory]
    [InlineData(ReceiptRegistryStatus.Suspended)]
    [InlineData(ReceiptRegistryStatus.Disputed)]
    public async Task WR_007_a_suspended_or_disputed_receipt_is_held(ReceiptRegistryStatus status)
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-007S")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(registry: status));
        Assert.Equal(nameof(ReceiptVerificationStatus.Held), (await h.DecideManualAsync(r.Id)).Data!.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptDisputed);
    }

    [Theory]
    [InlineData(ReceiptEncumbranceStatus.Pledged)]
    [InlineData(ReceiptEncumbranceStatus.Locked)]
    [InlineData(ReceiptEncumbranceStatus.Disputed)]
    public async Task EWR_005_and_WR_006_an_encumbered_receipt_is_held_pending_authority(ReceiptEncumbranceStatus enc)
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-005")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(enc: enc));
        var d = (await h.DecideManualAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Held), d.Status);
        Assert.Contains("held until it is released or consent is given", d.HoldReason);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptPledged);
    }

    [Fact]
    public async Task EWR_006_and_WR_008_a_duplicate_receipt_never_counts_the_same_grain_twice()
    {
        var h = await EwrHarness.StartAsync();
        var first = await h.RegisterAsync("WR-006");
        // The same registration again answers with the same record.
        var repeat = await h.RegisterAsync("WR-006");
        Assert.Equal(first.Data!.Id, repeat.Data!.Id);

        // Another FAC, or another quantity, under the same receipt number is refused and raised.
        var otherFac = await h.RegisterAsync("WR-006", owner: "FAC-2");
        var otherQty = await h.RegisterAsync("wr-006 ", declared: 31m);
        Assert.False(otherFac.IsSuccess);
        Assert.False(otherQty.IsSuccess);
        Assert.Contains("never counted twice", otherFac.Error);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptDuplicate);

        await using var db = h.Ctx();
        Assert.Single(db.WarehouseReceiptVerifications);
        // The receipt number is unique within its exchange, not across exchanges (§3).
        Assert.Equal("AFEX:WR-006", first.Data.ReceiptKey);
    }

    [Fact]
    public async Task EWR_007_and_WR_004_and_ACC_REC_declared_30_accepted_28_only_28_is_eligible_and_the_2_rejected_stay_traceable()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("WR-007Q", declared: 30m, accepted: 28m);
        Assert.Equal(30m, r.DeclaredTonnes);
        Assert.Equal(28m, r.AcceptedTonnes);
        Assert.Equal(2m, r.RejectedTonnes);
        Assert.Equal(0m, r.ValuedTonnes);
        Assert.Equal(28m, r.AvailableTonnes);
        // The rejected 2 MT is never valued: the valuation fixed at verification is on the 28 MT accepted.
        Assert.Equal(28m * 400_000m, r.OffsetValueAtVerification);

        var tooMuch = await h.ValueAsync(r.Id, h.Allocation("WR-007Q", CommodityRoute.LoanOffset, 30m));
        Assert.False(tooMuch.IsSuccess);
        Assert.True((await h.ValueAsync(r.Id, h.Allocation("WR-007Q", CommodityRoute.LoanOffset, 28m))).IsSuccess);
    }

    [Fact]
    public async Task ACC_REC_accepted_above_declared_or_delivered_is_a_quantity_mismatch_held_for_review()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-ACC", declared: 30m)).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(accepted: 29m, delivered: 28m));
        var d = (await h.DecideManualAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Held), d.Status);
        Assert.Equal(28m, d.DeliveredTonnes);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptQuantityMismatch);
    }

    [Fact]
    public async Task EWR_008_a_receipt_for_another_commodity_is_rejected()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-008")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(commodity: "SORGHUM"));
        Assert.Equal(nameof(ReceiptVerificationStatus.Rejected), (await h.DecideManualAsync(r.Id)).Data!.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptWrongCommodity);
    }

    [Fact]
    public async Task EWR_009_and_WR_005_a_wrong_grade_is_rejected_without_an_approved_price_and_repriced_with_one()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-009")).Data!;
        await h.RecordAsync(r.Id, EwrHarness.Facts(grade: "B"));
        Assert.Equal(nameof(ReceiptVerificationStatus.Rejected), (await h.DecideManualAsync(r.Id)).Data!.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ReceiptWrongGrade);

        // With an approved grade-B price, the receipt is verified at grade B and valued at grade B's price (VAL-006).
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m, grade: "A");
        await h.PriceAsync(CommodityRoute.LoanOffset, 360_000m, grade: "B");
        var r2 = (await h.RegisterAsync("WR-009B")).Data!;
        await h.RecordAsync(r2.Id, EwrHarness.Facts(grade: "B"));
        var d = (await h.DecideManualAsync(r2.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Verified), d.Status);
        Assert.Equal("B", d.Grade);
        Assert.Equal(360_000m, d.OffsetPricePerTonne);
        var v = (await h.ValueAsync(r2.Id, h.Allocation("WR-009B", CommodityRoute.LoanOffset, 10m))).Data!;
        Assert.Equal("B", v.Grade);
        Assert.Equal(3_600_000m, v.GrossValue);
    }

    [Fact]
    public async Task EWR_010_and_WR_010_an_exchange_that_does_not_answer_leaves_the_receipt_pending_never_verified()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-010")).Data!;
        h.Afex.Hang = true;
        var answer = await h.VerifyWithExchangeAsync(r.Id);
        Assert.True(answer.IsSuccess, answer.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), answer.Data!.Status);
        Assert.Null(answer.Data.VerifiedAt);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ExchangeUnavailable);
    }

    [Fact]
    public async Task WR_010_an_exchange_answer_that_cannot_be_relied_on_is_treated_as_no_answer()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-010B")).Data!;
        // "Found" but without a fingerprint of the answer: a 200 is never itself a verification (§13).
        h.Afex.Next = new ExchangeReceiptAnswer(ExchangeAnswerOutcome.Found, EwrHarness.Facts(), null, "AFEX-Q-2", null);
        var answer = await h.VerifyWithExchangeAsync(r.Id);
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), answer.Data!.Status);
        Assert.Contains(await h.ReceiptExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.ExchangeInvalidResponse);
    }

    [Fact]
    public async Task WR_001_an_exchange_answer_with_the_facts_verifies_the_receipt_and_keeps_the_answer_fingerprint()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-001X")).Data!;
        var sha = new string('c', 64);
        h.Afex.Next = new ExchangeReceiptAnswer(ExchangeAnswerOutcome.Found, EwrHarness.Facts(), sha, "AFEX-Q-3", null);
        var v = (await h.VerifyWithExchangeAsync(r.Id)).Data!;
        Assert.Equal(nameof(ReceiptVerificationStatus.Verified), v.Status);
        Assert.Equal(nameof(ReceiptVerificationSource.Exchange), v.Source);
        Assert.Equal(sha, v.EvidenceSha256);
        Assert.Equal("AFEX-Q-3", v.VerificationReference);
    }

    [Fact]
    public async Task E1_an_exchange_with_no_receipt_interface_is_never_asked_and_points_to_manual_verification()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-NCX")).Data!;
        await using var db = h.Ctx();
        var verifiers = new ExchangeReceiptVerifiers([new ManualReceiptVerifier()]);
        Assert.False(verifiers.For("NCX").Capabilities.HasFlag(ExchangeCapabilities.ReceiptVerification));
        var answer = await verifiers.For("NCX").VerifyAsync(new ExchangeReceiptQuery("NCX", "X", "FAC-1", "MAIZE", "c"));
        Assert.Equal(ExchangeAnswerOutcome.NotSupported, answer.Outcome);
        Assert.Null(answer.Facts);
        Assert.Contains("manual verification", answer.Detail);
    }

    [Fact]
    public async Task EWR_011_a_duplicate_exchange_notice_is_applied_once()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("WR-011");
        var first = await h.NoticeAsync("WR-011", "evt-1", 5, enc: ReceiptEncumbranceStatus.Pledged);
        var again = await h.NoticeAsync("WR-011", "evt-1", 5, enc: ReceiptEncumbranceStatus.Pledged);
        Assert.False(first.Data!.Duplicate);
        Assert.True(again.Data!.Duplicate);
        Assert.Equal(first.Data.Outcome, again.Data.Outcome);

        await using var db = h.Ctx();
        Assert.Single(db.ReceiptStatusNotices);
        var receipt = await h.ReceiptAsync(r.Id);
        Assert.Single(receipt.History, l => l.Action == ReceiptHistoryAction.StatusNoticeApplied);
        Assert.Equal(ReceiptVerificationStatus.Held, receipt.Status);
    }

    [Fact]
    public async Task EWR_012_an_out_of_order_notice_is_kept_but_never_applied_over_newer_state()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("WR-012");
        // The newer notice (sequence 9) cancels; the older one (sequence 4) arrives late and says active and clear.
        await h.NoticeAsync("WR-012", "evt-9", 9, registry: ReceiptRegistryStatus.Cancelled);
        var late = await h.NoticeAsync("WR-012", "evt-4", 4, registry: ReceiptRegistryStatus.Active, enc: ReceiptEncumbranceStatus.Clear);
        Assert.Equal(nameof(ReceiptNoticeOutcome.OutOfOrder), late.Data!.Outcome);
        var receipt = await h.ReceiptAsync(r.Id);
        Assert.Equal(ReceiptVerificationStatus.Ineligible, receipt.Status);
        Assert.Equal(ReceiptRegistryStatus.Cancelled, receipt.RegistryStatus);
        Assert.Equal(9, receipt.LastNoticeSequence);
        await using var db = h.Ctx();
        Assert.Equal(2, db.ReceiptStatusNotices.Count());
    }

    [Fact]
    public async Task EWR_012_a_notice_that_clears_a_hold_never_verifies_the_receipt_it_must_be_verified_again()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("WR-012C");
        await h.NoticeAsync("WR-012C", "evt-1", 1, enc: ReceiptEncumbranceStatus.Locked);
        var cleared = await h.NoticeAsync("WR-012C", "evt-2", 2, registry: ReceiptRegistryStatus.Active, enc: ReceiptEncumbranceStatus.Clear);
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), cleared.Data!.ReceiptStatus);
        Assert.Null((await h.ReceiptAsync(r.Id)).VerifiedAt);
    }

    [Fact]
    public async Task EWR_011_a_notice_for_a_receipt_the_CRMS_does_not_hold_is_kept_and_changes_nothing()
    {
        var h = await EwrHarness.StartAsync();
        var n = await h.NoticeAsync("NOT-HELD", "evt-x", 1, registry: ReceiptRegistryStatus.Cancelled);
        Assert.Equal(nameof(ReceiptNoticeOutcome.UnknownReceipt), n.Data!.Outcome);
        await using var db = h.Ctx();
        Assert.Empty(db.WarehouseReceiptVerifications);
        Assert.Single(db.ReceiptStatusNotices);
    }

    [Fact]
    public async Task EWR_013_and_WR_009_a_stale_verification_must_be_verified_again_before_its_grain_is_valued()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("WR-013");
        h.Clock.Now = h.Clock.Now.AddHours(25); // the default freshness window is 24 hours

        var stale = await h.ValueAsync(r.Id, h.Allocation("WR-013", CommodityRoute.LoanOffset, 10m));
        Assert.False(stale.IsSuccess);
        Assert.Contains("Verify it again", stale.Error);
        var e = (await h.EligibilityAsync("WR-013")).Data!;
        Assert.True(e.Verified);
        Assert.False(e.Fresh);
        Assert.False(e.Eligible);

        // Verified again by two officers, the grain may be valued.
        await h.RecordAsync(r.Id, EwrHarness.Facts(), evidence: EwrHarness.Evidence("fresh check"));
        await h.DecideManualAsync(r.Id);
        Assert.True((await h.ValueAsync(r.Id, h.Allocation("WR-013", CommodityRoute.LoanOffset, 10m))).IsSuccess);
        Assert.Equal(2, (await h.ReceiptAsync(r.Id)).EvidenceVersion);
    }

    [Fact]
    public async Task EWR_022_the_officer_who_recorded_a_verification_cannot_confirm_it_whatever_roles_they_hold()
    {
        var h = await EwrHarness.StartAsync();
        var r = (await h.RegisterAsync("WR-022", by: ApprovalHarness.IcBoth)).Data!;
        Assert.True((await h.RecordAsync(r.Id, EwrHarness.Facts(), by: ApprovalHarness.IcBoth)).IsSuccess);
        var self = await h.DecideManualAsync(r.Id, by: ApprovalHarness.IcBoth);
        Assert.False(self.IsSuccess);
        Assert.Contains("second officer", self.Error);
        // A system administrator holds none of these roles by being one.
        Assert.False((await h.DecideManualAsync(r.Id, by: ApprovalHarness.Admin)).IsSuccess);
        // An IC maker cannot confirm either: the checker role is needed.
        Assert.False((await h.DecideManualAsync(r.Id, by: ApprovalHarness.IcMaker2)).IsSuccess);
        Assert.True((await h.DecideManualAsync(r.Id, by: ApprovalHarness.IcChecker)).IsSuccess);
    }

    [Fact]
    public async Task DOD_10_only_an_IC_maker_registers_and_records_and_a_rejected_recording_returns_the_receipt_to_where_it_was()
    {
        var h = await EwrHarness.StartAsync();
        Assert.False((await h.RegisterAsync("WR-ROLE", by: ApprovalHarness.FcMaker)).IsSuccess);
        var r = (await h.RegisterAsync("WR-ROLE")).Data!;
        Assert.False((await h.RecordAsync(r.Id, EwrHarness.Facts(), by: ApprovalHarness.Outsider)).IsSuccess);
        await h.RecordAsync(r.Id, EwrHarness.Facts());
        var turnedDown = await h.DecideManualAsync(r.Id, confirm: false, note: "The scan is unreadable");
        Assert.True(turnedDown.IsSuccess, turnedDown.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), turnedDown.Data!.Status);
        Assert.Equal(0, turnedDown.Data.EvidenceVersion);
    }

    [Fact]
    public async Task EWR_024_and_DOD_11_a_reversed_verification_keeps_its_whole_history_and_evidence()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("WR-024");
        var before = await h.ReceiptAsync(r.Id);

        Assert.False((await h.DecideReversalAsync(r.Id)).IsSuccess); // nothing asked yet
        Assert.True((await h.RequestReversalAsync(r.Id)).IsSuccess);
        Assert.False((await h.DecideReversalAsync(r.Id, by: EwrHarness.IcMaker)).IsSuccess); // the asker cannot confirm
        var reversed = await h.DecideReversalAsync(r.Id);
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.Reversed), reversed.Data!.Status);
        Assert.Null(reversed.Data.VerifiedAt);
        Assert.Null(reversed.Data.VerificationFingerprint);

        var after = await h.ReceiptAsync(r.Id);
        // Every line written before is still there, unchanged, and the reversal is appended.
        foreach (var line in before.History)
        {
            var same = after.History.Single(l => l.Id == line.Id);
            Assert.Equal((line.Sequence, line.Action, line.ToStatus, line.Detail, line.EvidenceSha256),
                (same.Sequence, same.Action, same.ToStatus, same.Detail, same.EvidenceSha256));
        }
        Assert.Equal(Enumerable.Range(1, after.History.Count), after.History.OrderBy(l => l.Sequence).Select(l => l.Sequence));
        Assert.Contains(after.History, l => l.Action == ReceiptHistoryAction.ReversalRequested);
        Assert.Contains(after.History, l => l.Action == ReceiptHistoryAction.ReversalConfirmed && l.ToStatus == ReceiptVerificationStatus.Reversed);
        // The evidence the verification rested on is still recorded.
        Assert.Equal(before.EvidenceSha256, after.EvidenceSha256);
    }

    [Fact]
    public async Task EWR_024_a_verification_with_grain_valued_against_it_cannot_be_reversed_until_released()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var r = await h.VerifiedAsync("WR-024V");
        var v = (await h.ValueAsync(r.Id, h.Allocation("WR-024V", CommodityRoute.LoanOffset, 10m))).Data!;
        var refused = await h.RequestReversalAsync(r.Id);
        Assert.False(refused.IsSuccess);
        Assert.Contains("valued", refused.Error);
        Assert.True((await h.DecideValuationAsync(v.Id, approve: false)).IsSuccess); // rejected: the tonnes come back
        Assert.True((await h.RequestReversalAsync(r.Id)).IsSuccess);
    }

    [Fact]
    public async Task EWR_025_the_receipts_whole_life_can_be_rebuilt_from_its_history()
    {
        var h = await EwrHarness.StartAsync();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var r = await h.VerifiedAsync("WR-025");
        var offset = await h.ApprovedValuationAsync(r.Id, h.Allocation("WR-025", CommodityRoute.LoanOffset, 20m));
        var sale = (await h.ValueAsync(r.Id, h.Allocation("WR-025", CommodityRoute.OrdinarySale, 10m))).Data!;
        await h.DecideValuationAsync(sale.Id, approve: false);
        await h.NoticeAsync("WR-025", "evt-25", 1, enc: ReceiptEncumbranceStatus.Clear, registry: ReceiptRegistryStatus.Active);

        var history = (await h.HistoryAsync(r.Id)).Data!;
        var lines = history.History.OrderBy(l => l.Sequence).ToList();
        // Each line starts where the one before it ended: the status path is continuous.
        for (var i = 1; i < lines.Count; i++)
            if (lines[i].FromStatus is { } from) Assert.Equal(lines[i - 1].ToStatus, from);
        Assert.Equal(nameof(ReceiptVerificationStatus.PendingVerification), lines[0].ToStatus);
        // The quantities as they stood after each step rebuild today's figure.
        Assert.Equal(20m, lines[^1].ValuedTonnes);
        Assert.Equal(history.Receipt.ValuedTonnes, lines[^1].ValuedTonnes);
        // Every valuation with its frozen figures, every notice, and Qa = Qc + Ql + Qu.
        Assert.Equal(2, history.Valuations.Count);
        Assert.Contains(history.Valuations, v => v.Id == offset.Id && v.NetValue == 8_000_000m && v.Fingerprint == offset.Fingerprint);
        Assert.Single(history.Notices);
        Assert.Equal((30m, 0m, 20m, 10m), (history.Quantities.Accepted, history.Quantities.OrdinarySale, history.Quantities.LoanOffset,
            history.Quantities.Unallocated));
        Assert.True(history.Quantities.Reconciles);
        Assert.Equal(0, (await h.ReconcileReceiptsAsync()).Data);
    }

    [Fact]
    public async Task DOD_10_only_IC_FC_risk_GM_finance_and_audit_can_read_receipts()
    {
        var h = await EwrHarness.StartAsync();
        var r = await h.VerifiedAsync("WR-READ");
        Assert.True((await h.HistoryAsync(r.Id, ApprovalHarness.Auditor)).IsSuccess);
        Assert.True((await h.HistoryAsync(r.Id, ApprovalHarness.RiskManager)).IsSuccess);
        Assert.False((await h.HistoryAsync(r.Id, ApprovalHarness.Outsider)).IsSuccess);
        Assert.False((await h.HistoryAsync(r.Id, ApprovalHarness.Admin)).IsSuccess);
    }

    [Fact]
    public async Task Switches_off_nothing_can_be_registered_verified_relayed_or_read_by_the_portal()
    {
        var h = await EwrHarness.StartAsync(switchesOn: false);
        var reg = await h.RegisterAsync("WR-OFF");
        Assert.False(reg.IsSuccess);
        Assert.Equal(CommodityGate.VerificationOff, reg.Error);
        Assert.Equal(CommodityGate.VerificationOff, (await h.NoticeAsync("WR-OFF", "e", 1, registry: ReceiptRegistryStatus.Cancelled)).Error);
        Assert.Equal(CommodityGate.VerificationOff, (await h.EligibilityAsync("WR-OFF")).Error);
        Assert.False((await h.ProposePriceAsync(CommodityRoute.LoanOffset, 400_000m)).IsSuccess);
        await using var db = h.Ctx();
        Assert.Empty(db.WarehouseReceiptVerifications);
        Assert.Empty(db.ReceiptStatusNotices);
        Assert.Empty(db.CommodityPriceVersions);
    }
}
